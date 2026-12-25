using System.Diagnostics;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using EtheirysExporter;
using Lumina.Data.Parsing.Layer;
using CommonVec3 = Lumina.Data.Parsing.Common.Vector3;
using CommonTransform = Lumina.Data.Parsing.Common.Transformation;

namespace EtheirysExporter.Tests;

public class MaterialClassifierTests
{
    [Theory]
    [InlineData("mt_s1t1_shp_hull_a.mtrl", "bg/ffxiv/sea_s1/twn/s1t1/bgparts/s1t1_a0_shp1.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.ShipHull)]
    [InlineData("mt_sail_cloth_a.mtrl", "bg/ffxiv/sea_s1/twn/s1t1/bgparts/s1t1_a0_shp1.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.SailCloth)]
    [InlineData("mt_limestone_whitewash.mtrl", "bg/ffxiv/sea_s1/twn/s1t1/bgparts/s1t1_a0_wall.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.MarbleQuartz)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/s1t1/bgparts/s1t1_a0_arch01.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.MarbleQuartz)]
    [InlineData("mt_dock_plank_a.mtrl", "bg/ffxiv/sea_s1/twn/s1t1/bgparts/s1t1_dock.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.WoodTimber)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/s1t1/bgparts/chum_bucket_01.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.WoodTimber)]
    [InlineData("mt_slate_roof_a.mtrl", "bg/ffxiv/sea_s1/twn/s1t1/bgparts/house_01.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.RoofTile)]
    [InlineData("mt_stained_glass_win.mtrl", "bg/ffxiv/fst_f1/twn/f1t1/bgparts/chapel.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.GlassWindow)]
    [InlineData("mt_tree_leaf_a.mtrl", "bgcommon/nature/tree/tr_01.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.Foliage)]
    [InlineData("mt_aetheryte_crystal.mtrl", "bgcommon/world/common/aetheryte.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.CrystalAether)]
    [InlineData("mt_streetlamp_brass.mtrl", "bg/ffxiv/sea_s1/twn/s1t1/bgparts/lamp_01.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.LightFixture)]
    [InlineData("mt_allag_metal_plate.mtrl", "bg/ffxiv/wil_w1/fld/w1f1/bgparts/tower.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.MetalIron)]
    [InlineData("mt_cobble_road_a.mtrl", "bg/ffxiv/sea_s1/twn/s1t1/bgparts/plaza.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.RoadCobble)]
    [InlineData("mt_carpet_red.mtrl", "bg/ffxiv/wil_w1/twn/w1t1/bgparts/inn.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.InteriorFloor)]
    [InlineData("mt_sand_beach.mtrl", "bg/ffxiv/sea_s1/fld/s1f1/bgplate/0000.mdl", (byte)SurfaceKind.Terrain, (byte)MaterialClass.Sand)]
    [InlineData("mt_snow_drift.mtrl", "bg/ffxiv/roc_r1/fld/r1f1/bgplate/0000.mdl", (byte)SurfaceKind.Terrain, (byte)MaterialClass.Snow)]
    [InlineData("mt_cliff_rock.mtrl", "bgcommon/nature/rock/rk_01.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.CliffRock)]
    [InlineData(null, null, (byte)SurfaceKind.Water, (byte)MaterialClass.Water)]
    [InlineData(null, null, (byte)SurfaceKind.Terrain, (byte)MaterialClass.TerrainDefault)]
    [InlineData(null, null, (byte)SurfaceKind.Structure, (byte)MaterialClass.StoneWall)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/common/bgparts/s1t0_p0_tre3.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.Foliage)]
    [InlineData(null, "bg/ffxiv/sea_s1/fld/s1f1/bgparts/s1f1_p1_bki02.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.Foliage)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/common/bgparts/s1t0_p0_flw4.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.Foliage)]
    [InlineData(null, "bg/ffxiv/sea_s1/fld/s1f2/bgparts/s1f2_p1_plan8.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.Foliage)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/common/bgparts/s1t0_a0_lmp2.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.LightFixture)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/common/bgparts/s1t0_a0_lit3.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.LightFixture)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/common/bgparts/s1t0_a0_lip1.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.LightFixture)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/common/bgparts/s1t0_a0_lmpa.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.LightFixture)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/common/bgparts/s1t0_a0_win1.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.GlassWindow)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/common/bgparts/s1t0_i00_gls2.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.GlassWindow)]
    [InlineData(null, "bg/ffxiv/sea_s1/fld/common/bgparts/s1f0_t0_rck01.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.CliffRock)]
    [InlineData(null, "bg/ffxiv/sea_s1/fld/common/bgparts/s1f0_t1_iwa01.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.CliffRock)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/common/bgparts/s1t0_a0_box1.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.WoodTimber)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/common/bgparts/s1t0_a0_tal1.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.WoodTimber)]
    [InlineData(null, "bg/ffxiv/sea_s1/fld/s1f1/bgparts/s1f1_a1_saku1.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.WoodTimber)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/common/bgparts/s1t0_b2_stp1.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.RoadCobble)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/common/bgparts/s1t0_z0_flg2.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.SailCloth)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/common/bgparts/s1t0_b0_sng4.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.MarbleQuartz)]
    [InlineData(null, "bg/ffxiv/sea_s1/twn/common/bgparts/s1t0_b0_snl2.mdl", (byte)SurfaceKind.Structure, (byte)MaterialClass.MarbleQuartz)]
    public void Classify_MapsMaterialsAndPathsAccurately(string? mtrl, string? asset, byte kind, byte expected)
    {
        Assert.Equal((MaterialClass)expected, MaterialClassifier.Classify(mtrl, asset, (SurfaceKind)kind));
    }

    [Theory]
    [InlineData("bgcommon/world/sky/sky_dome_01.mdl", true)]
    [InlineData("bg/ffxiv/sea_s1/twn/s1t1/bgparts/s1t1_bg_sky_01.mdl", true)]
    [InlineData("bg/ffxiv/sea_s1/fld/s1f1/bgparts/s1f1_cld_ring.mdl", true)]
    [InlineData("bg/ffxiv/sea_s1/fld/s1f1/bgparts/far_bg_horizon.mdl", true)]
    [InlineData("bg/ffxiv/sea_s1/twn/s1t1/bgparts/s1t1_a0_shp1.mdl", false)]
    [InlineData("bg/ffxiv/sea_s1/twn/s1t1/bgparts/s1t1_a0_pier.mdl", false)]
    public void IsSkyboxAsset_DetectsSkyboxAndCloudPaths(string path, bool expected)
    {
        Assert.Equal(expected, MaterialClassifier.IsSkyboxAsset(path));
    }

    [Fact]
    public void IsSkyboxAsset_DetectsHugeOrHighFloatingDomesByBounds()
    {
        var hugeDome = new Bounds3(new Vector3(-700, 0, -700), new Vector3(700, 200, 700));
        Assert.True(MaterialClassifier.IsSkyboxAsset("bg/x/prop.mdl", hugeDome));

        var highPlate = new Bounds3(new Vector3(-300, 120, -300), new Vector3(300, 125, 300));
        Assert.True(MaterialClassifier.IsSkyboxAsset("bg/x/prop.mdl", highPlate, coreMaxY: 60f));
        Assert.False(MaterialClassifier.IsSkyboxAsset("bg/x/prop.mdl", highPlate, coreMaxY: 110f));

        var normalBuilding = new Bounds3(new Vector3(0, 0, 0), new Vector3(40, 30, 40));
        Assert.False(MaterialClassifier.IsSkyboxAsset("bg/x/house.mdl", normalBuilding, coreMaxY: 60f));
    }
}

public class MdlReaderAndCacheTests
{
    /// <summary>
    /// Builds a synthetic .mdl with material string table and optional LOD1 mesh for testing
    /// material extraction and light-LOD selection.
    /// </summary>
    private static byte[] BuildMultiLodMdl(
        string[] materials,
        (List<Vector3> Pos, List<ushort> Idx, ushort MatIndex)[] lod0Meshes,
        (List<Vector3> Pos, List<ushort> Idx, ushort MatIndex)[]? lod1Meshes = null)
    {
        const int declSize = 17 * 8;
        const int modelHeader = 0x38;
        const int lodSize = 0x3C;
        const int meshSize = 0x24;

        // Build null-terminated string table for materials
        var strStream = new MemoryStream();
        var matOffsets = new uint[materials.Length];
        for (var i = 0; i < materials.Length; i++)
        {
            matOffsets[i] = (uint)strStream.Position;
            var b = Encoding.UTF8.GetBytes(materials[i]);
            strStream.Write(b);
            strStream.WriteByte(0);
        }
        while (strStream.Length % 4 != 0) strStream.WriteByte(0);
        var strBytes = strStream.ToArray();

        var totalMeshes = lod0Meshes.Length + (lod1Meshes?.Length ?? 0);
        var lodCount = lod1Meshes != null ? 2 : 1;

        var runtimeStart = 0x44 + totalMeshes * declSize + 8 + strBytes.Length;
        var headersEnd = runtimeStart + modelHeader + 3 * lodSize + totalMeshes * meshSize + materials.Length * 4;
        var dataStart = (headersEnd + 15) / 16 * 16;

        // Pack LOD0 and LOD1 vertex/index buffers
        var lod0Verts = new MemoryStream();
        var lod0Idxs = new MemoryStream();
        var lod0VertOffs = new uint[lod0Meshes.Length];
        var lod0IdxStarts = new uint[lod0Meshes.Length];
        for (var i = 0; i < lod0Meshes.Length; i++)
        {
            lod0VertOffs[i] = (uint)lod0Verts.Position;
            lod0IdxStarts[i] = (uint)(lod0Idxs.Position / 2);
            foreach (var p in lod0Meshes[i].Pos)
            {
                lod0Verts.Write(BitConverter.GetBytes(p.X));
                lod0Verts.Write(BitConverter.GetBytes(p.Y));
                lod0Verts.Write(BitConverter.GetBytes(p.Z));
            }
            foreach (var idx in lod0Meshes[i].Idx)
                lod0Idxs.Write(BitConverter.GetBytes(idx));
        }

        var lod1Verts = new MemoryStream();
        var lod1Idxs = new MemoryStream();
        var lod1VertOffs = new uint[lod1Meshes?.Length ?? 0];
        var lod1IdxStarts = new uint[lod1Meshes?.Length ?? 0];
        if (lod1Meshes != null)
        {
            for (var i = 0; i < lod1Meshes.Length; i++)
            {
                lod1VertOffs[i] = (uint)lod1Verts.Position;
                lod1IdxStarts[i] = (uint)(lod1Idxs.Position / 2);
                foreach (var p in lod1Meshes[i].Pos)
                {
                    lod1Verts.Write(BitConverter.GetBytes(p.X));
                    lod1Verts.Write(BitConverter.GetBytes(p.Y));
                    lod1Verts.Write(BitConverter.GetBytes(p.Z));
                }
                foreach (var idx in lod1Meshes[i].Idx)
                    lod1Idxs.Write(BitConverter.GetBytes(idx));
            }
        }

        var v0Off = (uint)dataStart;
        var i0Off = v0Off + (uint)lod0Verts.Length;
        var v1Off = lod1Meshes != null ? i0Off + (uint)lod0Idxs.Length : 0u;
        var i1Off = lod1Meshes != null ? v1Off + (uint)lod1Verts.Length : 0u;

        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        // 0x44 file header
        w.Write(0x01000006u);
        w.Write(0u);
        w.Write((uint)(dataStart - 0x44));
        w.Write((ushort)totalMeshes);
        w.Write((ushort)materials.Length);
        w.Write(v0Off); w.Write(v1Off); w.Write(0u);
        w.Write(i0Off); w.Write(i1Off); w.Write(0u);
        w.Write((uint)lod0Verts.Length); w.Write((uint)lod1Verts.Length); w.Write(0u);
        w.Write((uint)lod0Idxs.Length); w.Write((uint)lod1Idxs.Length); w.Write(0u);
        w.Write((byte)lodCount); w.Write((byte)0); w.Write((byte)0); w.Write((byte)0);

        // Vertex declarations (one per mesh)
        for (var m = 0; m < totalMeshes; m++)
        {
            w.Write((byte)0); w.Write((byte)0); w.Write((byte)2); w.Write((byte)0); w.Write((byte)0); w.Write(new byte[3]);
            w.Write((byte)255); w.Write(new byte[7]);
            for (var i = 2; i < 17; i++) w.Write(new byte[8]);
        }

        // Strings
        w.Write((ushort)materials.Length); w.Write((ushort)0); w.Write((uint)strBytes.Length);
        w.Write(strBytes);

        // Model header
        var mh = new byte[modelHeader];
        BitConverter.GetBytes((ushort)totalMeshes).CopyTo(mh, 4); // MeshCount
        BitConverter.GetBytes((ushort)materials.Length).CopyTo(mh, 10); // MaterialCount
        mh[22] = (byte)lodCount; // LodCount
        ms.Write(mh);

        // 3 LOD structs
        for (var l = 0; l < 3; l++)
        {
            var lod = new byte[lodSize];
            if (l == 0)
            {
                BitConverter.GetBytes((ushort)0).CopyTo(lod, 0);
                BitConverter.GetBytes((ushort)lod0Meshes.Length).CopyTo(lod, 2);
            }
            else if (l == 1 && lod1Meshes != null)
            {
                BitConverter.GetBytes((ushort)lod0Meshes.Length).CopyTo(lod, 0);
                BitConverter.GetBytes((ushort)lod1Meshes.Length).CopyTo(lod, 2);
            }
            ms.Write(lod);
        }

        // Mesh structs
        void WriteMeshStruct(int vCount, int iCount, ushort matIdx, uint startIdx, uint vBufOff)
        {
            w.Write((ushort)vCount);
            w.Write((ushort)0);
            w.Write((uint)iCount);
            w.Write(matIdx);
            w.Write((ushort)0);
            w.Write((ushort)0);
            w.Write((ushort)0);
            w.Write(startIdx);
            w.Write(vBufOff); w.Write(0u); w.Write(0u);
            w.Write((byte)12); w.Write((byte)0); w.Write((byte)0);
            w.Write((byte)1);
        }

        for (var i = 0; i < lod0Meshes.Length; i++)
            WriteMeshStruct(lod0Meshes[i].Pos.Count, lod0Meshes[i].Idx.Count, lod0Meshes[i].MatIndex, lod0IdxStarts[i], lod0VertOffs[i]);
        if (lod1Meshes != null)
            for (var i = 0; i < lod1Meshes.Length; i++)
                WriteMeshStruct(lod1Meshes[i].Pos.Count, lod1Meshes[i].Idx.Count, lod1Meshes[i].MatIndex, lod1IdxStarts[i], lod1VertOffs[i]);

        // MaterialNameOffsets (after meshes, submeshes=0, terrainShadow=0)
        foreach (var off in matOffsets) w.Write(off);

        while (ms.Position < dataStart) w.Write((byte)0);
        ms.Write(lod0Verts.ToArray());
        ms.Write(lod0Idxs.ToArray());
        if (lod1Meshes != null)
        {
            ms.Write(lod1Verts.ToArray());
            ms.Write(lod1Idxs.ToArray());
        }
        return ms.ToArray();
    }

    private static (List<Vector3> Pos, List<ushort> Idx) MakeGridTris(int n)
    {
        var pos = new List<Vector3>();
        var idx = new List<ushort>();
        for (var i = 0; i < n; i++)
        {
            var b = (ushort)pos.Count;
            pos.Add(new Vector3(i * 0.1f, 5f, 0f));
            pos.Add(new Vector3(i * 0.1f + 0.1f, 5f, 0f));
            pos.Add(new Vector3(i * 0.1f, 5f, 1f));
            idx.Add(b); idx.Add((ushort)(b + 1)); idx.Add((ushort)(b + 2));
        }
        return (pos, idx);
    }

    [Fact]
    public void MdlReader_ExtractsPerMeshMaterials_AndPrimaryMaterial()
    {
        var hull = MakeGridTris(6);
        var sail = MakeGridTris(2);
        var bytes = BuildMultiLodMdl(
            new[] { "mt_ship_hull_a.mtrl", "mt_sail_cloth_a.mtrl" },
            new[] { (hull.Pos, hull.Idx, (ushort)0), (sail.Pos, sail.Idx, (ushort)1) });

        var geo = MdlReader.ReadFromBytes(bytes, SurfaceKind.Structure, "bg/x/s1t1_shp.mdl", preferLightLod: false);
        Assert.Empty(geo.Warnings);
        Assert.Equal(8, geo.Triangles.Count);
        Assert.Equal(6, geo.Triangles.Count(t => t.Material == MaterialClass.ShipHull));
        Assert.Equal(2, geo.Triangles.Count(t => t.Material == MaterialClass.SailCloth));
        Assert.Equal(MaterialClass.ShipHull, geo.PrimaryMaterial);
        Assert.NotNull(geo.LocalBounds);
    }

    [Fact]
    public void MdlReader_PreferLightLod_SelectsLod1ForHeavyModels()
    {
        var heavy = MakeGridTris(2500);
        var light = MakeGridTris(40);
        var bytes = BuildMultiLodMdl(
            new[] { "mt_roof_slate.mtrl" },
            new[] { (heavy.Pos, heavy.Idx, (ushort)0) },
            new[] { (light.Pos, light.Idx, (ushort)0) });

        var geo0 = MdlReader.ReadFromBytes(bytes, SurfaceKind.Structure, "bg/x/roof.mdl", preferLightLod: false);
        Assert.Equal(0, geo0.SelectedLod);
        Assert.Equal(2500, geo0.Triangles.Count);

        var geo1 = MdlReader.ReadFromBytes(bytes, SurfaceKind.Structure, "bg/x/roof.mdl", preferLightLod: true);
        Assert.Equal(1, geo1.SelectedLod);
        Assert.Equal(40, geo1.Triangles.Count);
        Assert.All(geo1.Triangles, t => Assert.Equal(MaterialClass.RoofTile, t.Material));
    }

    [Fact]
    public void MdlReader_MalformedBuffers_ReturnWarningsWithoutThrowing()
    {
        var empty = MdlReader.ReadFromBytes(Array.Empty<byte>(), SurfaceKind.Structure);
        Assert.Empty(empty.Triangles);
        Assert.NotEmpty(empty.Warnings);

        var garbage = new byte[256];
        new Random(42).NextBytes(garbage);
        var bad = MdlReader.ReadFromBytes(garbage, SurfaceKind.Structure);
        Assert.Empty(bad.Triangles);
        Assert.NotEmpty(bad.Warnings);
    }

    [Fact]
    public void MdlCache_EnforcesEntryAndTriangleLruCaps()
    {
        static MdlGeometry MakeGeo(int tris)
        {
            var g = new MdlGeometry();
            for (var i = 0; i < tris; i++)
                g.Triangles.Add(new Tri(Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, SurfaceKind.Structure, MaterialClass.WoodTimber));
            return g;
        }

        // Entry cap + LRU recency
        var cache = new MdlCache(maxEntries: 2, maxTriangles: 1000);
        cache.Put("a.mdl", MakeGeo(10));
        cache.Put("b.mdl", MakeGeo(10));
        Assert.True(cache.TryGet("a.mdl", out _)); // refreshes "a.mdl"
        cache.Put("c.mdl", MakeGeo(10)); // should evict "b.mdl"
        Assert.Equal(2, cache.Count);
        Assert.True(cache.TryGet("a.mdl", out _));
        Assert.False(cache.TryGet("b.mdl", out _));
        Assert.True(cache.TryGet("c.mdl", out _));

        // Triangle cap
        var tcache = new MdlCache(maxEntries: 10, maxTriangles: 100);
        tcache.Put("m1.mdl", MakeGeo(60));
        tcache.Put("m2.mdl", MakeGeo(60)); // total 120 > 100 -> evicts m1
        Assert.Equal(1, tcache.Count);
        Assert.Equal(60, tcache.TotalTriangles);
        Assert.False(tcache.TryGet("m1.mdl", out _));
        Assert.True(tcache.TryGet("m2.mdl", out _));

        // Single oversized model not cached
        tcache.Put("huge.mdl", MakeGeo(150));
        Assert.False(tcache.TryGet("huge.mdl", out _));
    }
}

public class LightExtractionAndZoneVisualTests
{
    private static CommonTransform MakeTransform(Vector3 pos, Vector3? scale = null)
    {
        var s = scale ?? Vector3.One;
        return new CommonTransform
        {
            Translation = new CommonVec3 { X = pos.X, Y = pos.Y, Z = pos.Z },
            Rotation = new CommonVec3(),
            Scale = new CommonVec3 { X = s.X, Y = s.Y, Z = s.Z },
        };
    }

    private static LayerCommon.InstanceObject MakeLight(uint id, LightType type, Vector3 pos, byte r, byte g, byte b, float intensity, float rangeRate, float scale = 1f) => new()
    {
        AssetType = LayerEntryType.LayLight,
        InstanceId = id,
        Transform = MakeTransform(pos, new Vector3(scale, scale, scale)),
        Object = new LayerCommon.LightInstanceObject
        {
            LightType = type,
            Attenuation = 1.5f,
            RangeRate = rangeRate,
            DiffuseColorHDRI = new LayerCommon.ColorHDRI { Red = r, Green = g, Blue = b, Alpha = 255, Intensity = intensity },
        },
    };

    private static LayerCommon.InstanceObject MakeBg(uint id, string? modelPath, string? collisionPath, Vector3 pos) => new()
    {
        AssetType = LayerEntryType.BG,
        InstanceId = id,
        Transform = MakeTransform(pos),
        Object = new LayerCommon.BGInstanceObject
        {
            AssetPath = modelPath ?? "",
            CollisionAssetPath = collisionPath ?? "",
            CollisionType = string.IsNullOrEmpty(collisionPath) ? ModelCollisionType.None : ModelCollisionType.Box,
            IsVisible = 1,
        },
    };

    [Fact]
    public void LayoutReader_ExtractsLightsAndVisuals_IncludingNestedSgbTransforms()
    {
        var lgb = new Dictionary<string, LayerCommon.Layer[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["bg/z/level/bg.lgb"] = new[]
            {
                new LayerCommon.Layer
                {
                    Name = "main_lights",
                    InstanceObjects = new[]
                    {
                        MakeLight(100, LightType.Point, new Vector3(10, 5, 20), 255, 200, 120, 2.5f, 4.0f, scale: 3.0f),
                        MakeBg(101, "bg/z/ship_hull.mdl", "bg/z/ship_hull.pcb", new Vector3(4, 2, 4)),
                        new LayerCommon.InstanceObject
                        {
                            AssetType = LayerEntryType.SharedGroup,
                            InstanceId = 102,
                            Transform = MakeTransform(new Vector3(50, 10, 0), new Vector3(2, 2, 2)),
                            Object = new LayerCommon.SharedGroupInstanceObject { AssetPath = "bg/z/lantern.sgb" },
                        },
                    },
                },
            },
        };
        var sgb = new Dictionary<string, LayerGroup[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["bg/z/lantern.sgb"] = new[]
            {
                new LayerGroup
                {
                    Layers = new[]
                    {
                        new LayerCommon.Layer
                        {
                            Name = "sgb_light",
                            InstanceObjects = new[]
                            {
                                MakeLight(200, LightType.Spot, new Vector3(1, 2, 3), 100, 180, 255, 1.2f, 2.0f, scale: 2.5f),
                                MakeBg(201, "bg/z/lamp_post.mdl", null, new Vector3(0, 0, 0)),
                            },
                        },
                    },
                },
            },
        };

        var reader = new LayoutReader(p => lgb.GetValueOrDefault(p), p => sgb.GetValueOrDefault(p));
        var contents = reader.ReadZone("bg/z/");

        Assert.Equal(2, contents.Lights.Count);
        var l0 = contents.Lights[0];
        Assert.Equal(100u, l0.InstanceId);
        Assert.Equal("point", l0.Type);
        Assert.Equal(new Vector3(10, 5, 20), l0.Position);
        Assert.Equal((byte)255, l0.R);
        Assert.Equal((byte)200, l0.G);
        Assert.Equal((byte)120, l0.B);
        Assert.Equal(2.5f, l0.Intensity, 3);
        Assert.Equal(12.0f, l0.Range, 3); // scale 3 * rangeRate 4

        var l1 = contents.Lights[1];
        Assert.Equal("spot", l1.Type);
        // local (1,2,3) * scale 2 + (50,10,0) = (52, 14, 6)
        Assert.Equal(new Vector3(52, 14, 6), l1.Position);
        Assert.Equal(10.0f, l1.Range, 3); // (2.5 * 2.0) * parentScale 2
        Assert.Equal("bg/z/lantern.sgb", l1.SourceAsset);

        Assert.Equal(2, contents.Visuals.Count);
        Assert.Contains(contents.Visuals, v => v.ModelPath == "bg/z/ship_hull.mdl" && v.CollisionPath == "bg/z/ship_hull.pcb");
        Assert.Contains(contents.Visuals, v => v.ModelPath == "bg/z/lamp_post.mdl" && v.CollisionPath is null);
    }

    [Fact]
    public void ZoneExporter_WritesMaterialsLightsAndVisuals_AndSupportsCollisionOnly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "etheirys-vis-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var src = new FakeSource();
            // Ground terrain plate (16x16 at y=0)
            src.Files["bg/z/bgplate/terrain.tera"] = Synthetic.Tera(16, (0, 0));
            var platePos = new List<Vector3> { new(-8, 0, -8), new(8, 0, -8), new(-8, 0, 8), new(8, 0, 8) };
            var plateIdx = new List<ushort> { 0, 1, 2, 1, 3, 2 };
            src.Files["bg/z/bgplate/0000.mdl"] = Synthetic.Mdl(platePos, plateIdx);

            // Visual-only ship deck .mdl at y=6 covering x=[2..6], z=[2..6]
            var shipPos = new List<Vector3> { new(2, 6, 2), new(6, 6, 2), new(2, 6, 6), new(6, 6, 6) };
            src.Files["bg/z/s1t1_ship_hull.mdl"] = Synthetic.Mdl(shipPos, plateIdx);

            // Skybox .mdl that must be skipped!
            var skyPos = new List<Vector3> { new(0, 90, 0), new(16, 90, 0), new(0, 90, 16), new(16, 90, 16) };
            src.Files["bgcommon/world/sky/sky_dome.mdl"] = Synthetic.Mdl(skyPos, plateIdx);

            var layout = new LayoutContents();
            layout.Visuals.Add(new VisualPlacement("bg/z/s1t1_ship_hull.mdl", null, Matrix4x4.Identity, "bg.lgb", 501));
            layout.Visuals.Add(new VisualPlacement("bgcommon/world/sky/sky_dome.mdl", null, Matrix4x4.Identity, "bg.lgb", 502));
            layout.Lights.Add(new LightInfo(601, "point", new Vector3(4, 8, 4), 255, 220, 140, 2.0f, 10.0f, 1.0f, "bg.lgb", "lights"));

            var fakeLayouts = new FakeLayouts();
            fakeLayouts.Zones["bg/z/"] = layout;

            var terr = new TerritoryInfo(128, "s1t1", "bg/z/level/z", "bg/z/", 0, 0, "Limsa", 0, "Limsa", 0, "La Noscea", 0, "s1t1/00", 100, 0, 0, 0);
            var all = new Dictionary<uint, TerritoryInfo> { [128] = terr };

            var exporter = new ZoneExporter(src, fakeLayouts, new Options { Out = dir, Layers = 8, IncludeVisuals = true });
            var summary = exporter.Export(terr, dir, all);

            Assert.Equal("ok", summary.Status);
            Assert.Equal(1, summary.LightCount);
            Assert.Equal(1, summary.VisualMeshCount);

            var zdir = Path.Combine(dir, "zones", terr.Folder);
            Assert.True(File.Exists(Path.Combine(zdir, "material.u8.gz")));
            Assert.True(File.Exists(Path.Combine(zdir, "layers-material.u8.gz")));
            Assert.True(File.Exists(Path.Combine(zdir, "lights.json")));

            // Verify ship deck is at y=6 with ShipHull material, and skybox at y=90 was NOT rasterized!
            var heights = HeightmapCodec.ReadFloat32Gz(Path.Combine(zdir, "heightmap.f32.gz"));
            var mats = HeightmapCodec.ReadGz(Path.Combine(zdir, "material.u8.gz"));
            var idx = 3 * summary.Width + 3; // cell (3,3) center (3.5, 3.5)
            Assert.Equal(6f, heights[idx], 2);
            Assert.Equal((byte)MaterialClass.ShipHull, mats[idx]);

            // Verify lights.json content
            var lightsJson = JsonNode.Parse(File.ReadAllText(Path.Combine(zdir, "lights.json")))!;
            Assert.Equal(1, (int)lightsJson["count"]!);
            Assert.Equal("point", (string)lightsJson["lights"]![0]!["type"]!);
            Assert.Equal(255, (int)lightsJson["lights"]![0]!["color"]![0]!);

            // Verify structures.json has modelPath & materialClass
            var structsJson = JsonNode.Parse(File.ReadAllText(Path.Combine(zdir, "structures.json")))!;
            Assert.Equal("bg/z/s1t1_ship_hull.mdl", (string)structsJson["structures"]![0]!["modelPath"]!);
            Assert.Equal("shipHull", (string)structsJson["structures"]![0]!["materialClass"]!);

            // Verify --collision-only skips visual .mdl
            var dir2 = dir + "_coll";
            var exp2 = new ZoneExporter(src, fakeLayouts, new Options { Out = dir2, Layers = 8, IncludeVisuals = false });
            var sum2 = exp2.Export(terr, dir2, all);
            Assert.Equal(0, sum2.VisualMeshCount);
            var h2 = HeightmapCodec.ReadFloat32Gz(Path.Combine(dir2, "zones", terr.Folder, "heightmap.f32.gz"));
            Assert.Equal(0f, h2[3 * sum2.Width + 3], 2);
            Directory.Delete(dir2, true);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}

public class MultiLayerInteriorAndStressTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _out;
    public MultiLayerInteriorAndStressTests(Xunit.Abstractions.ITestOutputHelper output) => _out = output;
    [Fact]
    public void HeightGrid_EightLayers_PreservesSixStoryInteriorAndMaterials_DropsCeilings()
    {
        var g = new HeightGrid(0, 0, 16, 16, layers: 8);
        var ground = Synthetic.Quad(0, 0, 16, 16, 0, 0, 0, 0, SurfaceKind.Terrain);
        var (pos, neg) = HeightGrid.WindingTally(ground);
        g.UpSign = pos > neg ? 1 : -1;

        g.Rasterize(ground, Matrix4x4.Identity, SurfaceKind.Terrain, MaterialClass.TerrainDefault);

        // 6 interior floors (y=4,8,12,16,20,24) + downward ceilings 0.5 yalms below each + roof at y=28
        MaterialClass[] floorMats =
        {
            MaterialClass.MarbleQuartz,
            MaterialClass.InteriorFloor,
            MaterialClass.WoodTimber,
            MaterialClass.InteriorFloor,
            MaterialClass.WoodTimber,
            MaterialClass.InteriorFloor,
        };
        for (var f = 0; f < 6; f++)
        {
            var y = (f + 1) * 4f;
            var floor = Synthetic.Quad(2, 2, 10, 10, y, y, y, y, SurfaceKind.Structure);
            var ceiling = Synthetic.Quad(2, 2, 10, 10, y - 0.5f, y - 0.5f, y - 0.5f, y - 0.5f, SurfaceKind.Structure, flip: true);
            g.Rasterize(floor, Matrix4x4.Identity, SurfaceKind.Structure, floorMats[f]);
            g.Rasterize(ceiling, Matrix4x4.Identity, SurfaceKind.Structure, MaterialClass.StoneWall);
        }
        var roof = Synthetic.Quad(2, 2, 10, 10, 28, 28, 28, 28, SurfaceKind.Structure);
        // Also add a generic collision copy at roof height: RoofTile must win over StoneWall!
        g.Rasterize(roof, Matrix4x4.Identity, SurfaceKind.Structure, MaterialClass.StoneWall);
        g.Rasterize(roof, Matrix4x4.Identity, SurfaceKind.Structure, MaterialClass.RoofTile);

        g.Resolve();

        Assert.Equal(8, g.LayerCounts[5 * 16 + 5]); // roof + 6 floors + ground = 8 layers
        Assert.Equal(28f, g.GetHeight(5, 5, 0), 2);
        Assert.Equal(MaterialClass.RoofTile, g.GetMaterial(5, 5, 0));
        for (var f = 0; f < 6; f++)
        {
            var layer = 6 - f; // layer 1 = y=24 (f=5), ..., layer 6 = y=4 (f=0)
            Assert.Equal((f + 1) * 4f, g.GetHeight(5, 5, layer), 2);
            Assert.Equal(floorMats[f], g.GetMaterial(5, 5, layer));
        }
        Assert.Equal(0f, g.GetHeight(5, 5, 7), 2);
        Assert.Equal(MaterialClass.TerrainDefault, g.GetMaterial(5, 5, 7));
    }

    [Fact]
    public void DenseCityStressTest_2500x2500_EightLayers_StaysUnderMemoryBudget()
    {
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
        using var proc = Process.GetCurrentProcess();
        proc.Refresh();
        var startWsMb = proc.WorkingSet64 / (1024.0 * 1024.0);

        // 2500 x 2500 grid at Layers = 8 (6.25M cells)
        var grid = new HeightGrid(0, 0, 2500, 2500, layers: 8);
        var baseQuad = Synthetic.Quad(0, 0, 2500, 2500, 0, 0, 0, 0, SurfaceKind.Terrain);
        var (pos, neg) = HeightGrid.WindingTally(baseQuad);
        grid.UpSign = pos > neg ? 1 : -1;
        grid.Rasterize(baseQuad, Matrix4x4.Identity, SurfaceKind.Terrain, MaterialClass.TerrainDefault);

        // 400 dense 8-story city buildings (30x30 yalms each) with floors, ceilings, and overlapping collision copies
        for (var bx = 0; bx < 20; bx++)
        {
            for (var bz = 0; bz < 20; bz++)
            {
                var x0 = bx * 120f + 10f;
                var z0 = bz * 120f + 10f;
                for (var story = 1; story <= 7; story++)
                {
                    var y = story * 4f;
                    var q = Synthetic.Quad(x0, z0, x0 + 30f, z0 + 30f, y, y, y, y, SurfaceKind.Structure);
                    grid.Rasterize(q, Matrix4x4.Identity, SurfaceKind.Structure, story == 7 ? MaterialClass.RoofTile : MaterialClass.InteriorFloor);
                    // overlapping collision box at same Y
                    grid.Rasterize(q, Matrix4x4.Identity, SurfaceKind.Structure, MaterialClass.StoneWall);
                }
            }
        }

        proc.Refresh();
        var peakBeforeResolveMb = proc.WorkingSet64 / (1024.0 * 1024.0);
        var pooledBeforeResolve = grid.PooledHits;
        grid.Resolve();
        proc.Refresh();
        var afterResolveMb = proc.WorkingSet64 / (1024.0 * 1024.0);

        // Verify a building cell preserved all 8 layers
        Assert.Equal(8, grid.LayerCounts[15 * 2500 + 15]);
        Assert.Equal(28f, grid.GetHeight(15, 15, 0), 2);
        Assert.Equal(MaterialClass.RoofTile, grid.GetMaterial(15, 15, 0));
        Assert.Equal(0f, grid.GetHeight(15, 15, 7), 2);

        // Peak working set delta must stay well under 1500 MB
        var peakMb = Math.Max(peakBeforeResolveMb, afterResolveMb);
        _out.WriteLine($"2500x2500x8 stress test RSS: start={startWsMb:0.0} MB, beforeResolve={peakBeforeResolveMb:0.0} MB, afterResolve={afterResolveMb:0.0} MB, peak={peakMb:0.0} MB, pooledHitsBeforeResolve={pooledBeforeResolve}");
        Assert.True(peakMb < 1500.0, $"Peak RSS {peakMb:0.0} MB exceeded 1500 MB budget (start={startWsMb:0.0} MB, beforeResolve={peakBeforeResolveMb:0.0} MB, afterResolve={afterResolveMb:0.0} MB)");
    }
}
