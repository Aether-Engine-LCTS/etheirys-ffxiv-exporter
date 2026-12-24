using System.Numerics;
using System.Text.Json.Nodes;
using EtheirysExporter;

namespace EtheirysExporter.Tests;

public class ZoneExportTests
{
    private static TerritoryInfo T(uint id, string name, string bg) =>
        new(id, name, bg, Catalog.BasePathFromBg(bg), 1, 0, name, 0, "", 0, "", 0, "", 100, 0, 0, 0);

    [Fact]
    public void CityLikeZone_WithoutTerrain_ExportsFromCollision()
    {
        // A "city": no terrain.tera, only a placed-collision style tr chunk plus list.pcb.
        var src = new FakeSource();
        var floor = Synthetic.Quad(-8, -8, 8, 8, 4, 4, 4, 4, SurfaceKind.TerrainCollision);
        var verts = floor.SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
        src.Files["bg/ffxiv/test/twn/c1/collision/list.pcb"] = Synthetic.PcbList((11, new Vector3(-8, 0, -8), new Vector3(8, 10, 8)));
        src.Files["bg/ffxiv/test/twn/c1/collision/tr11.pcb"] = Synthetic.Pcb(new Synthetic.Node(verts, new(), new() { (0, 1, 2), (3, 4, 5) }));

        var outRoot = Path.Combine(Path.GetTempPath(), "etheirys-zone-" + Guid.NewGuid().ToString("N"));
        try
        {
            var t = T(130, "c1", "ffxiv/test/twn/c1/level/c1");
            var ex = new ZoneExporter(src, null, new Options());
            var s = ex.Export(t, outRoot, new Dictionary<uint, TerritoryInfo> { [130] = t });
            Assert.Equal("ok", s.Status);
            Assert.False(s.HasTerrain);
            Assert.True(s.HasCollision);
            var dir = Path.Combine(outRoot, "zones", "130_c1");
            foreach (var f in new[] { "meta.json", "heightmap.json", "heightmap.f32.gz", "surface.u8.gz", "structures.json" })
                Assert.True(File.Exists(Path.Combine(dir, f)), f);
            var hdr = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "heightmap.json")))!;
            int w = (int)hdr["width"]!, d = (int)hdr["depth"]!;
            Assert.Equal(16, w);
            var heights = HeightmapCodec.ReadFloat32Gz(Path.Combine(dir, "heightmap.f32.gz"));
            Assert.Equal(w * d, heights.Length);
            Assert.All(heights, h => Assert.Equal(4f, h, 3));
            var mask = HeightmapCodec.ReadGz(Path.Combine(dir, "surface.u8.gz"));
            Assert.All(mask, m => Assert.Equal((byte)SurfaceKind.Terrain, m)); // terrain collision relabelled as terrain
        }
        finally { if (Directory.Exists(outRoot)) Directory.Delete(outRoot, true); }
    }

    [Fact]
    public void ZoneWithoutAnyGeometry_IsSkippedGracefully()
    {
        var outRoot = Path.Combine(Path.GetTempPath(), "etheirys-zone-" + Guid.NewGuid().ToString("N"));
        try
        {
            var t = T(5, "none", "ffxiv/test/fld/none/level/none");
            var s = new ZoneExporter(new FakeSource(), null, new Options()).Export(t, outRoot, new Dictionary<uint, TerritoryInfo>());
            Assert.Equal("no-geometry", s.Status);
            Assert.NotEmpty(s.Warnings);
            Assert.True(File.Exists(Path.Combine(outRoot, "zones", "5_none", "meta.json")));
        }
        finally { if (Directory.Exists(outRoot)) Directory.Delete(outRoot, true); }
    }
}
