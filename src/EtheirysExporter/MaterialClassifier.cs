using System.Text.RegularExpressions;

namespace EtheirysExporter;

/// <summary>
/// Semantic material classification (u8, 0-31) derived from FFXIV .mtrl material names,
/// .mdl asset paths, and terrain/collision context. Used to paint Minecraft blocks accurately
/// (ships, sails, Limsa limestone/calcite, timber docks, roofs, glass, foliage, lamps, etc.).
/// </summary>
internal enum MaterialClass : byte
{
    Empty = 0,
    TerrainDefault = 1,
    CliffRock = 2,
    Sand = 3,
    Snow = 4,
    Water = 5,
    Lava = 6,
    StoneWall = 7,
    MarbleQuartz = 8,
    WoodTimber = 9,
    ShipHull = 10,
    SailCloth = 11,
    RoofTile = 12,
    MetalIron = 13,
    GlassWindow = 14,
    Foliage = 15,
    CrystalAether = 16,
    InteriorFloor = 17,
    RoadCobble = 18,
    LightFixture = 19,
}

internal static class MaterialClassifier
{
    /// <summary>Legend written into heightmap.json and manifest.json for downstream voxelizers.</summary>
    public static readonly IReadOnlyDictionary<string, int> Palette = new Dictionary<string, int>
    {
        ["empty"] = (int)MaterialClass.Empty,
        ["terrainDefault"] = (int)MaterialClass.TerrainDefault,
        ["cliffRock"] = (int)MaterialClass.CliffRock,
        ["sand"] = (int)MaterialClass.Sand,
        ["snow"] = (int)MaterialClass.Snow,
        ["water"] = (int)MaterialClass.Water,
        ["lava"] = (int)MaterialClass.Lava,
        ["stoneWall"] = (int)MaterialClass.StoneWall,
        ["marbleQuartz"] = (int)MaterialClass.MarbleQuartz,
        ["woodTimber"] = (int)MaterialClass.WoodTimber,
        ["shipHull"] = (int)MaterialClass.ShipHull,
        ["sailCloth"] = (int)MaterialClass.SailCloth,
        ["roofTile"] = (int)MaterialClass.RoofTile,
        ["metalIron"] = (int)MaterialClass.MetalIron,
        ["glassWindow"] = (int)MaterialClass.GlassWindow,
        ["foliage"] = (int)MaterialClass.Foliage,
        ["crystalAether"] = (int)MaterialClass.CrystalAether,
        ["interiorFloor"] = (int)MaterialClass.InteriorFloor,
        ["roadCobble"] = (int)MaterialClass.RoadCobble,
        ["lightFixture"] = (int)MaterialClass.LightFixture,
    };

    /// <summary>CamelCase name for JSON output (structures.json, etc.).</summary>
    public static string Name(MaterialClass mc) => mc switch
    {
        MaterialClass.Empty => "empty",
        MaterialClass.TerrainDefault => "terrainDefault",
        MaterialClass.CliffRock => "cliffRock",
        MaterialClass.Sand => "sand",
        MaterialClass.Snow => "snow",
        MaterialClass.Water => "water",
        MaterialClass.Lava => "lava",
        MaterialClass.StoneWall => "stoneWall",
        MaterialClass.MarbleQuartz => "marbleQuartz",
        MaterialClass.WoodTimber => "woodTimber",
        MaterialClass.ShipHull => "shipHull",
        MaterialClass.SailCloth => "sailCloth",
        MaterialClass.RoofTile => "roofTile",
        MaterialClass.MetalIron => "metalIron",
        MaterialClass.GlassWindow => "glassWindow",
        MaterialClass.Foliage => "foliage",
        MaterialClass.CrystalAether => "crystalAether",
        MaterialClass.InteriorFloor => "interiorFloor",
        MaterialClass.RoadCobble => "roadCobble",
        MaterialClass.LightFixture => "lightFixture",
        _ => "empty",
    };

    /// <summary>
    /// Merge priority when two hits land at the same (x, z, y). Specific visual materials
    /// from .mdl meshes take precedence over generic collision/terrain fallbacks.
    /// </summary>
    public static int MergePriority(byte mat) => (MaterialClass)mat switch
    {
        MaterialClass.Empty => 0,
        MaterialClass.TerrainDefault => 1,
        MaterialClass.StoneWall => 2,
        MaterialClass.CliffRock => 3,
        MaterialClass.Sand or MaterialClass.Snow or MaterialClass.Water or MaterialClass.Lava => 4,
        MaterialClass.RoadCobble or MaterialClass.InteriorFloor or MaterialClass.MarbleQuartz => 5,
        MaterialClass.WoodTimber or MaterialClass.MetalIron or MaterialClass.Foliage or MaterialClass.RoofTile => 6,
        MaterialClass.ShipHull or MaterialClass.SailCloth or MaterialClass.GlassWindow
            or MaterialClass.CrystalAether or MaterialClass.LightFixture => 7,
        _ => 1,
    };

    /// <summary>
    /// Classifies a triangle or asset into a <see cref="MaterialClass"/> using its .mtrl material name
    /// (highest specificity), its .mdl/.pcb asset path, and the fallback <see cref="SurfaceKind"/>.
    /// </summary>
    public static MaterialClass Classify(string? materialName, string? assetPath, SurfaceKind fallbackKind)
    {
        if (fallbackKind == SurfaceKind.Water) return MaterialClass.Water;

        var mat = Normalize(materialName);
        var path = Normalize(assetPath);

        // 1. Check .mtrl material name first (most specific per-submesh clue)
        if (mat.Length > 0)
        {
            var fromMat = ClassifyToken(mat, isMaterialName: true);
            if (fromMat != MaterialClass.Empty) return fromMat;
        }

        // 2. Check .mdl / .pcb asset path
        if (path.Length > 0)
        {
            var fromPath = ClassifyToken(path, isMaterialName: false);
            if (fromPath == MaterialClass.StoneWall && IsWhitewashedZoneAsset(path))
                return MaterialClass.MarbleQuartz;
            if (fromPath != MaterialClass.Empty) return fromPath;

            // Regional whitewashed-stone / marble zones (Limsa Lominsa s1t1/s1t2, Sharlayan e3t1, Amaurot n4f4)
            if (fallbackKind == SurfaceKind.Structure && IsWhitewashedZoneAsset(path))
                return MaterialClass.MarbleQuartz;
        }

        // 3. Fallback from SurfaceKind
        return DefaultForKind(fallbackKind);
    }

    public static MaterialClass DefaultForKind(SurfaceKind kind) => kind switch
    {
        SurfaceKind.Water => MaterialClass.Water,
        SurfaceKind.Terrain => MaterialClass.TerrainDefault,
        SurfaceKind.TerrainCollision => MaterialClass.TerrainDefault,
        SurfaceKind.Structure => MaterialClass.StoneWall,
        _ => MaterialClass.Empty,
    };

    /// <summary>
    /// Returns true if an asset path (or its placed world bounds) represents a skybox, cloud layer,
    /// or distant horizon dome that should be excluded from 1:1 terrain/architecture voxelization.
    /// </summary>
    public static bool IsSkyboxAsset(string? assetPath, Bounds3? worldBounds = null, float? coreMaxY = null)
    {
        var p = Normalize(assetPath);
        if (p.Length > 0)
        {
            if (ContainsAny(p,
                "skybox", "bg_sky", "/sky/", "_sky_", "_sky.", "en_sky", "sky_dome", "skydome",
                "/cloud", "_cloud", "cloud_", "/cld/", "_cld_", "_cld.",
                "horizon", "far_bg", "/far/", "_far_", "distant_", "starfield", "space_bg",
                "bgcommon/world/sky", "bgcommon/nature/sky"))
                return true;
        }

        if (worldBounds is { } b)
        {
            var spanX = b.Max.X - b.Min.X;
            var spanZ = b.Max.Z - b.Min.Z;
            var maxHoriz = MathF.Max(spanX, spanZ);
            // No single placed architectural prop is > 1000 yalms across; those are sky/horizon domes.
            if (maxHoriz > 1000f) return true;
            // Large (>500 yalm) prop floating well above the zone's walkable terrain ceiling.
            if (maxHoriz > 500f && coreMaxY.HasValue && b.Min.Y > coreMaxY.Value + 40f) return true;
        }

        return false;
    }

    private static MaterialClass ClassifyToken(string s, bool isMaterialName)
    {
        // Water & lava
        if (ContainsAny(s, "lava", "magma", "_lav_", "molten")) return MaterialClass.Lava;
        if (ContainsAny(s, "water", "_wtr_", "_wtr.", "ocean", "sea_surf", "pond", "river", "waterfall", "puddle"))
            return MaterialClass.Water;

        // Light fixtures (lamps, lanterns, sconces, braziers, chandeliers)
        if (ContainsAny(s, "lamp", "_lmp_", "_lmp.", "lantern", "sconce", "_snc_", "brazier", "_brz_",
            "chandelier", "torch", "candle", "streetlamp", "light_fix", "lighting_"))
            return MaterialClass.LightFixture;

        // Crystals & Aetherytes
        if (ContainsAny(s, "aetheryte", "aether_", "_aet_", "crystal", "_cry_", "_cry.", "crystarium_glow", "magitek_glow"))
            return MaterialClass.CrystalAether;

        // Sails, awnings, tents, banners, cloth, rugs
        if (ContainsAny(s, "sail", "_sai_", "_sai.", "awning", "_awn_", "banner", "_bnr_",
            "tent", "_tnt_", "cloth", "_clt_", "fabric", "curtain", "flag", "canopy", "tapestry", "tarpaulin"))
            return MaterialClass.SailCloth;

        // Ships, galleons, boats, nautical hulls
        if (ContainsAny(s, "ship", "_shp_", "_shp.", "galleon", "boat", "_bot_", "hull", "mast",
            "rigging", "vessel", "airship", "ferry", "skiff"))
            return MaterialClass.ShipHull;

        // Glass & windows
        if (ContainsAny(s, "glass", "_gls_", "_gls.", "window", "_win_", "_win.", "stained", "vitrail", "pane"))
            return MaterialClass.GlassWindow;

        // Roofs, tiles, slates, shingles
        if (ContainsAny(s, "roof", "_rof_", "_rof.", "shingle", "_sng_", "slate", "_slt_", "thatch", "rooftile", "gable"))
            return MaterialClass.RoofTile;

        // Foliage, trees, leaves, bushes, vines
        if (ContainsAny(s, "foliage", "leaf", "leaves", "_lea_", "tree", "_tre_", "/tree/", "/plant/",
            "bush", "_bsh_", "vine", "_vin_", "hedge", "shrub", "ivy", "branch", "canopy_leaf",
            "bgcommon/nature/tree", "bgcommon/nature/plant", "flower", "fern", "moss_leaf"))
            return MaterialClass.Foliage;

        // Metal, iron, steel, chains, gates, Allagan, Solution Nine
        if (ContainsAny(s, "metal", "_met_", "_met.", "iron", "_irn_", "steel", "_stl_", "chain", "_chn_",
            "gate", "_gat_", "grate", "railing", "bronze", "copper", "brass", "gear", "pipe", "allag",
            "garlean", "magitek", "solution_nine", "cyber", "neon_met", "anchor", "cannon"))
            return MaterialClass.MetalIron;

        // Interior floors, carpets, indoor tiles
        if (ContainsAny(s, "carpet", "rug_", "_rug_", "interior_fl", "in_flr", "_flr_in", "parquet", "tatami", "mosaic_fl"))
            return MaterialClass.InteriorFloor;

        // Roads, cobblestones, stairs, bridges, paving
        if (ContainsAny(s, "cobble", "_cbl_", "road", "_rd_", "pave", "paving", "stair", "_str_", "step_",
            "bridge", "_brg_", "walkway", "plaza_fl", "sidewalk", "flagstone"))
            return MaterialClass.RoadCobble;

        // Wood, timber, planks, docks, piers, crates, barrels, chum buckets
        if (ContainsAny(s, "wood", "_wod_", "_wod.", "timber", "plank", "_plk_", "dock", "_dck_",
            "pier", "_pir_", "wharf", "crate", "_crt_", "barrel", "_brl_", "bucket", "fence",
            "beam", "log_", "lumber", "deck", "jetty", "quay_wood", "scaffold", "signpost", "bench", "table", "chair"))
            return MaterialClass.WoodTimber;

        // Marble, quartz, whitewashed limestone, alabaster
        if (ContainsAny(s, "marble", "_mrb_", "quartz", "_qtz_", "whitewash", "limestone", "calcite",
            "alabaster", "ivory_st", "plaster_wht", "_wht_st", "sharlayan_st", "amaurot_st"))
            return MaterialClass.MarbleQuartz;

        // Snow & ice
        if (ContainsAny(s, "snow", "_snw_", "_snw.", "ice", "_ice_", "glacier", "frost"))
            return MaterialClass.Snow;

        // Sand & beach & desert
        if (ContainsAny(s, "sand", "_snd_", "_snd.", "beach", "_bch_", "dune", "desert"))
            return MaterialClass.Sand;

        // Cliffs, rocks, boulders
        if (ContainsAny(s, "cliff", "_clf_", "rock", "_rck_", "_rck.", "boulder", "crag", "canyon", "outcrop",
            "bgcommon/nature/rock"))
            return MaterialClass.CliffRock;

        // Stone walls, masonry, bricks, castles, concrete
        if (ContainsAny(s, "stone", "_stn_", "_stn.", "brick", "_brk_", "wall", "_wal_", "masonry",
            "castle", "_cst_", "concrete", "pillar", "column", "arch", "tower", "fort", "rampart", "plaster"))
            return MaterialClass.StoneWall;

        // Grass / earth terrain
        if (isMaterialName && ContainsAny(s, "grass", "_grs_", "dirt", "soil", "earth", "meadow", "turf", "mud"))
            return MaterialClass.TerrainDefault;

        return MaterialClass.Empty;
    }

    private static bool IsWhitewashedZoneAsset(string path) =>
        ContainsAny(path, "/s1t1/", "/s1t2/", "s1t1_", "s1t2_", "/e3t1/", "e3t1_", "/n4f4/", "n4f4_", "/w1t1/");

    private static string Normalize(string? s) =>
        string.IsNullOrWhiteSpace(s) ? "" : s.Replace('\\', '/').Trim().ToLowerInvariant();

    private static bool ContainsAny(string haystack, params string[] needles)
    {
        foreach (var n in needles)
            if (haystack.Contains(n, StringComparison.Ordinal)) return true;
        return false;
    }
}
