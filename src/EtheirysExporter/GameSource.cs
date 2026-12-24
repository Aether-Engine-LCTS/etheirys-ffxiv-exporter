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
        var geo = MdlReader.Read(mdl, SurfaceKind.Terrain);
        warnings.AddRange(geo.Warnings.Select(w => $"{path}: {w}"));
        water = geo.WaterTriangles;
        return geo.Triangles;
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

internal static class TerrainLoader
{
    /// <summary>
    /// Loads bgplate/terrain.tera and each plate model bgplate/NNNN.mdl, translating every plate
    /// to PlateSize * (x + 0.5, 0, z + 0.5) (plate vertices are stored relative to the plate centre).
    /// </summary>
    public static TerrainResult? Load(IGameSource src, string basePath, List<string> warnings)
    {
        var teraPath = basePath + "bgplate/terrain.tera";
        var bytes = src.ReadBytes(teraPath);
        if (bytes is null) return null;
        if (bytes.Length < 0x34) { warnings.Add($"{teraPath}: too small"); return null; }

        var plateCount = BitConverter.ToUInt32(bytes, 4);
        var plateSize = BitConverter.ToUInt32(bytes, 8);
        if (plateSize == 0 || plateSize > 100000) { warnings.Add($"{teraPath}: odd plate size {plateSize}"); return null; }
        if (0x34 + plateCount * 4 > bytes.Length) { warnings.Add($"{teraPath}: truncated plate table"); return null; }

        var result = new TerrainResult { PlateSize = plateSize };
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

            var mdlPath = $"{basePath}bgplate/{i:D4}.mdl";
            try
            {
                var tris = src.ReadTerrainPlate(mdlPath, warnings, out var water);
                if (tris is null) { warnings.Add($"{mdlPath}: missing plate model"); continue; }
                var shift = System.Numerics.Matrix4x4.CreateTranslation(tx, 0, tz);
                result.Triangles.AddRange(tris.Select(t => t.Transform(shift, SurfaceKind.Terrain)));
                result.Water.AddRange(water.Select(t => t.Transform(shift, SurfaceKind.Water)));
                result.Plates++;
            }
            catch (Exception ex)
            {
                warnings.Add($"{mdlPath}: {ex.Message}");
            }
        }
        if (plateCount > 0)
            result.Bounds = new Bounds3(new System.Numerics.Vector3(minX, 0, minZ), new System.Numerics.Vector3(maxX, 0, maxZ));
        return result;
    }
}
