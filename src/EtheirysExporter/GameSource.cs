using Lumina;
using Lumina.Data.Files;
using Lumina.Data.Files.Pcb;

namespace EtheirysExporter;

/// <summary>Read-only access to the game archives. Lumina opens sqpack files for reading only.</summary>
internal interface IGameSource
{
    bool Exists(string path);
    byte[]? ReadBytes(string path);
    List<Tri>? ReadTerrainPlate(string path, List<string> warnings, out List<Tri> water);

    /// <summary>Reads a placed visual .mdl render mesh with material classification and optional light-LOD selection.</summary>
    MdlGeometry? ReadModel(string path, SurfaceKind kind, bool preferLightLod, List<string> warnings)
    {
        var bytes = ReadBytes(path);
        if (bytes is null) return null;
        var geo = MdlReader.ReadFromBytes(bytes, kind, assetPath: path, preferLightLod: preferLightLod);
        foreach (var w in geo.Warnings) warnings.Add($"{path}: {w}");
        return geo;
    }

    /// <summary>Reads the local bounding box of a placed .mdl without decoding its vertex buffers when possible.</summary>
    Bounds3? ReadModelBounds(string path, List<string> warnings)
    {
        var bytes = ReadBytes(path);
        if (bytes is null) return null;
        try
        {
            var mdl = MdlReader.LoadMdlFile(bytes);
            return MdlReader.ReadBounds(mdl);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            warnings.Add($"{path}: {ex.Message}");
            return null;
        }
    }
}

internal sealed class LuminaGameSource : IGameSource
{
    private readonly GameData _data;
    public LuminaGameSource(GameData data) => _data = data;
    public GameData Data => _data;

    public bool Exists(string path)
    {
        try { return _data.FileExists(path); }
        catch { return false; }
    }

    public byte[]? ReadBytes(string path)
    {
        try
        {
            if (!_data.FileExists(path)) return null;
            return _data.GetFile(path)?.Data;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new IOException($"failed reading {path}: {ex.Message}", ex);
        }
    }

    public List<Tri>? ReadTerrainPlate(string path, List<string> warnings, out List<Tri> water)
    {
        water = new List<Tri>();
        if (!Exists(path)) return null;
        var mdl = _data.GetFile<MdlFile>(path);
        if (mdl is null) return null;
        var geo = MdlReader.Read(mdl, SurfaceKind.Terrain, assetPath: path, preferLightLod: false, maxTriangles: int.MaxValue);
        warnings.AddRange(geo.Warnings.Select(w => $"{path}: {w}"));
        water = geo.WaterTriangles;
        return geo.Triangles;
    }

    public MdlGeometry? ReadModel(string path, SurfaceKind kind, bool preferLightLod, List<string> warnings)
    {
        if (!Exists(path)) return null;
        try
        {
            var mdl = _data.GetFile<MdlFile>(path);
            if (mdl is null) return null;
            var geo = MdlReader.Read(mdl, kind, assetPath: path, preferLightLod: preferLightLod);
            warnings.AddRange(geo.Warnings.Select(w => $"{path}: {w}"));
            return geo;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            warnings.Add($"{path}: {ex.Message}");
            return null;
        }
    }

    public Bounds3? ReadModelBounds(string path, List<string> warnings)
    {
        if (!Exists(path)) return null;
        try
        {
            var mdl = _data.GetFile<MdlFile>(path);
            return mdl is null ? null : MdlReader.ReadBounds(mdl);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            warnings.Add($"{path}: {ex.Message}");
            return null;
        }
    }
}

internal sealed class TerrainResult
{
    public List<Tri> Triangles { get; } = new();
    public List<Tri> Water { get; } = new();
    public int Plates { get; set; }
    public float PlateSize { get; set; }
    public Bounds3? Bounds { get; set; }
}

internal readonly record struct TerrainPlate(int Index, float CenterX, float CenterZ);

/// <summary>Plate table of bgplate/terrain.tera; plate models are loaded one at a time on demand.</summary>
internal sealed class TerrainIndex
{
    public string BasePath { get; init; } = "";
    public float PlateSize { get; init; }
    public int PlateCount => Plates.Count;
    public List<TerrainPlate> Plates { get; } = new();
    public Bounds3? Bounds { get; set; }
    /// <summary>Number of plate models successfully read during the last ForEachPlate pass.</summary>
    public int PlatesLoaded { get; set; }

    public string PlatePath(int i) => $"{BasePath}bgplate/{i:D4}.mdl";

    /// <summary>Loads each plate model, invokes the callback with its triangles and placement shift, then drops it.</summary>
    public void ForEachPlate(IGameSource src, List<string> warnings, Action<List<Tri>, List<Tri>, System.Numerics.Matrix4x4> action, bool includeWarnings)
    {
        var loaded = 0;
        foreach (var p in Plates)
        {
            var mdlPath = PlatePath(p.Index);
            var local = new List<string>();
            try
            {
                var tris = src.ReadTerrainPlate(mdlPath, local, out var water);
                if (includeWarnings) warnings.AddRange(local);
                if (tris is null) { if (includeWarnings) warnings.Add($"{mdlPath}: missing plate model"); continue; }
                action(tris, water, System.Numerics.Matrix4x4.CreateTranslation(p.CenterX, 0, p.CenterZ));
                loaded++;
            }
            catch (Exception ex)
            {
                if (includeWarnings) warnings.Add($"{mdlPath}: {ex.Message}");
            }
        }
        PlatesLoaded = loaded;
    }
}

internal static class TerrainLoader
{
    /// <summary>Reads bgplate/terrain.tera and computes plate positions and bounds without loading plate models.</summary>
    public static TerrainIndex? ReadIndex(IGameSource src, string basePath, List<string> warnings)
    {
        var teraPath = basePath + "bgplate/terrain.tera";
        var bytes = src.ReadBytes(teraPath);
        if (bytes is null) return null;
        if (bytes.Length < 0x34) { warnings.Add($"{teraPath}: too small"); return null; }

        var plateCount = BitConverter.ToUInt32(bytes, 4);
        var plateSize = BitConverter.ToUInt32(bytes, 8);
        if (plateSize == 0 || plateSize > 100000) { warnings.Add($"{teraPath}: odd plate size {plateSize}"); return null; }
        if (0x34 + plateCount * 4 > bytes.Length) { warnings.Add($"{teraPath}: truncated plate table"); return null; }

        var result = new TerrainIndex { BasePath = basePath, PlateSize = plateSize };
        float minX = float.PositiveInfinity, minZ = float.PositiveInfinity, maxX = float.NegativeInfinity, maxZ = float.NegativeInfinity;
        for (var i = 0; i < plateCount; i++)
        {
            short px = BitConverter.ToInt16(bytes, (int)(0x34 + i * 4));
            short pz = BitConverter.ToInt16(bytes, (int)(0x34 + i * 4 + 2));
            var tx = plateSize * (px + 0.5f);
            var tz = plateSize * (pz + 0.5f);
            minX = MathF.Min(minX, tx - plateSize / 2f);
            maxX = MathF.Max(maxX, tx + plateSize / 2f);
            minZ = MathF.Min(minZ, tz - plateSize / 2f);
            maxZ = MathF.Max(maxZ, tz + plateSize / 2f);
            result.Plates.Add(new TerrainPlate(i, tx, tz));
        }
        if (plateCount > 0)
            result.Bounds = new Bounds3(new System.Numerics.Vector3(minX, 0, minZ), new System.Numerics.Vector3(maxX, 0, maxZ));
        return result;
    }

    public static TerrainResult? Load(IGameSource src, string basePath, List<string> warnings)
    {
        var index = ReadIndex(src, basePath, warnings);
        if (index is null) return null;
        var result = new TerrainResult { PlateSize = index.PlateSize, Bounds = index.Bounds };
        index.ForEachPlate(src, warnings, (tris, water, shift) =>
        {
            result.Triangles.AddRange(tris.Select(t => t.Transform(shift, SurfaceKind.Terrain)));
            result.Water.AddRange(water.Select(t => t.Transform(shift, SurfaceKind.Water)));
        }, includeWarnings: true);
        result.Plates = index.PlatesLoaded;
        return result;
    }
}
