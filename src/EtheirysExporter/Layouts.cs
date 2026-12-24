using System.Numerics;
using Lumina;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;

namespace EtheirysExporter;

internal sealed record CollisionPlacement(string Path, Matrix4x4 Transform, string Source, uint InstanceId);

internal sealed record ExitInfo(uint InstanceId, Vector3 Position, Vector3 Scale, int Shape, ushort DestTerritoryId,
    ushort ZoneId, uint DestInstanceId, uint ReturnInstanceId, int ExitType, string Layer);

internal sealed record PopInfo(uint InstanceId, Vector3 Position, int PopType, string Layer);

internal sealed record PlacedPoint(uint InstanceId, Vector3 Position, uint BaseId, string Layer);

internal sealed class LayoutContents
{
    public List<CollisionPlacement> Collisions { get; } = new();
    public List<ExitInfo> Exits { get; } = new();
    public List<PopInfo> Pops { get; } = new();
    public Dictionary<uint, Vector3> InstancePositions { get; } = new();
    public List<PlacedPoint> Aetherytes { get; } = new();
    public List<PlacedPoint> EventNpcs { get; } = new();
    public List<string> FilesRead { get; } = new();
    public List<string> Warnings { get; } = new();
}

/// <summary>
/// Walks a zone's layout files (level/bg.lgb, planmap.lgb, planevent.lgb, planlive.lgb, planner.lgb)
/// and nested shared groups (.sgb), collecting placed collision meshes with world transforms,
/// zone-line ExitRanges, PopRanges, Aetherytes and EventNPC positions.
/// </summary>
internal sealed class LayoutReader
{
    private readonly GameData _data;
    private readonly Dictionary<string, List<CollisionPlacement>> _sgbCache = new(StringComparer.OrdinalIgnoreCase);

    public LayoutReader(GameData data) => _data = data;

    /// <summary>Drops cached shared-group contents (called between zones).</summary>
    public void ClearCaches() => _sgbCache.Clear();

    public static readonly string[] LayoutFiles = { "bg.lgb", "planmap.lgb", "planevent.lgb", "planlive.lgb", "planner.lgb" };

    public LayoutContents ReadZone(string basePath)
    {
        var result = new LayoutContents();
        foreach (var lf in LayoutFiles)
        {
            var path = basePath + "level/" + lf;
            LgbFile? lgb = null;
            try
            {
                if (!_data.FileExists(path)) continue;
                lgb = _data.GetFile<LgbFile>(path);
            }
            catch (Exception ex)
            {
                result.Warnings.Add($"{path}: {ex.Message}");
            }
            if (lgb is null) continue;
            result.FilesRead.Add(path);
            foreach (var layer in lgb.Layers ?? Array.Empty<LayerCommon.Layer>())
                WalkLayer(layer, Matrix4x4.Identity, lf, result, 0);
        }
        return result;
    }

    private void WalkLayer(LayerCommon.Layer layer, Matrix4x4 parent, string source, LayoutContents result, int depth)
    {
        if (layer.FestivalID != 0) return; // seasonal/event-only layer
        var layerName = layer.Name ?? "";
        foreach (var inst in layer.InstanceObjects ?? Array.Empty<LayerCommon.InstanceObject>())
        {
            var t = inst.Transform;
            var local = Transforms.Compose(Transforms.ToVec(t.Translation), Transforms.ToVec(t.Rotation), SafeScale(Transforms.ToVec(t.Scale)));
            var world = local * parent;
            var pos = world.Translation;
            result.InstancePositions.TryAdd(inst.InstanceId, pos);

            switch (inst.AssetType)
            {
                case LayerEntryType.BG when inst.Object is LayerCommon.BGInstanceObject bg:
                {
                    var cp = bg.CollisionAssetPath;
                    if (!string.IsNullOrEmpty(cp) && bg.CollisionType != ModelCollisionType.None)
                        result.Collisions.Add(new CollisionPlacement(Normalize(cp), world, source, inst.InstanceId));
                    break;
                }
                case LayerEntryType.CollisionBox when inst.Object is LayerCommon.CollisionBoxInstanceObject cb:
                {
                    if (!string.IsNullOrEmpty(cb.CollisionAssetPath))
                        result.Collisions.Add(new CollisionPlacement(Normalize(cb.CollisionAssetPath), world, source, inst.InstanceId));
                    break;
                }
                case LayerEntryType.SharedGroup when inst.Object is LayerCommon.SharedGroupInstanceObject sg:
                {
                    if (depth > 8 || string.IsNullOrEmpty(sg.AssetPath)) break;
                    foreach (var c in LoadSgb(Normalize(sg.AssetPath), result))
                        result.Collisions.Add(c with { Transform = c.Transform * world, Source = source });
                    break;
                }
                case LayerEntryType.ExitRange when inst.Object is LayerCommon.ExitRangeInstanceObject ex:
                    result.Exits.Add(new ExitInfo(inst.InstanceId, pos, Transforms.ToVec(t.Scale),
                        (int)ex.ParentData.TriggerBoxShape, ex.TerritoryType, ex.ZoneId, ex.DestInstanceId,
                        ex.ReturnInstanceId, (int)ex.ExitType, layerName));
                    break;
                case LayerEntryType.PopRange when inst.Object is LayerCommon.PopRangeInstanceObject pop:
                    result.Pops.Add(new PopInfo(inst.InstanceId, pos, (int)pop.PopType, layerName));
                    break;
                case LayerEntryType.Aetheryte when inst.Object is LayerCommon.AetheryteInstanceObject ae:
                    result.Aetherytes.Add(new PlacedPoint(inst.InstanceId, pos, ae.ParentData.BaseId, layerName));
                    break;
                case LayerEntryType.EventNPC when inst.Object is LayerCommon.ENPCInstanceObject en:
                    result.EventNpcs.Add(new PlacedPoint(inst.InstanceId, pos, en.ParentData.ParentData.BaseId, layerName));
                    break;
            }
        }
    }

    /// <summary>Returns collision placements inside a shared group, relative to the group's origin.</summary>
    private List<CollisionPlacement> LoadSgb(string path, LayoutContents result)
    {
        if (_sgbCache.TryGetValue(path, out var cached)) return cached;
        var list = new List<CollisionPlacement>();
        _sgbCache[path] = list; // prevent recursion loops
        try
        {
            if (!_data.FileExists(path)) return list;
            var sgb = _data.GetFile<SgbFile>(path);
            if (sgb?.LayerGroups is null) return list;
            var inner = new LayoutContents();
            foreach (var grp in sgb.LayerGroups)
                foreach (var layer in grp.Layers ?? Array.Empty<LayerCommon.Layer>())
                    WalkLayer(layer, Matrix4x4.Identity, "sgb", inner, 1);
            list.AddRange(inner.Collisions);
        }
        catch (Exception ex)
        {
            result.Warnings.Add($"{path}: {ex.Message}");
        }
        return list;
    }

    private static Vector3 SafeScale(Vector3 s) => new(
        s.X == 0 ? 1 : s.X, s.Y == 0 ? 1 : s.Y, s.Z == 0 ? 1 : s.Z);

    public static string Normalize(string p) => p.Replace('\\', '/').Trim().ToLowerInvariant();
}
