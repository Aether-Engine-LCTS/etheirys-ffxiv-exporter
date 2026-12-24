using System.Numerics;
using System.Reflection;
using EtheirysExporter;
using Lumina.Data;
using Lumina.Data.Files;

namespace EtheirysExporter.Tests;

public class PcbRasterizerTests
{
    private static HeightGrid Grid(int w = 16, int d = 16) => new(0, 0, w, d, 2);

    [Fact]
    public void PcbMesh_ParsesTreeWithRawAndCompressedVertices()
    {
        // child holds compressed vertices, root holds raw vertices
        var child = new Synthetic.Node(
            new(), new() { new(8, 3, 0), new(16, 3, 0), new(8, 3, 8), new(16, 3, 8) },
            new() { (0, 1, 2), (1, 3, 2) });
        var root = new Synthetic.Node(
            new() { new(0, 1, 0), new(8, 1, 0), new(0, 1, 8) },
            new(), new() { (0, 1, 2) }, Child1: child);
        var bytes = Synthetic.Pcb(root);

        Assert.False(PcbReader.IsList(bytes));
        var tris = PcbReader.ReadMesh(bytes, SurfaceKind.Structure);
        Assert.Equal(3, tris.Count);
        Assert.Contains(tris, t => Vector3.Distance(t.A, new Vector3(8, 3, 0)) < 1e-3f && Vector3.Distance(t.B, new Vector3(16, 3, 0)) < 1e-3f);
    }

    [Fact]
    public void PcbList_MapsEntriesToTerrainChunkNames()
    {
        var bytes = Synthetic.PcbList((1313, new Vector3(-128, 0, -128), new Vector3(0, 50, 0)), (1414, Vector3.Zero, new Vector3(128, 50, 128)));
        Assert.True(PcbReader.IsList(bytes));
        var list = PcbReader.ReadList(bytes);
        Assert.Equal(2, list.Entries.Count);
        Assert.Equal("tr1313.pcb", list.Entries[0].FileName);
        Assert.Equal(128, list.Entries[1].Bounds.Max.X);
    }

    [Fact]
    public void Rasterizer_SamplesExactHeightsAtOneYalmPerCell()
    {
        // A ramp rising 1 yalm per yalm along +X from x=0..8, flat along Z, height 10 at x=0.
        var ramp = Synthetic.Quad(0, 0, 8, 8, 10, 18, 10, 18, SurfaceKind.Terrain);
        var node = new Synthetic.Node(ramp.SelectMany(t => new[] { t.A, t.B, t.C }).ToList(), new(),
            Enumerable.Range(0, 2).Select(i => (i * 3, i * 3 + 1, i * 3 + 2)).ToList());
        var tris = PcbReader.ReadMesh(Synthetic.Pcb(node), SurfaceKind.Terrain);

        var g = Grid();
        g.Rasterize(tris);
        g.Resolve();
        for (var i = 0; i < 8; i++)
            for (var j = 0; j < 8; j++)
                Assert.Equal(10 + i + 0.5f, g.GetHeight(i, j), 3);
        Assert.True(float.IsNaN(g.GetHeight(10, 10)));
        Assert.Equal((byte)SurfaceKind.Terrain, g.Kinds[g.Index(0, 3, 3)]);
        Assert.Equal((byte)SurfaceKind.Void, g.Kinds[g.Index(0, 10, 10)]);
    }

    [Fact]
    public void Rasterizer_MultiLayer_KeepsHighestWalkableAndSurfaceBelowBridge()
    {
        var ground = Synthetic.Quad(0, 0, 16, 16, 5, 5, 5, 5, SurfaceKind.Terrain);
        var bridgeTop = Synthetic.Quad(4, 0, 8, 16, 12, 12, 12, 12, SurfaceKind.Structure);
        var bridgeUnderside = Synthetic.Quad(4, 0, 8, 16, 11, 11, 11, 11, SurfaceKind.Structure, flip: true);

        var g = Grid();
        var (pos, neg) = HeightGrid.WindingTally(ground);
        g.UpSign = pos > neg ? 1 : -1;
        g.Rasterize(ground);
        g.Rasterize(bridgeTop);
        g.Rasterize(bridgeUnderside);
        g.Resolve();

        // under the bridge: top layer is the bridge deck, second layer is the ground; underside dropped
        Assert.Equal(12, g.GetHeight(5, 5, 0), 3);
        Assert.Equal((byte)SurfaceKind.Structure, g.Kinds[g.Index(0, 5, 5)]);
        Assert.Equal(5, g.GetHeight(5, 5, 1), 3);
        Assert.Equal((byte)SurfaceKind.Terrain, g.Kinds[g.Index(1, 5, 5)]);
        Assert.Equal(2, g.LayerCounts[5 * 16 + 5]);

        // beside the bridge: only ground
        Assert.Equal(5, g.GetHeight(12, 5, 0), 3);
        Assert.True(float.IsNaN(g.GetHeight(12, 5, 1)));
    }

    [Fact]
    public void Rasterizer_MergesDuplicateTerrainCollisionCopies()
    {
        var ground = Synthetic.Quad(0, 0, 16, 16, 7, 7, 7, 7, SurfaceKind.Terrain);
        var copy = Synthetic.Quad(0, 0, 16, 16, 7.01f, 7.01f, 7.01f, 7.01f, SurfaceKind.TerrainCollision);
        var g = Grid();
        g.Rasterize(ground);
        g.Rasterize(copy);
        g.Resolve();
        Assert.Equal(1, g.LayerCounts[3 * 16 + 3]);
        Assert.Equal((byte)SurfaceKind.Terrain, g.Kinds[g.Index(0, 3, 3)]);
    }
}

internal sealed class FakeSource : IGameSource
{
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Exists(string path) => Files.ContainsKey(path);
    public byte[]? ReadBytes(string path) => Files.TryGetValue(path, out var b) ? b : null;

    public List<Tri>? ReadTerrainPlate(string path, List<string> warnings, out List<Tri> water)
    {
        water = new List<Tri>();
        if (!Files.TryGetValue(path, out var bytes)) return null;
        var mdl = new MdlFile(); typeof(FileResource).GetProperty(nameof(FileResource.Data))!.SetValue(mdl, bytes);
        typeof(FileResource).GetProperty(nameof(FileResource.Reader))!.SetValue(mdl, new LuminaBinaryReader(bytes));
        mdl.LoadFile();
        var geo = MdlReader.Read(mdl, SurfaceKind.Terrain);
        warnings.AddRange(geo.Warnings);
        water = geo.WaterTriangles;
        return geo.Triangles;
    }
}

public class TerrainTests
{
    private static (List<Vector3> Positions, List<ushort> Indices) PlateMesh(Func<float, float, float> height, int n = 4, float half = 8)
    {
        var pos = new List<Vector3>();
        for (var j = 0; j <= n; j++)
            for (var i = 0; i <= n; i++)
            {
                float x = -half + 2 * half * i / n, z = -half + 2 * half * j / n;
                pos.Add(new Vector3(x, height(x, z), z));
            }
        var idx = new List<ushort>();
        for (var j = 0; j < n; j++)
            for (var i = 0; i < n; i++)
            {
                ushort a = (ushort)(j * (n + 1) + i), b = (ushort)(a + 1), c = (ushort)(a + n + 1), d = (ushort)(c + 1);
                idx.AddRange(new[] { a, b, c, b, d, c });
            }
        return (pos, idx);
    }

    [Theory]
    [InlineData((byte)2)]
    [InlineData((byte)14)]
    public void Mdl_PlateVerticesAreRead(byte type)
    {
        var (pos, idx) = PlateMesh((x, z) => 3 + 0.5f * x);
        var bytes = Synthetic.Mdl(pos, idx, type);
        var src = new FakeSource();
        src.Files["p.mdl"] = bytes;
        var warnings = new List<string>();
        var tris = src.ReadTerrainPlate("p.mdl", warnings, out _);
        Assert.Empty(warnings);
        Assert.NotNull(tris);
        Assert.Equal(idx.Count / 3, tris!.Count);
        Assert.All(tris, t => Assert.Equal(3 + 0.5f * t.A.X, t.A.Y, 2));
    }

    [Fact]
    public void Terrain_PlatesArePlacedAtCentres_AndSeamsMatch()
    {
        // world height = 20 + 0.25 * worldX, split across plates at x = 0
        float H(float wx) => 20 + 0.25f * wx;
        var src = new FakeSource();
        src.Files["bg/z/bgplate/terrain.tera"] = Synthetic.Tera(16, (-1, 0), (0, 0));
        var left = PlateMesh((x, z) => H(x - 8));
        var right = PlateMesh((x, z) => H(x + 8));
        src.Files["bg/z/bgplate/0000.mdl"] = Synthetic.Mdl(left.Positions, left.Indices);
        src.Files["bg/z/bgplate/0001.mdl"] = Synthetic.Mdl(right.Positions, right.Indices);

        var warnings = new List<string>();
        var terrain = TerrainLoader.Load(src, "bg/z/", warnings);
        Assert.NotNull(terrain);
        Assert.Equal(2, terrain!.Plates);
        Assert.Empty(warnings);
        Assert.Equal(-16, terrain.Bounds!.Value.Min.X);
        Assert.Equal(16, terrain.Bounds!.Value.Max.X);

        var g = new HeightGrid(-16, 0, 32, 16, 2);
        g.Rasterize(terrain.Triangles);
        g.Resolve();
        for (var i = 0; i < 32; i++)
        {
            var expected = H(g.CellCenterX(i));
            Assert.Equal(expected, g.GetHeight(i, 7), 3);
        }
        // seam at x = 0 between cells 15 and 16 is continuous
        Assert.Equal(g.GetHeight(15, 7) + 0.25f, g.GetHeight(16, 7), 3);
    }
}

public class SerializationTests
{
    [Fact]
    public void Heightmap_GzipRoundTrip_PreservesValuesAndNaNVoid()
    {
        var dir = Path.Combine(Path.GetTempPath(), "etheirys-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var g = new HeightGrid(-8, -8, 16, 16, 2);
            g.Rasterize(Synthetic.Quad(-8, -8, 0, 8, 1, 2, 3, 4, SurfaceKind.Terrain));
            g.Resolve();
            var path = Path.Combine(dir, "heightmap.f32.gz");
            HeightmapCodec.WriteFloat32Gz(path, g.Heights.AsSpan(0, 16 * 16));
            var back = HeightmapCodec.ReadFloat32Gz(path);
            Assert.Equal(256, back.Length);
            for (var k = 0; k < 256; k++)
            {
                if (float.IsNaN(g.Heights[k])) Assert.True(float.IsNaN(back[k]));
                else Assert.Equal(g.Heights[k], back[k]);
            }
            Assert.Contains(back, float.IsNaN);
            Assert.Contains(back, v => !float.IsNaN(v));

            var sp = Path.Combine(dir, "surface.u8.gz");
            HeightmapCodec.WriteGz(sp, g.Kinds.AsSpan(0, 256));
            Assert.Equal(g.Kinds.Take(256), HeightmapCodec.ReadGz(sp));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void AdjacencyGraph_GroupsZoneLinesByDestination()
    {
        var lines = new[]
        {
            new ZoneLineRecord(130, 1, 0, 0, 0, 131, 10, null, null, null, 0),
            new ZoneLineRecord(130, 2, 1, 0, 0, 131, 11, null, null, null, 0),
            new ZoneLineRecord(130, 3, 2, 0, 0, 128, 12, null, null, null, 0),
            new ZoneLineRecord(131, 4, 3, 0, 0, 130, 13, null, null, null, 0),
        };
        var graph = AdjacencyGraph.Build(lines, new HashSet<uint> { 130, 131 });
        var json = System.Text.Json.JsonSerializer.SerializeToNode(graph, HeightmapCodec.Json)!;
        var edges = json["edges"]!.AsArray();
        Assert.Equal(3, edges.Count);
        var e = edges.Single(x => (uint)x!["from"]! == 130 && (uint)x["to"]! == 131)!;
        Assert.Equal(2, (int)e["zoneLines"]!);
        var toCity = edges.Single(x => (uint)x!["to"]! == 128)!;
        Assert.False((bool)toCity["toExported"]!);
    }

    [Fact]
    public void Catalog_BasePathAndSelection()
    {
        Assert.Equal("bg/ffxiv/wil_w1/fld/w1f1/", Catalog.BasePathFromBg("ffxiv/wil_w1/fld/w1f1/level/w1f1"));
        TerritoryInfo T(uint id, string bg) => new(id, "x", bg, Catalog.BasePathFromBg(bg), 0, 0, "", 0, "", 0, "", 0, "", 100, 0, 0, 0);
        var all = new List<TerritoryInfo>
        {
            T(130, "ffxiv/wil_w1/fld/w1f1/level/w1f1"),
            T(140, "ffxiv/wil_w1/fld/w1f1/level/w1f1"), // instanced copy
            T(131, "ffxiv/wil_w1/twn/w1t1/level/w1t1"),
            T(999, "ffxiv/dungeon/dungeon_w1/level/x"),
        };
        var overworld = Catalog.Select(all, new Options());
        Assert.Equal(new uint[] { 130, 131 }, overworld.Select(t => t.Id));
        Assert.Equal(4, Catalog.Select(all, new Options { AllTerritories = true }).Count);
        Assert.Equal(new uint[] { 140 }, Catalog.Select(all, new Options { Zones = new List<uint> { 140 } }).Select(t => t.Id));
    }

    [Fact]
    public void Options_ParseFlags()
    {
        var o = Options.Parse(new[] { "--sqpack", "a", "--out", "b", "--zones", "130,131", "--mode", "all", "--filter", "uld" });
        Assert.Equal("a", o.Sqpack);
        Assert.Equal("b", o.Out);
        Assert.Equal(new uint[] { 130, 131 }, o.Zones);
        Assert.True(o.AllTerritories);
        Assert.Equal("uld", o.Filter);
        Assert.Throws<ArgumentException>(() => Options.Parse(new[] { "--bogus" }));
    }
}
