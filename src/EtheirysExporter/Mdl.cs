using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Lumina.Data;
using Lumina.Data.Files;
using Lumina.Data.Parsing;

namespace EtheirysExporter;

internal sealed class MdlGeometry
{
    public List<Tri> Triangles { get; } = new();
    public List<Tri> WaterTriangles { get; } = new();
    public List<string> Materials { get; } = new();
    public List<string> Warnings { get; } = new();
    public int SelectedLod { get; set; }
    public MaterialClass PrimaryMaterial { get; set; } = MaterialClass.Empty;
    public Bounds3? LocalBounds { get; set; }
}

/// <summary>
/// Bounded LRU cache for parsed .mdl visual geometry so dense cities do not accumulate unbounded RAM.
/// Evicts least-recently-used entries whenever either the entry count or total cached triangle count
/// exceeds its configured ceiling.
/// </summary>
internal sealed class MdlCache
{
    public int MaxEntries { get; }
    public long MaxTriangles { get; }

    private sealed class Entry
    {
        public string Key = "";
        public MdlGeometry? Value;
        public int TriangleCount;
    }

    private readonly Dictionary<string, LinkedListNode<Entry>> _map = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<Entry> _lru = new();
    private long _totalTriangles;

    public MdlCache(int maxEntries = 2_000, long maxTriangles = 4_000_000)
    {
        MaxEntries = Math.Max(1, maxEntries);
        MaxTriangles = Math.Max(1, maxTriangles);
    }

    public int Count => _map.Count;
    public long TotalTriangles => _totalTriangles;

    public bool TryGet(string key, out MdlGeometry? value)
    {
        if (_map.TryGetValue(key, out var node))
        {
            _lru.Remove(node);
            _lru.AddFirst(node);
            value = node.Value.Value;
            return true;
        }
        value = null;
        return false;
    }

    public void Put(string key, MdlGeometry? value)
    {
        var tris = value is null ? 0 : value.Triangles.Count + value.WaterTriangles.Count;
        if (_map.TryGetValue(key, out var existing))
        {
            _totalTriangles -= existing.Value.TriangleCount;
            _lru.Remove(existing);
            _map.Remove(key);
        }

        // If a single model alone exceeds the triangle budget, do not cache it.
        if (tris > MaxTriangles) return;

        var entry = new Entry { Key = key, Value = value, TriangleCount = tris };
        var node = new LinkedListNode<Entry>(entry);
        _lru.AddFirst(node);
        _map[key] = node;
        _totalTriangles += tris;

        while (_map.Count > MaxEntries || _totalTriangles > MaxTriangles)
        {
            var last = _lru.Last;
            if (last is null) break;
            _lru.RemoveLast();
            _map.Remove(last.Value.Key);
            _totalTriangles -= last.Value.TriangleCount;
        }
    }

    public void Clear()
    {
        _map.Clear();
        _lru.Clear();
        _totalTriangles = 0;
    }
}

/// <summary>
/// Extracts position + index geometry and material labels from an FFXIV .mdl, using Lumina's MdlFile header
/// parser for the structure and decoding the vertex/index buffers ourselves.
/// Vertex/index offsets in the file header are relative to the file start; the buffers begin at
/// 0x44 + RuntimeSize + StackSize (per Penumbra.GameData's model reader).
/// </summary>
internal static class MdlReader
{
    private const int FileHeaderSize = 0x44;
    private const int LightLodThresholdTris = 2_000;
    private const int VeryHeavyLodThresholdTris = 8_000;
    public const int DefaultMaxTrianglesPerModel = 50_000;

    // VertexType
    private const byte Single1 = 0, Single2 = 1, Single3 = 2, Single4 = 3, UByte4 = 5, Short2 = 6, Short4 = 7,
        NByte4 = 8, NShort2 = 9, NShort4 = 10, Half2 = 13, Half4 = 14;

    // VertexUsage
    private const byte UsagePosition = 0;

    /// <summary>Parses raw .mdl bytes into a Lumina MdlFile and extracts geometry safely.</summary>
    public static MdlGeometry ReadFromBytes(byte[] bytes, SurfaceKind kind, string? assetPath = null,
        bool preferLightLod = false, int maxTriangles = DefaultMaxTrianglesPerModel)
    {
        var result = new MdlGeometry();
        if (bytes is null || bytes.Length < FileHeaderSize)
        {
            result.Warnings.Add("mdl buffer too small");
            return result;
        }
        try
        {
            var mdl = LoadMdlFile(bytes);
            return Read(mdl, kind, assetPath, preferLightLod, maxTriangles);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            result.Warnings.Add($"malformed mdl: {ex.Message}");
            return result;
        }
    }

    internal static MdlFile LoadMdlFile(byte[] bytes)
    {
        var mdl = new MdlFile();
        typeof(FileResource).GetProperty(nameof(FileResource.Data))!.SetValue(mdl, bytes);
        typeof(FileResource).GetProperty(nameof(FileResource.Reader))!.SetValue(mdl, new LuminaBinaryReader(bytes));
        mdl.LoadFile();
        return mdl;
    }

    /// <summary>Reads the model's header bounding box without decoding vertex buffers.</summary>
    public static Bounds3? ReadBounds(MdlFile mdl)
    {
        var bb = TryBox(mdl.ModelBoundingBoxes) ?? TryBox(mdl.BoundingBoxes);
        return bb;
    }

    private static Bounds3? TryBox(MdlStructs.BoundingBoxStruct bb)
    {
        if (bb.Min is null || bb.Max is null || bb.Min.Length < 3 || bb.Max.Length < 3) return null;
        var min = new Vector3(bb.Min[0], bb.Min[1], bb.Min[2]);
        var max = new Vector3(bb.Max[0], bb.Max[1], bb.Max[2]);
        if (!IsFinite(min) || !IsFinite(max)) return null;
        if (max.X < min.X || max.Y < min.Y || max.Z < min.Z) return null;
        if (min == Vector3.Zero && max == Vector3.Zero) return null;
        return new Bounds3(min, max);
    }

    public static MdlGeometry Read(MdlFile mdl, SurfaceKind kind) =>
        Read(mdl, kind, assetPath: null, preferLightLod: false, maxTriangles: int.MaxValue);

    public static MdlGeometry Read(MdlFile mdl, SurfaceKind kind, string? assetPath,
        bool preferLightLod = false, int maxTriangles = DefaultMaxTrianglesPerModel)
    {
        var result = new MdlGeometry();
        var data = mdl.Data;
        var fh = mdl.FileHeader;
        var dataOffset = (long)FileHeaderSize + fh.RuntimeSize + fh.StackSize;
        if (mdl.Lods is null || mdl.Lods.Length == 0 || mdl.ModelHeader.MeshCount == 0) return result;

        var matNames = ReadMaterialNames(mdl);
        result.Materials.AddRange(matNames);

        var lodIdx = SelectLod(mdl, preferLightLod);
        result.SelectedLod = lodIdx;
        var lod = mdl.Lods[lodIdx];
        var vertexBase = (long)fh.VertexOffset[lodIdx] - dataOffset;
        var indexBase = (long)fh.IndexOffset[lodIdx] - dataOffset;

        var matCounts = new int[32];
        var mn = new Vector3(float.PositiveInfinity);
        var mx = new Vector3(float.NegativeInfinity);
        var anyVert = false;

        void ReadMeshes(int first, int count, SurfaceKind k, List<Tri> output)
        {
            for (var mi = first; mi < first + count && mi < mdl.Meshes.Length; mi++)
            {
                if (result.Triangles.Count + result.WaterTriangles.Count >= maxTriangles)
                {
                    result.Warnings.Add($"model hit max triangle cap ({maxTriangles}); remaining meshes skipped");
                    break;
                }
                try
                {
                    var mesh = mdl.Meshes[mi];
                    var matName = mesh.MaterialIndex < matNames.Length ? matNames[mesh.MaterialIndex] : null;
                    var mc = MaterialClassifier.Classify(matName, assetPath, k);
                    var remaining = Math.Max(0, maxTriangles - (result.Triangles.Count + result.WaterTriangles.Count));
                    var added = ReadMesh(mdl, data, dataOffset, vertexBase, indexBase, mi, k, mc, remaining, output, result.Warnings, ref mn, ref mx, ref anyVert);
                    if (added > 0 && (int)mc < matCounts.Length) matCounts[(int)mc] += added;
                }
                catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException or InvalidDataException)
                {
                    result.Warnings.Add($"mesh {mi}: {ex.Message}");
                }
            }
        }

        ReadMeshes(lod.MeshIndex, lod.MeshCount, kind, result.Triangles);
        if (lod.WaterMeshCount > 0)
            ReadMeshes(lod.WaterMeshIndex, lod.WaterMeshCount, SurfaceKind.Water, result.WaterTriangles);

        result.LocalBounds = anyVert ? new Bounds3(mn, mx) : ReadBounds(mdl);
        result.PrimaryMaterial = PickPrimaryMaterial(matCounts, assetPath, kind);
        return result;
    }

    internal static int SelectLod(MdlFile mdl, bool preferLightLod)
    {
        if (!preferLightLod || mdl.Lods.Length <= 1) return 0;

        int LodTris(int li)
        {
            if (li >= mdl.Lods.Length || li >= mdl.FileHeader.VertexOffset.Length || li >= mdl.FileHeader.IndexOffset.Length)
                return 0;
            var l = mdl.Lods[li];
            if (l.MeshCount == 0 && l.WaterMeshCount == 0) return 0;
            if (mdl.FileHeader.VertexOffset[li] == 0 || mdl.FileHeader.IndexOffset[li] == 0) return 0;
            var tris = 0;
            for (var mi = l.MeshIndex; mi < l.MeshIndex + l.MeshCount && mi < mdl.Meshes.Length; mi++)
                tris += (int)(mdl.Meshes[mi].IndexCount / 3);
            return tris;
        }

        var lod0 = LodTris(0);
        if (lod0 <= LightLodThresholdTris) return 0;

        var lod1 = LodTris(1);
        if (lod1 > 0)
        {
            if (lod1 > VeryHeavyLodThresholdTris)
            {
                var lod2 = LodTris(2);
                if (lod2 > 0) return 2;
            }
            return 1;
        }

        var fallback2 = LodTris(2);
        return fallback2 > 0 ? 2 : 0;
    }

    internal static string[] ReadMaterialNames(MdlFile mdl)
    {
        if (mdl.MaterialNameOffsets is null || mdl.MaterialNameOffsets.Length == 0 || mdl.Strings is null || mdl.Strings.Length == 0)
            return Array.Empty<string>();
        var strings = mdl.Strings;
        var names = new string[mdl.MaterialNameOffsets.Length];
        for (var i = 0; i < names.Length; i++)
        {
            var off = (int)mdl.MaterialNameOffsets[i];
            if (off < 0 || off >= strings.Length) { names[i] = ""; continue; }
            var end = off;
            while (end < strings.Length && strings[end] != 0) end++;
            names[i] = Encoding.UTF8.GetString(strings, off, end - off);
        }
        return names;
    }

    private static MaterialClass PickPrimaryMaterial(int[] matCounts, string? assetPath, SurfaceKind kind)
    {
        var bestMat = MaterialClass.Empty;
        var bestCount = 0;
        for (var i = 1; i < matCounts.Length; i++)
        {
            if (matCounts[i] > bestCount)
            {
                bestCount = matCounts[i];
                bestMat = (MaterialClass)i;
            }
        }
        return bestMat != MaterialClass.Empty ? bestMat : MaterialClassifier.Classify(null, assetPath, kind);
    }

    private static int ReadMesh(MdlFile mdl, byte[] data, long dataOffset, long vertexBase, long indexBase, int mi,
        SurfaceKind kind, MaterialClass mat, int maxTris, List<Tri> output, List<string> warnings,
        ref Vector3 mn, ref Vector3 mx, ref bool anyVert)
    {
        var mesh = mdl.Meshes[mi];
        if (mi >= mdl.VertexDeclarations.Length) throw new InvalidDataException("missing vertex declaration");
        var decl = mdl.VertexDeclarations[mi].VertexElements;
        MdlStructs.VertexElement? pos = null;
        foreach (var e in decl)
            if (e.Usage == UsagePosition) { pos = e; break; }
        if (pos is null) throw new InvalidDataException("no position element");
        var pe = pos.Value;
        if (pe.Stream >= 3) throw new InvalidDataException("bad position stream");
        var stride = mesh.VertexBufferStride[pe.Stream];
        var streamStart = dataOffset + vertexBase + mesh.VertexBufferOffset[pe.Stream];

        var positions = new Vector3[mesh.VertexCount];
        for (var v = 0; v < mesh.VertexCount; v++)
        {
            var off = streamStart + (long)v * stride + pe.Offset;
            var p = ReadPosition(data, off, pe.Type);
            positions[v] = p;
            if (IsFinite(p))
            {
                mn = Vector3.Min(mn, p);
                mx = Vector3.Max(mx, p);
                anyVert = true;
            }
        }

        var idxStart = dataOffset + indexBase + (long)mesh.StartIndex * 2;
        var indices = new int[mesh.IndexCount];
        for (var i = 0; i < mesh.IndexCount; i++)
        {
            var o = idxStart + (long)i * 2;
            if (o < 0 || o + 2 > data.Length) throw new InvalidDataException("index buffer out of range");
            indices[i] = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)o));
        }

        var added = 0;
        for (var i = 0; i + 2 < indices.Length && added < maxTris; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            if (a >= positions.Length || b >= positions.Length || c >= positions.Length)
            {
                warnings.Add($"mesh {mi}: index out of range");
                continue;
            }
            output.Add(new Tri(positions[a], positions[b], positions[c], kind, mat));
            added++;
        }
        return added;
    }

    private static Vector3 ReadPosition(byte[] data, long off, byte type)
    {
        int o = checked((int)off);
        float F(int k) => BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan()[(o + 4 * k)..]);
        float H(int k) => (float)BinaryPrimitives.ReadHalfLittleEndian(data.AsSpan()[(o + 2 * k)..]);
        switch (type)
        {
            case Single3:
            case Single4:
                Check(data, o, 12);
                return new Vector3(F(0), F(1), F(2));
            case Half4:
            case Half2:
                Check(data, o, 6);
                return new Vector3(H(0), H(1), H(2));
            default:
                throw new InvalidDataException($"unsupported position vertex type {type}");
        }
    }

    private static void Check(byte[] data, int o, int len)
    {
        if (o < 0 || o + len > data.Length) throw new InvalidDataException("vertex buffer out of range");
    }

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
