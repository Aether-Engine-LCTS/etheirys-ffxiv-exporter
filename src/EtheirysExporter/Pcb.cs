using System.Buffers.Binary;
using System.Numerics;

namespace EtheirysExporter;

internal readonly record struct Bounds3(Vector3 Min, Vector3 Max);

internal sealed record PcbListEntry(uint MeshId, Bounds3 Bounds)
{
    /// <summary>
    /// Terrain collision chunks are stored next to list.pcb. The game zero-pads the id to four digits
    /// (tr0915.pcb); the unpadded name (tr915.pcb) is kept as a fallback.
    /// </summary>
    public string FileName => $"tr{MeshId:D4}.pcb";

    public IEnumerable<string> FileNameCandidates
    {
        get
        {
            yield return $"tr{MeshId:D4}.pcb";
            var plain = $"tr{MeshId}.pcb";
            if (plain != FileName) yield return plain;
        }
    }
}

internal sealed class PcbList
{
    public Bounds3 Bounds { get; init; }
    public List<PcbListEntry> Entries { get; } = new();
}

/// <summary>
/// Reader for FFXIV player-collision binaries (.pcb). Layout per FFXIVClientStructs BGCollision
/// and Physis: a 16-byte file header followed by a binary tree of nodes. Each node is 0x30 bytes:
/// magic, version, child1 offset, child2 offset (relative to the node start), AABB (6 floats),
/// u16 compressed vertex count, u16 triangle count, u16 raw vertex count, u16 padding; then
/// raw float3 vertices, compressed ushort3 vertices (0..65535 mapped onto the node AABB),
/// then 12-byte triangles (3 byte indices + padding + u64 material).
/// list.pcb is a different format: u32 entry count, AABB, pad, then entries (u32 id, AABB, pad).
/// </summary>
internal static class PcbReader
{
    private const int NodeHeaderSize = 0x30;

    public static bool IsList(ReadOnlySpan<byte> data) =>
        data.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(data) != 0;

    public static PcbList ReadList(ReadOnlySpan<byte> data)
    {
        if (data.Length < 32) throw new InvalidDataException("list.pcb too small");
        var count = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (count == 0) throw new InvalidDataException("not a list.pcb");
        var list = new PcbList { Bounds = ReadBounds(data[4..]) };
        var pos = 32;
        for (var i = 0; i < count; i++)
        {
            if (pos + 32 > data.Length) throw new InvalidDataException("list.pcb truncated");
            var id = BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
            var b = ReadBounds(data[(pos + 4)..]);
            list.Entries.Add(new PcbListEntry(id, b));
            pos += 32;
        }
        return list;
    }

    /// <summary>Reads only the root node AABB of a mesh .pcb (cheap bounds pass, no triangle decode).</summary>
    public static Bounds3 ReadMeshBounds(ReadOnlySpan<byte> data)
    {
        if (data.Length < 16 + NodeHeaderSize) throw new InvalidDataException("pcb too small");
        if (BinaryPrimitives.ReadUInt32LittleEndian(data) != 0) throw new InvalidDataException("pcb is a list, not a mesh");
        return ReadBounds(data[(16 + 0x10)..]);
    }

    /// <summary>Reads all triangles of a mesh .pcb in the mesh's own (usually local or world) space.</summary>
    public static List<Tri> ReadMesh(ReadOnlySpan<byte> data, SurfaceKind kind)
    {
        if (data.Length < 16 + NodeHeaderSize) throw new InvalidDataException("pcb too small");
        if (BinaryPrimitives.ReadUInt32LittleEndian(data) != 0) throw new InvalidDataException("pcb is a list, not a mesh");
        var tris = new List<Tri>();
        var visited = new HashSet<int>();
        ReadNode(data, 16, kind, tris, visited, 0);
        return tris;
    }

    private static void ReadNode(ReadOnlySpan<byte> data, int start, SurfaceKind kind, List<Tri> tris, HashSet<int> visited, int depth)
    {
        if (depth > 256) throw new InvalidDataException("pcb tree too deep");
        if (start < 0 || start + NodeHeaderSize > data.Length) throw new InvalidDataException("pcb node out of range");
        if (!visited.Add(start)) return;

        var child1 = BinaryPrimitives.ReadInt32LittleEndian(data[(start + 0x08)..]);
        var child2 = BinaryPrimitives.ReadInt32LittleEndian(data[(start + 0x0C)..]);
        var bounds = ReadBounds(data[(start + 0x10)..]);
        var nCompressed = BinaryPrimitives.ReadUInt16LittleEndian(data[(start + 0x28)..]);
        var nPrims = BinaryPrimitives.ReadUInt16LittleEndian(data[(start + 0x2A)..]);
        var nRaw = BinaryPrimitives.ReadUInt16LittleEndian(data[(start + 0x2C)..]);

        var p = start + NodeHeaderSize;
        var rawStart = p;
        p += nRaw * 12;
        var compStart = p;
        p += nCompressed * 6;
        var primStart = p;
        p += nPrims * 12;
        if (p > data.Length) throw new InvalidDataException("pcb node data truncated");

        Vector3 Vertex(ReadOnlySpan<byte> data, int start, int nRaw, int nCompressed, int rawStart, int compStart, Bounds3 bounds, int idx)
        {
            if (idx < nRaw)
            {
                var o = rawStart + idx * 12;
                return new Vector3(ReadF32(data[o..]), ReadF32(data[(o + 4)..]), ReadF32(data[(o + 8)..]));
            }
            idx -= nRaw;
            if (idx >= nCompressed) throw new InvalidDataException("pcb vertex index out of range");
            var c = compStart + idx * 6;
            var size = bounds.Max - bounds.Min;
            return new Vector3(
                bounds.Min.X + size.X * BinaryPrimitives.ReadUInt16LittleEndian(data[c..]) / 65535f,
                bounds.Min.Y + size.Y * BinaryPrimitives.ReadUInt16LittleEndian(data[(c + 2)..]) / 65535f,
                bounds.Min.Z + size.Z * BinaryPrimitives.ReadUInt16LittleEndian(data[(c + 4)..]) / 65535f);
        }

        for (var i = 0; i < nPrims; i++)
        {
            var o = primStart + i * 12;
            tris.Add(new Tri(Vertex(data, start, nRaw, nCompressed, rawStart, compStart, bounds, data[o]), Vertex(data, start, nRaw, nCompressed, rawStart, compStart, bounds, data[o + 1]), Vertex(data, start, nRaw, nCompressed, rawStart, compStart, bounds, data[o + 2]), kind));
        }

        if (child1 != 0) ReadNode(data, start + child1, kind, tris, visited, depth + 1);
        if (child2 != 0) ReadNode(data, start + child2, kind, tris, visited, depth + 1);
    }

    private static Bounds3 ReadBounds(ReadOnlySpan<byte> d) => new(
        new Vector3(ReadF32(d), ReadF32(d[4..]), ReadF32(d[8..])),
        new Vector3(ReadF32(d[12..]), ReadF32(d[16..]), ReadF32(d[20..])));

    private static float ReadF32(ReadOnlySpan<byte> d) => BinaryPrimitives.ReadSingleLittleEndian(d);
}
