using System.Buffers.Binary;
using System.Numerics;
using Lumina.Data.Files;
using Lumina.Data.Parsing;

namespace EtheirysExporter;

internal sealed class MdlGeometry
{
    public List<Tri> Triangles { get; } = new();
    public List<Tri> WaterTriangles { get; } = new();
    public List<string> Warnings { get; } = new();
}

/// <summary>
/// Extracts position + index geometry from LOD0 of an FFXIV .mdl, using Lumina's MdlFile header
/// parser for the structure and decoding the vertex/index buffers ourselves.
/// Vertex/index offsets in the file header are relative to the file start; the buffers begin at
/// 0x44 + RuntimeSize + StackSize (per Penumbra.GameData's model reader).
/// </summary>
internal static class MdlReader
{
    private const int FileHeaderSize = 0x44;

    // VertexType
    private const byte Single1 = 0, Single2 = 1, Single3 = 2, Single4 = 3, UByte4 = 5, Short2 = 6, Short4 = 7,
        NByte4 = 8, NShort2 = 9, NShort4 = 10, Half2 = 13, Half4 = 14;

    // VertexUsage
    private const byte UsagePosition = 0;

    public static MdlGeometry Read(MdlFile mdl, SurfaceKind kind)
    {
        var result = new MdlGeometry();
        var data = mdl.Data;
        var fh = mdl.FileHeader;
        var dataOffset = (long)FileHeaderSize + fh.RuntimeSize + fh.StackSize;
        if (mdl.Lods.Length == 0 || mdl.ModelHeader.MeshCount == 0) return result;

        var lod = mdl.Lods[0];
        var vertexBase = (long)fh.VertexOffset[0] - dataOffset;
        var indexBase = (long)fh.IndexOffset[0] - dataOffset;

        void ReadMeshes(int first, int count, SurfaceKind k, List<Tri> output)
        {
            for (var mi = first; mi < first + count && mi < mdl.Meshes.Length; mi++)
            {
                try
                {
                    ReadMesh(mdl, data, dataOffset, vertexBase, indexBase, mi, k, output, result.Warnings);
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
        return result;
    }

    private static void ReadMesh(MdlFile mdl, byte[] data, long dataOffset, long vertexBase, long indexBase, int mi,
        SurfaceKind kind, List<Tri> output, List<string> warnings)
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
            positions[v] = ReadPosition(data, off, pe.Type);
        }

        var idxStart = dataOffset + indexBase + (long)mesh.StartIndex * 2;
        var indices = new int[mesh.IndexCount];
        for (var i = 0; i < mesh.IndexCount; i++)
        {
            var o = idxStart + (long)i * 2;
            if (o < 0 || o + 2 > data.Length) throw new InvalidDataException("index buffer out of range");
            indices[i] = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)o));
        }

        for (var i = 0; i + 2 < indices.Length; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            if (a >= positions.Length || b >= positions.Length || c >= positions.Length)
            {
                warnings.Add($"mesh {mi}: index out of range");
                continue;
            }
            output.Add(new Tri(positions[a], positions[b], positions[c], kind));
        }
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
}
