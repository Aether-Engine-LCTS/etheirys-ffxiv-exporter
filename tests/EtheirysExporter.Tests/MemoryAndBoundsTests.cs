using System.Diagnostics;
using System.Numerics;
using System.Text.Json.Nodes;
using EtheirysExporter;

namespace EtheirysExporter.Tests;

internal static class Fixtures
{
    public static TerritoryInfo T(uint id, string name, string bg) =>
        new(id, name, bg, Catalog.BasePathFromBg(bg), 1, 0, name, 0, "", 0, "", 0, "", 100, 0, 0, 0);

    public static byte[] PcbOf(List<Tri> tris)
    {
        var verts = tris.SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
        var idx = Enumerable.Range(0, tris.Count).Select(i => (i * 3, i * 3 + 1, i * 3 + 2)).ToList();
        return Synthetic.Pcb(new Synthetic.Node(verts, new(), idx));
    }

    public static string TempDir() => Path.Combine(Path.GetTempPath(), "etheirys-mem-" + Guid.NewGuid().ToString("N"));
}

public class ChunkNameTests
{
    [Fact]
    public void ListEntries_PreferFourDigitZeroPaddedChunkNames()
    {
        var list = PcbReader.ReadList(Synthetic.PcbList((915, new Vector3(-128, 0, -128), new Vector3(0, 50, 0)), (7, Vector3.Zero, new Vector3(8, 1, 8))));
        Assert.Equal(new[] { "tr0915.pcb", "tr915.pcb" }, list.Entries[0].FileNameCandidates.ToArray());
        Assert.Equal(new[] { "tr0007.pcb", "tr7.pcb" }, list.Entries[1].FileNameCandidates.ToArray());
    }

    [Theory]
    [InlineData("tr0915.pcb")]
    [InlineData("tr915.pcb")]
    public void TerrainChunks_AreFoundWithEitherPadding(string fileName)
    {
        var src = new FakeSource();
        const string b = "bg/ffxiv/test/twn/pad/";
        src.Files[b + "collision/list.pcb"] = Synthetic.PcbList((915, new Vector3(-8, 0, -8), new Vector3(8, 10, 8)));
        src.Files[b + "collision/" + fileName] = Fixtures.PcbOf(Synthetic.Quad(-8, -8, 8, 8, 4, 4, 4, 4, SurfaceKind.TerrainCollision));
        var outRoot = Fixtures.TempDir();
        try
        {
            var t = Fixtures.T(128, "pad", "ffxiv/test/twn/pad/level/pad");
            var s = new ZoneExporter(src, null, new Options()).Export(t, outRoot, new Dictionary<uint, TerritoryInfo>());
            Assert.Equal("ok", s.Status);
            Assert.DoesNotContain(s.Warnings, w => w.Contains("listed in list.pcb but not found"));
            var heights = HeightmapCodec.ReadFloat32Gz(Path.Combine(outRoot, "zones", t.Folder, "heightmap.f32.gz"));
            Assert.All(heights, h => Assert.Equal(4f, h, 3));
        }
        finally { if (Directory.Exists(outRoot)) Directory.Delete(outRoot, true); }
    }

    [Fact]
    public void PlacedPathCandidates_NormalizeSlashesNullsAndRelativePaths()
    {
        var c = ZoneExporter.PlacedPathCandidates("\\Bg\\Common\\Collision\\Foo.PCB\0", "bg/ffxiv/a/").ToList();
        Assert.Equal("bg/common/collision/foo.pcb", c[0]);
        var rel = ZoneExporter.PlacedPathCandidates("collision/bar", "bg/ffxiv/a/").ToList();
        Assert.Contains("collision/bar.pcb", rel);
        Assert.Contains("bg/ffxiv/a/collision/bar.pcb", rel);
    }
}

public class BoundsTests
{
    [Fact]
    public void DistantTerrainCollisionChunk_DoesNotBlowUpTheGrid()
    {
        // Terrain plates cover x,z in [-16, 16]; a list.pcb chunk sits 20,000 yalms away (skybox/background).
        var src = new FakeSource();
        const string b = "bg/ffxiv/test/fld/out/";
        src.Files[b + "bgplate/terrain.tera"] = Synthetic.Tera(16, (-1, -1), (0, -1), (-1, 0), (0, 0));
        var (pos, idx) = Plate();
        for (var i = 0; i < 4; i++) src.Files[$"{b}bgplate/{i:D4}.mdl"] = Synthetic.Mdl(pos, idx);
        src.Files[b + "collision/list.pcb"] = Synthetic.PcbList(
            (1, new Vector3(-16, 0, -16), new Vector3(16, 50, 16)),
            (2, new Vector3(20000, 0, 20000), new Vector3(20100, 50, 20100)));
        src.Files[b + "collision/tr0001.pcb"] = Fixtures.PcbOf(Synthetic.Quad(-16, -16, 16, 16, 3, 3, 3, 3, SurfaceKind.TerrainCollision));
        src.Files[b + "collision/tr0002.pcb"] = Fixtures.PcbOf(Synthetic.Quad(20000, 20000, 20100, 20100, 3, 3, 3, 3, SurfaceKind.TerrainCollision));

        var outRoot = Fixtures.TempDir();
        try
        {
            var t = Fixtures.T(200, "out", "ffxiv/test/fld/out/level/out");
            var s = new ZoneExporter(src, null, new Options()).Export(t, outRoot, new Dictionary<uint, TerritoryInfo>());
            Assert.Equal("ok", s.Status);
            Assert.True(s.Width <= 32 + 2 * 256 && s.Depth <= 32 + 2 * 256, $"grid {s.Width}x{s.Depth}");
            Assert.True(s.Width >= 32 && s.Depth >= 32, $"grid {s.Width}x{s.Depth}");
        }
        finally { if (Directory.Exists(outRoot)) Directory.Delete(outRoot, true); }
    }

    [Fact]
    public void CityWithoutTerrain_IgnoresOutlierListChunk()
    {
        var src = new FakeSource();
        const string b = "bg/ffxiv/test/twn/city/";
        var entries = new List<(uint, Vector3, Vector3)>();
        for (uint k = 0; k < 4; k++)
        {
            float x0 = -256 + 128 * k;
            entries.Add((k + 1, new Vector3(x0, 0, -256), new Vector3(x0 + 128, 50, 256)));
            src.Files[b + $"collision/tr{k + 1:D4}.pcb"] = Fixtures.PcbOf(Synthetic.Quad(x0, -256, x0 + 128, 256, 5, 5, 5, 5, SurfaceKind.TerrainCollision));
        }
        entries.Add((99, new Vector3(30000, 0, 0), new Vector3(30100, 50, 100)));
        src.Files[b + "collision/tr0099.pcb"] = Fixtures.PcbOf(Synthetic.Quad(30000, 0, 30100, 100, 5, 5, 5, 5, SurfaceKind.TerrainCollision));
        src.Files[b + "collision/list.pcb"] = Synthetic.PcbList(entries.ToArray());

        var outRoot = Fixtures.TempDir();
        try
        {
            var t = Fixtures.T(201, "city", "ffxiv/test/twn/city/level/city");
            var s = new ZoneExporter(src, null, new Options()).Export(t, outRoot, new Dictionary<uint, TerritoryInfo>());
            Assert.Equal("ok", s.Status);
            Assert.Equal(512, s.Width);
            Assert.Contains(s.Warnings, w => w.Contains("far from the rest of the zone"));
        }
        finally { if (Directory.Exists(outRoot)) Directory.Delete(outRoot, true); }
    }

    [Fact]
    public void GridOverMaxCells_IsSkippedWithWarning()
    {
        var src = new FakeSource();
        const string b = "bg/ffxiv/test/twn/cap/";
        src.Files[b + "collision/list.pcb"] = Synthetic.PcbList((1, new Vector3(-500, 0, -500), new Vector3(500, 50, 500)));
        src.Files[b + "collision/tr0001.pcb"] = Fixtures.PcbOf(Synthetic.Quad(-500, -500, 500, 500, 5, 5, 5, 5, SurfaceKind.TerrainCollision));
        var outRoot = Fixtures.TempDir();
        try
        {
            var t = Fixtures.T(202, "cap", "ffxiv/test/twn/cap/level/cap");
            var s = new ZoneExporter(src, null, new Options { MaxCells = 10_000 }).Export(t, outRoot, new Dictionary<uint, TerritoryInfo>());
            Assert.Equal("no-geometry", s.Status);
            Assert.Contains(s.Warnings, w => w.Contains("exceeds the limit"));
        }
        finally { if (Directory.Exists(outRoot)) Directory.Delete(outRoot, true); }
    }

    internal static (List<Vector3> Positions, List<ushort> Indices) Plate()
    {
        var pos = new List<Vector3>();
        for (var j = 0; j <= 4; j++)
            for (var i = 0; i <= 4; i++)
                pos.Add(new Vector3(-8 + 4 * i, 3, -8 + 4 * j));
        var idx = new List<ushort>();
        for (var j = 0; j < 4; j++)
            for (var i = 0; i < 4; i++)
            {
                ushort a = (ushort)(j * 5 + i), b = (ushort)(a + 1), c = (ushort)(a + 5), d = (ushort)(c + 1);
                idx.AddRange(new[] { a, b, c, b, d, c });
            }
        return (pos, idx);
    }
}

public class LargeGridMemoryTests
{
    /// <summary>
    /// 2500x2500 cells of terrain quads plus a duplicate terrain-collision copy and bridge strips
    /// (multi-layer cells). Checks correctness and that the managed heap held by the grid stays modest.
    /// </summary>
    [Fact]
    public void Large2500Grid_StaysWithinMemoryBudget()
    {
        const int n = 2500;
        var before = GC.GetTotalMemory(true);
        var g = new HeightGrid(0, 0, n, n, 2);
        var (pos, neg) = HeightGrid.WindingTally(Synthetic.Quad(0, 0, 10, 10, 0, 0, 0, 0, SurfaceKind.Terrain));
        g.UpSign = pos > neg ? 1 : -1;

        // terrain: 50x50 yalm quads, height depends on position; split each quad into 2 triangles
        var terrain = new List<Tri>();
        for (var z = 0; z < n; z += 25)
            for (var x = 0; x < n; x += 25)
            {
                float H(float px) => 10 + 0.01f * px;
                terrain.AddRange(Synthetic.Quad(x, z, x + 25, z + 25, H(x), H(x + 25), H(x), H(x + 25), SurfaceKind.Terrain));
            }
        g.Rasterize(terrain);
        var collision = terrain.Select(t => new Tri(t.A + new Vector3(0, 0.01f, 0), t.B + new Vector3(0, 0.01f, 0), t.C + new Vector3(0, 0.01f, 0), SurfaceKind.TerrainCollision)).ToList();
        g.Rasterize(collision);
        // bridges along x every 250 yalms, 5 yalms wide, with underside
        for (var z = 100; z < n; z += 250)
        {
            g.Rasterize(Synthetic.Quad(0, z, n, z + 5, 40, 40, 40, 40, SurfaceKind.Structure));
            g.Rasterize(Synthetic.Quad(0, z, n, z + 5, 39, 39, 39, 39, SurfaceKind.Structure, flip: true));
        }
        terrain.Clear(); collision.Clear();
        g.Resolve();
        g.RelabelTerrainCollision();
        var held = GC.GetTotalMemory(true) - before;

        // plain terrain cell
        Assert.Equal(10 + 0.01f * 50.5f, g.GetHeight(50, 50), 1);
        Assert.Equal(1, g.LayerCounts[50 * n + 50]);
        Assert.Equal((byte)SurfaceKind.Terrain, g.Kinds[g.Index(0, 50, 50)]);
        // bridge cell: deck on top, terrain below
        Assert.Equal(40, g.GetHeight(300, 102, 0), 3);
        Assert.Equal((byte)SurfaceKind.Structure, g.Kinds[g.Index(0, 300, 102)]);
        Assert.Equal(10 + 0.01f * 300.5f, g.GetHeight(300, 102, 1), 1);
        Assert.Equal(2, g.LayerCounts[102 * n + 300]);

        var cells = (long)n * n;
        // flat arrays: heights 2*4 + kinds 2 + counts 1 + top slot (4+1+1) + chain head 4 = ~21 bytes/cell,
        // plus pooled lower hits. Budget 40 bytes/cell leaves headroom but is far below per-cell List overhead.
        Assert.True(held < cells * 40, $"grid held {held / 1048576.0:0.0} MB for {cells} cells");
    }
}
