using System.Numerics;
using EtheirysExporter;

namespace EtheirysExporter.Tests;

/// <summary>Builders for synthetic binary fixtures that mirror the documented game formats.</summary>
internal static class Synthetic
{
    public sealed record Node(List<Vector3> Raw, List<Vector3> Compressed, List<(int A, int B, int C)> Tris, Node? Child1 = null, Node? Child2 = null);

    /// <summary>Serializes a mesh .pcb: 16-byte file header then a binary tree of 0x30-byte nodes.</summary>
    public static byte[] Pcb(Node root)
    {
        var body = new MemoryStream();
        WriteNode(body, root);
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(0u); // 0 => mesh, not list
        w.Write(1u); // version
        w.Write(0u);
        w.Write(0u);
        w.Write(body.ToArray());
        return ms.ToArray();
    }

    private static int WriteNode(MemoryStream ms, Node n)
    {
        var start = (int)ms.Position;
        var all = n.Raw.Concat(n.Compressed).ToList();
        var min = all.Count > 0 ? all.Aggregate(Vector3.Min) : Vector3.Zero;
        var max = all.Count > 0 ? all.Aggregate(Vector3.Max) : Vector3.Zero;
        var w = new BinaryWriter(ms);
        w.Write(0u); w.Write(0u); // magic, version
        var child1Pos = ms.Position; w.Write(0);
        var child2Pos = ms.Position; w.Write(0);
        foreach (var f in new[] { min.X, min.Y, min.Z, max.X, max.Y, max.Z }) w.Write(f);
        w.Write((ushort)n.Compressed.Count);
        w.Write((ushort)n.Tris.Count);
        w.Write((ushort)n.Raw.Count);
        w.Write((ushort)0);
        foreach (var v in n.Raw) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
        var size = max - min;
        ushort Q(float v, float lo, float s) => s == 0 ? (ushort)0 : (ushort)Math.Clamp(MathF.Round((v - lo) / s * 65535f), 0, 65535);
        foreach (var v in n.Compressed)
        {
            w.Write(Q(v.X, min.X, size.X)); w.Write(Q(v.Y, min.Y, size.Y)); w.Write(Q(v.Z, min.Z, size.Z));
        }
        foreach (var (a, b, c) in n.Tris)
        {
            w.Write((byte)a); w.Write((byte)b); w.Write((byte)c); w.Write((byte)0);
            w.Write(0ul);
        }
        if (n.Child1 != null)
        {
            var c1 = WriteNode(ms, n.Child1);
            Patch(ms, child1Pos, c1 - start);
        }
        if (n.Child2 != null)
        {
            var c2 = WriteNode(ms, n.Child2);
            Patch(ms, child2Pos, c2 - start);
        }
        return start;
    }

    private static void Patch(MemoryStream ms, long at, int value)
    {
        var end = ms.Position;
        ms.Position = at;
        ms.Write(BitConverter.GetBytes(value));
        ms.Position = end;
    }

    public static byte[] PcbList(params (uint Id, Vector3 Min, Vector3 Max)[] entries)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write((uint)entries.Length);
        for (var i = 0; i < 6; i++) w.Write(0f);
        w.Write(0u);
        foreach (var e in entries)
        {
            w.Write(e.Id);
            w.Write(e.Min.X); w.Write(e.Min.Y); w.Write(e.Min.Z);
            w.Write(e.Max.X); w.Write(e.Max.Y); w.Write(e.Max.Z);
            w.Write(0u);
        }
        return ms.ToArray();
    }

    /// <summary>Two triangles covering the axis-aligned rectangle [x0,x1] x [z0,z1] at heights given per corner.</summary>
    public static List<Tri> Quad(float x0, float z0, float x1, float z1, float y00, float y10, float y01, float y11, SurfaceKind kind, bool flip = false)
    {
        var a = new Vector3(x0, y00, z0);
        var b = new Vector3(x1, y10, z0);
        var c = new Vector3(x0, y01, z1);
        var d = new Vector3(x1, y11, z1);
        // Choose winding so the geometric normal points +Y unless flipped.
        return flip
            ? new List<Tri> { new(a, c, b, kind), new(b, c, d, kind) }
            : new List<Tri> { new(a, b, c, kind), new(b, d, c, kind) };
    }

    /// <summary>
    /// Builds a minimal .mdl with one LOD0 mesh. Positions are float3 in stream 0, indices u16.
    /// Layout: 0x44 file header, one vertex declaration (17 slots), u16 string count, u16 pad, u32 string size,
    /// 0x38 model header, element ids, 3 LOD structs (0x3C each), meshes (0x24 each), then padding up to
    /// 0x44 + runtime + stack, then vertex and index buffers.
    /// </summary>
    public static byte[] Mdl(IReadOnlyList<Vector3> positions, IReadOnlyList<ushort> indices, byte positionType = 2)
    {
        const int declSize = 17 * 8;
        const int modelHeader = 0x38;
        const int lodSize = 0x3C;
        const int meshSize = 0x24;
        var runtimeStart = 0x44 + declSize + 8;
        var headersEnd = runtimeStart + modelHeader + 3 * lodSize + meshSize;
        var dataStart = (headersEnd + 15) / 16 * 16;

        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        // file header
        w.Write(0x01000006u); // version
        w.Write(0u); // stack
        w.Write((uint)(dataStart - 0x44)); // runtime size
        w.Write((ushort)1); // vertex declarations
        w.Write((ushort)0); // materials
        var compSize = positionType == 14 ? 8 : 12;
        w.Write((uint)dataStart); w.Write(0u); w.Write(0u); // vertex offsets
        var indexOffset = dataStart + positions.Count * compSize;
        w.Write((uint)indexOffset); w.Write(0u); w.Write(0u); // index offsets
        w.Write((uint)(positions.Count * compSize)); w.Write(0u); w.Write(0u);
        w.Write((uint)(indices.Count * 2)); w.Write(0u); w.Write(0u);
        w.Write((byte)1); w.Write((byte)0); w.Write((byte)0); w.Write((byte)0);
        if (ms.Position != 0x44) throw new Exception("header size " + ms.Position);

        // declaration: position element then terminator stream=255
        w.Write((byte)0); w.Write((byte)0); w.Write(positionType); w.Write((byte)0); w.Write((byte)0); w.Write(new byte[3]);
        w.Write((byte)255); w.Write(new byte[7]);
        for (var i = 2; i < 17; i++) w.Write(new byte[8]);

        w.Write((ushort)0); w.Write((ushort)0); w.Write(0u); // strings

        // model header
        var mh = new byte[modelHeader];
        BitConverter.GetBytes((ushort)1).CopyTo(mh, 4); // MeshCount
        ms.Write(mh);

        // LODs
        for (var l = 0; l < 3; l++)
        {
            var lod = new byte[lodSize];
            if (l == 0)
            {
                BitConverter.GetBytes((ushort)0).CopyTo(lod, 0); // MeshIndex
                BitConverter.GetBytes((ushort)1).CopyTo(lod, 2); // MeshCount
                BitConverter.GetBytes((uint)dataStart).CopyTo(lod, 0x2C + 4); // placeholder, fixed below
            }
            ms.Write(lod);
        }

        // mesh
        w.Write((ushort)positions.Count);
        w.Write((ushort)0);
        w.Write((uint)indices.Count);
        w.Write((ushort)0); // material
        w.Write((ushort)0); // submesh index
        w.Write((ushort)0); // submesh count
        w.Write((ushort)0); // bone table
        w.Write(0u); // start index
        w.Write(0u); w.Write(0u); w.Write(0u); // vertex buffer offsets
        w.Write((byte)compSize); w.Write((byte)0); w.Write((byte)0); // strides
        w.Write((byte)1); // stream count

        while (ms.Position < dataStart) w.Write((byte)0);
        foreach (var p in positions)
        {
            if (positionType == 14)
            {
                w.Write((Half)p.X); w.Write((Half)p.Y); w.Write((Half)p.Z); w.Write((Half)1);
            }
            else { w.Write(p.X); w.Write(p.Y); w.Write(p.Z); }
        }
        foreach (var i in indices) w.Write(i);
        return ms.ToArray();
    }

    public static byte[] Tera(int plateSize, params (short X, short Z)[] plates)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(0x01000003u);
        w.Write((uint)plates.Length);
        w.Write((uint)plateSize);
        w.Write(0f); w.Write(1f);
        w.Write(new byte[32]);
        foreach (var p in plates) { w.Write(p.X); w.Write(p.Z); }
        return ms.ToArray();
    }
}
