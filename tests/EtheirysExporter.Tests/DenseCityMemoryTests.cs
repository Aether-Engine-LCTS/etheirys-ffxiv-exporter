using System.Diagnostics;
using System.Numerics;
using EtheirysExporter;
using Lumina.Data.Parsing;
using Lumina.Data.Parsing.Layer;

namespace EtheirysExporter.Tests;

public class DenseHitPoolTests
{
    private static List<Tri> Flat(float y, SurfaceKind kind, bool flip = false) => Synthetic.Quad(0, 0, 16, 16, y, y, y, y, kind, flip);

    [Fact]
    public void DenseOverlappingDuplicates_StayBounded_AndResolveLikeTheGroundAndBridge()
    {
        var g = new HeightGrid(0, 0, 16, 16, 2);
        var (pos, _) = HeightGrid.WindingTally(Flat(0, SurfaceKind.Terrain));
        g.UpSign = pos > 0 ? 1 : -1;
        // 200 identical copies of the ground, 200 copies of a bridge deck, 200 undersides, plus a few distinct floors
        for (var n = 0; n < 200; n++)
        {
            g.Rasterize(Flat(5, SurfaceKind.Terrain));
            g.Rasterize(Flat(5, SurfaceKind.TerrainCollision));
            g.Rasterize(Flat(12, SurfaceKind.Structure));
            g.Rasterize(Flat(11, SurfaceKind.Structure, flip: true));
        }
        Assert.True(g.PooledHits <= 16 * 16 * 16, $"pooled {g.PooledHits}");
        g.Resolve();
        Assert.Equal(12, g.GetHeight(5, 5, 0), 3);
        Assert.Equal((byte)SurfaceKind.Structure, g.Kinds[g.Index(0, 5, 5)]);
        Assert.Equal(5, g.GetHeight(5, 5, 1), 3);
        Assert.Equal((byte)SurfaceKind.Terrain, g.Kinds[g.Index(1, 5, 5)]);
        Assert.Equal(2, g.LayerCounts[5 * 16 + 5]);
    }

    [Fact]
    public void HundredsOfDistinctHitsPerCell_AreCappedPerCell_AndKeepTheHighestSurfaces()
    {
        const int size = 32;
        var g = new HeightGrid(0, 0, size, size, 2);
        var (pos, _) = HeightGrid.WindingTally(Flat(0, SurfaceKind.Terrain));
        g.UpSign = pos > 0 ? 1 : -1;
        // 400 distinct surfaces per cell, spaced 0.5 yalms apart (heights 0.25 .. 199.75), highest first or shuffled
        var rng = new Random(7);
        var heights = Enumerable.Range(0, 400).Select(i => 0.25f + 0.5f * i).OrderBy(_ => rng.Next()).ToList();
        foreach (var y in heights) g.Rasterize(Flat(y, SurfaceKind.Structure));
        var cells = size * size;
        Assert.True(g.PooledHits <= cells * 16, $"pooled {g.PooledHits} for {cells} cells");
        g.Resolve();
        var top = 0.25f + 0.5f * 399;
        for (var i = 0; i < 16; i++)
        {
            Assert.Equal(top, g.GetHeight(i, i, 0), 3);
            Assert.Equal(top - 0.5f, g.GetHeight(i, i, 1), 3);
        }
    }

    [Fact]
    public void DenseCityGrid2500_WithOverlappingStacks_StaysWithinMemoryBudget()
    {
        const int n = 2500;
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var before = GC.GetTotalMemory(true);
        var rssBefore = Process.GetCurrentProcess().WorkingSet64;
        var g = new HeightGrid(0, 0, n, n, 2);
        var (pos, _) = HeightGrid.WindingTally(Synthetic.Quad(0, 0, 10, 10, 0, 0, 0, 0, SurfaceKind.Terrain));
        g.UpSign = pos > 0 ? 1 : -1;
        var ground = new List<Tri>();
        for (var z = 0; z < n; z += 25)
            for (var x = 0; x < n; x += 25)
                ground.AddRange(Synthetic.Quad(x, z, x + 25, z + 25, 10, 10, 10, 10, SurfaceKind.TerrainCollision));
        g.Rasterize(ground);
        ground.Clear();
        // city block: 40 overlapping copies each of 6 floors and their ceilings across the whole grid
        for (var copy = 0; copy < 40; copy++)
            for (var floor = 0; floor < 6; floor++)
            {
                g.Rasterize(Synthetic.Quad(0, 0, n, n, 20 + 6 * floor, 20 + 6 * floor, 20 + 6 * floor, 20 + 6 * floor, SurfaceKind.Structure));
                g.Rasterize(Synthetic.Quad(0, 0, n, n, 19 + 6 * floor, 19 + 6 * floor, 19 + 6 * floor, 19 + 6 * floor, SurfaceKind.Structure, flip: true));
            }
        // plus many distinct stacked surfaces in a central district
        for (var k = 0; k < 120; k++)
            g.Rasterize(Synthetic.Quad(800, 800, 1700, 1700, 60 + 0.7f * k, 60 + 0.7f * k, 60 + 0.7f * k, 60 + 0.7f * k, SurfaceKind.Structure));
        var pooled = g.PooledHits;
        g.Resolve();
        var held = GC.GetTotalMemory(true) - before;
        var rss = Process.GetCurrentProcess().PeakWorkingSet64;
        Console.WriteLine($"dense 2500: pooled {pooled}, held {held / 1048576.0:0.0} MB, peak RSS {rss / 1048576.0:0.0} MB (before {rssBefore / 1048576.0:0.0} MB)");

        var cells = (long)n * n;
        Assert.True(pooled <= cells * 16, $"pooled {pooled}");
        Assert.True(held < cells * 48, $"grid held {held / 1048576.0:0.0} MB for {cells} cells");
        // outside the district the highest of the 6 city floors (20..50) is on top, the next floor below
        Assert.Equal(50, g.GetHeight(100, 100, 0), 3);
        Assert.Equal(44, g.GetHeight(100, 100, 1), 3);
        // central district: highest stacked surface on top, next one below
        Assert.Equal(60 + 0.7f * 119, g.GetHeight(1000, 1000, 0), 2);
        Assert.Equal(60 + 0.7f * 118, g.GetHeight(1000, 1000, 1), 2);
        // outside district but in city block: top floor 20 + 30 = 50, next floor 44
        Assert.Equal(50, g.GetHeight(200, 2300, 0), 3);
        Assert.Equal(44, g.GetHeight(200, 2300, 1), 3);
    }
}

internal static class LayoutFixtures
{
    public static LayerCommon.InstanceObject Collision(uint id, string path) => new()
    {
        AssetType = LayerEntryType.CollisionBox,
        InstanceId = id,
        Transform = new Common.Transformation { Scale = new Common.Vector3 { X = 1, Y = 1, Z = 1 } },
        Object = new LayerCommon.CollisionBoxInstanceObject { CollisionAssetPath = path },
    };

    public static LayerCommon.InstanceObject Shared(uint id, string path) => new()
    {
        AssetType = LayerEntryType.SharedGroup,
        InstanceId = id,
        Transform = new Common.Transformation { Scale = new Common.Vector3 { X = 1, Y = 1, Z = 1 } },
        Object = new LayerCommon.SharedGroupInstanceObject { AssetPath = path },
    };

    public static LayerCommon.Layer Layer(params LayerCommon.InstanceObject[] objs) => new() { Name = "l", InstanceObjects = objs };

    public static LayerGroup Group(params LayerCommon.Layer[] layers) => new() { Layers = layers };
}

public class NestedSharedGroupTests
{
    [Fact]
    public void NestedSharedGroups_StopAtDepthCap()
    {
        // zone bg.lgb -> sgb0 -> sgb1 -> ... chain of 30, each with one collision box
        var lgb = new Dictionary<string, LayerCommon.Layer[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["bg/x/level/bg.lgb"] = new[] { LayoutFixtures.Layer(LayoutFixtures.Shared(1, "bg/x/sgb0.sgb")) },
        };
        var sgb = new Dictionary<string, LayerGroup[]>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < 30; i++)
        {
            var objs = new List<LayerCommon.InstanceObject> { LayoutFixtures.Collision((uint)(100 + i), $"bg/x/c{i}.pcb") };
            if (i < 29) objs.Add(LayoutFixtures.Shared((uint)(200 + i), $"bg/x/sgb{i + 1}.sgb"));
            sgb[$"bg/x/sgb{i}.sgb"] = new[] { LayoutFixtures.Group(LayoutFixtures.Layer(objs.ToArray())) };
        }
        var reader = new LayoutReader(p => lgb.GetValueOrDefault(p), p => sgb.GetValueOrDefault(p));
        var res = reader.ReadZone("bg/x/");
        // depths 1..8 are expanded (MaxSharedGroupDepth = 8)
        Assert.Equal(LayoutReader.MaxSharedGroupDepth, res.Collisions.Count);
    }

    [Fact]
    public void ShallowSharedGroups_AreFullyExpanded_IncludingRepeatedReferences()
    {
        var lgb = new Dictionary<string, LayerCommon.Layer[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["bg/x/level/bg.lgb"] = new[] { LayoutFixtures.Layer(LayoutFixtures.Shared(1, "bg/x/a.sgb"), LayoutFixtures.Shared(2, "bg/x/a.sgb")) },
        };
        var sgb = new Dictionary<string, LayerGroup[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["bg/x/a.sgb"] = new[] { LayoutFixtures.Group(LayoutFixtures.Layer(LayoutFixtures.Collision(10, "bg/x/a.pcb"), LayoutFixtures.Shared(11, "bg/x/b.sgb"))) },
            ["bg/x/b.sgb"] = new[] { LayoutFixtures.Group(LayoutFixtures.Layer(LayoutFixtures.Collision(20, "bg/x/b.pcb"), LayoutFixtures.Collision(21, "bg/x/c.pcb"))) },
        };
        var reader = new LayoutReader(p => lgb.GetValueOrDefault(p), p => sgb.GetValueOrDefault(p));
        var res = reader.ReadZone("bg/x/");
        Assert.Equal(6, res.Collisions.Count);
    }

    [Fact]
    public void SharedGroupCycles_Terminate()
    {
        var lgb = new Dictionary<string, LayerCommon.Layer[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["bg/x/level/bg.lgb"] = new[] { LayoutFixtures.Layer(LayoutFixtures.Shared(1, "bg/x/a.sgb")) },
        };
        var sgb = new Dictionary<string, LayerGroup[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["bg/x/a.sgb"] = new[] { LayoutFixtures.Group(LayoutFixtures.Layer(LayoutFixtures.Collision(10, "bg/x/a.pcb"), LayoutFixtures.Shared(11, "bg/x/b.sgb"))) },
            ["bg/x/b.sgb"] = new[] { LayoutFixtures.Group(LayoutFixtures.Layer(LayoutFixtures.Collision(20, "bg/x/b.pcb"), LayoutFixtures.Shared(21, "bg/x/a.sgb"))) },
        };
        var reader = new LayoutReader(p => lgb.GetValueOrDefault(p), p => sgb.GetValueOrDefault(p));
        var res = reader.ReadZone("bg/x/");
        Assert.InRange(res.Collisions.Count, 2, LayoutReader.MaxSharedGroupDepth + 1);
    }
}

internal sealed class FakeLayouts : ILayoutSource
{
    public Dictionary<string, LayoutContents> Zones { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<LayoutContents> Handed { get; } = new();
    public int Clears { get; private set; }
    public LayoutContents ReadZone(string basePath)
    {
        var l = Zones.GetValueOrDefault(basePath) ?? new LayoutContents();
        Handed.Add(l);
        return l;
    }
    public void ClearCaches() => Clears++;
}

public class LayoutCacheTests
{
    [Fact]
    public void CrossZoneLayoutCache_DoesNotRetainCollisionPlacements()
    {
        var src = new FakeSource();
        const string a = "bg/ffxiv/test/twn/ca/";
        const string b = "bg/ffxiv/test/twn/cb/";
        foreach (var bp in new[] { a, b })
        {
            src.Files[bp + "collision/list.pcb"] = Synthetic.PcbList((1, new Vector3(-16, 0, -16), new Vector3(16, 50, 16)));
            src.Files[bp + "collision/tr0001.pcb"] = Fixtures.PcbOf(Synthetic.Quad(-16, -16, 16, 16, 5, 5, 5, 5, SurfaceKind.TerrainCollision));
        }
        var layouts = new FakeLayouts();
        var la = new LayoutContents();
        for (var i = 0; i < 500; i++) la.Collisions.Add(new CollisionPlacement("bg/ffxiv/test/none.pcb", Matrix4x4.Identity, "bg.lgb", (uint)i));
        la.InstancePositions[42] = new Vector3(1, 2, 3);
        layouts.Zones[a] = la;
        var lb = new LayoutContents();
        for (var i = 0; i < 500; i++) lb.Collisions.Add(new CollisionPlacement("bg/ffxiv/test/none.pcb", Matrix4x4.Identity, "bg.lgb", (uint)i));
        layouts.Zones[b] = lb;

        var ta = Fixtures.T(300, "ca", "ffxiv/test/twn/ca/level/ca");
        var tb = Fixtures.T(301, "cb", "ffxiv/test/twn/cb/level/cb");
        var all = new Dictionary<uint, TerritoryInfo> { [300] = ta, [301] = tb };
        var outRoot = Fixtures.TempDir();
        try
        {
            var ex = new ZoneExporter(src, layouts, new Options());
            // simulate --skip-existing on zone A: only its index is needed
            Directory.CreateDirectory(Path.Combine(outRoot, "zones", ta.Folder));
            File.WriteAllText(Path.Combine(outRoot, "zones", ta.Folder, "meta.json"), "{}");
            ex.LoadExisting(ta, outRoot, all);
            Assert.Empty(la.Collisions);

            ex.Export(tb, outRoot, all);
            ex.ReleaseZoneResources();
            Assert.Equal(0, ex.RetainedCollisionPlacements);
            Assert.True(ex.CachedLayoutIndexes >= 1);
            Assert.True(layouts.Clears >= 1);
        }
        finally { if (Directory.Exists(outRoot)) Directory.Delete(outRoot, true); }
    }

    [Fact]
    public void ZoneLineDestinations_AreResolvedFromInstancePositions()
    {
        var src = new FakeSource();
        var layouts = new FakeLayouts();
        var ta = Fixtures.T(310, "da", "ffxiv/test/twn/da/level/da");
        var tb = Fixtures.T(311, "db", "ffxiv/test/twn/db/level/db");
        var la = new LayoutContents();
        la.Exits.Add(new ExitInfo(1, new Vector3(5, 6, 7), Vector3.One, 0, 311, 0, 77, 0, 0, "l"));
        layouts.Zones[ta.BasePath] = la;
        var lb = new LayoutContents();
        lb.InstancePositions[77] = new Vector3(10, 20, 30);
        layouts.Zones[tb.BasePath] = lb;
        var outRoot = Fixtures.TempDir();
        try
        {
            var ex = new ZoneExporter(src, layouts, new Options());
            ex.Export(ta, outRoot, new Dictionary<uint, TerritoryInfo> { [310] = ta, [311] = tb });
            var line = Assert.Single(ex.ZoneLines);
            Assert.Equal(10, line.DestX);
            Assert.Equal(20, line.DestY);
            Assert.Equal(30, line.DestZ);
            Assert.Empty(lb.Collisions);
        }
        finally { if (Directory.Exists(outRoot)) Directory.Delete(outRoot, true); }
    }
}
