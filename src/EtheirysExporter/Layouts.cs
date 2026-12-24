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
/// Walks a zone's layout files (level/bg.lgb, planmap.lgb, planevent.lgb, planlive.lgb; planner.lgb is
/// deliberately not read: it is not a standard LGB1 layout and made Lumina try to allocate ~82 GB)
/// and nested shared groups (.sgb), collecting placed collision meshes with world transforms,
/// zone-line ExitRanges, PopRanges, Aetherytes and EventNPC positions.
/// </summary>
/// <summary>Reads a zone's layouts (implemented by <see cref="LayoutReader"/>; tests can substitute a fake).</summary>
internal interface ILayoutSource
{
    LayoutContents ReadZone(string basePath);
    void ClearCaches();
}

internal sealed class LayoutReader : ILayoutSource
{
    /// <summary>Deepest nested shared-group level expanded (the zone layouts themselves are depth 0).</summary>
    public const int MaxSharedGroupDepth = 8;

    /// <summary>
    /// Safety cap on collision placements collected for one zone or one shared group. Normal cities have far
    /// fewer; the cap only stops runaway growth if shared groups reference each other in a multiplying DAG.
    /// </summary>
    public const int MaxCollisionPlacements = 2_000_000;

    private readonly Func<string, LayerCommon.Layer[]?> _readLgb;
    private readonly Func<string, LayerGroup[]?> _readSgb;
    private readonly Dictionary<string, List<CollisionPlacement>> _sgbCache = new(StringComparer.OrdinalIgnoreCase);
    private long _sgbCachePlacements;
    private bool _sgbCacheBudgetWarned;

    /// <summary>Once the cached shared-group lists together hold more placements than this, further .sgb lists are not kept.</summary>
    public const int MaxCachedSgbPlacements = 500_000;

    /// <summary>Optional verbose trace sink (set when --verbose is given). Called before/after each layout file read.</summary>
    public Action<string>? Trace { get; set; }

    private void T(string msg) => Trace?.Invoke(msg);

    public LayoutReader(GameData data)
    {
        _readLgb = path => ReadChecked<LgbFile, LayerCommon.Layer[]>(data, path, LayoutHeader.IsValidLgb, f => f.Layers);
        _readSgb = path => ReadChecked<SgbFile, LayerGroup[]>(data, path, LayoutHeader.IsValidSgb, f => f.LayerGroups);
    }

    private delegate bool HeaderCheck(ReadOnlySpan<byte> data, out string reason);

    /// <summary>
    /// Reads the raw bytes first (GameData.GetFile returns a plain FileResource, whose LoadFile does nothing),
    /// checks the header, and only then lets Lumina parse the file. A bad header throws so the caller logs a warning.
    /// </summary>
    private static TOut? ReadChecked<TFile, TOut>(GameData data, string path, HeaderCheck check, Func<TFile, TOut?> select)
        where TFile : Lumina.Data.FileResource
    {
        if (!data.FileExists(path)) return default;
        var raw = data.GetFile(path)?.Data;
        if (raw is null) return default;
        if (!check(raw, out var reason))
            throw new InvalidDataException($"skipped: not a valid {typeof(TFile).Name} layout header ({reason})");
        var f = data.GetFile<TFile>(path);
        return f is null ? default : select(f);
    }

    /// <summary>Test hook: supplies layout layers directly instead of reading sqpack through Lumina.</summary>
    internal LayoutReader(Func<string, LayerCommon.Layer[]?> readLgb, Func<string, LayerGroup[]?> readSgb)
    {
        _readLgb = readLgb;
        _readSgb = readSgb;
    }

    /// <summary>Drops cached shared-group contents (called between zones).</summary>
    public void ClearCaches() { _sgbCache.Clear(); _sgbCachePlacements = 0; _sgbCacheBudgetWarned = false; }

    public static readonly string[] LayoutFiles = { "bg.lgb", "planmap.lgb", "planevent.lgb", "planlive.lgb" };

    public LayoutContents ReadZone(string basePath)
    {
        var result = new LayoutContents();
        foreach (var lf in LayoutFiles)
        {
            var path = basePath + "level/" + lf;
            LayerCommon.Layer[]? layers = null;
            T($"reading {path} (sgb cache={_sgbCache.Count}/{_sgbCachePlacements} placements)");
            try
            {
                layers = _readLgb(path);
            }
            catch (Exception ex)
            {
                result.Warnings.Add($"{path}: {ex.Message}");
            }
            if (layers is null) { T($"{path}: not present or unreadable"); continue; }
            T($"parsed {path}: {layers.Length} layers");
            result.FilesRead.Add(path);
            foreach (var layer in layers)
            {
                var n = layer.InstanceObjects?.Length ?? 0;
                if (n > 100) T($"layer {lf}/{layer.Name}: {n} instances (collisions so far {result.Collisions.Count})");
                WalkLayer(layer, Matrix4x4.Identity, lf, result, 0);
            }
            T($"walked {path}: {result.Collisions.Count} collision placements so far");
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
                    if (depth >= MaxSharedGroupDepth || string.IsNullOrEmpty(sg.AssetPath)) break;
                    if (result.Collisions.Count >= MaxCollisionPlacements) { CapWarn(result); break; }
                    var expanded = LoadSgb(Normalize(sg.AssetPath), result, depth + 1);
                    foreach (var c in expanded)
                    {
                        if (result.Collisions.Count >= MaxCollisionPlacements) { CapWarn(result); break; }
                        result.Collisions.Add(c with { Transform = c.Transform * world, Source = source });
                    }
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

    private void CapWarn(LayoutContents result)
    {
        var w = $"layout collision placements reached the safety cap ({MaxCollisionPlacements}); further shared-group placements were skipped";
        if (!result.Warnings.Contains(w)) result.Warnings.Add(w);
    }

    /// <summary>
    /// Returns collision placements inside a shared group, relative to the group's origin.
    /// <paramref name="depth"/> is the nesting level of this shared group (1 = referenced directly from a zone layout).
    /// Cached per path for the current zone. If the same shared group is reached at different depths, the cached
    /// expansion is the one from the depth where it was first loaded; the depth limit is only a safety net
    /// against runaway nesting, so this does not affect normal layouts.
    /// </summary>
    private List<CollisionPlacement> LoadSgb(string path, LayoutContents result, int depth)
    {
        if (_sgbCache.TryGetValue(path, out var cached)) return cached;
        var list = new List<CollisionPlacement>();
        _sgbCache[path] = list; // prevent recursion loops
        try
        {
            T($"reading sgb[d={depth}] {path} (cache={_sgbCache.Count}/{_sgbCachePlacements} placements, collisions={result.Collisions.Count})");
            var groups = _readSgb(path);
            if (groups is null) return list;
            var inner = new LayoutContents();
            foreach (var grp in groups)
                foreach (var layer in grp.Layers ?? Array.Empty<LayerCommon.Layer>())
                    WalkLayer(layer, Matrix4x4.Identity, "sgb", inner, depth);
            list.AddRange(inner.Collisions);
            foreach (var w in inner.Warnings) result.Warnings.Add(w);
            if (Trace != null || list.Count > 50)
                T($"parsed sgb[d={depth}] {path}: {groups.Length} groups, {list.Count} collision placements");
        }
        catch (Exception ex)
        {
            result.Warnings.Add($"{path}: {ex.Message}");
            T($"failed sgb[d={depth}] {path}: {ex.Message}");
        }
        if (_sgbCachePlacements + list.Count > MaxCachedSgbPlacements)
        {
            // Keep the cache from holding tens of millions of placements across many shared groups:
            // drop this list from the cache (it is still returned to the caller) so it can be collected.
            _sgbCache.Remove(path);
            if (!_sgbCacheBudgetWarned)
            {
                _sgbCacheBudgetWarned = true;
                var w = $"shared-group cache passed {MaxCachedSgbPlacements} placements; further .sgb results are not cached";
                result.Warnings.Add(w);
                T(w);
            }
        }
        else _sgbCachePlacements += list.Count;
        return list;
    }

    private static Vector3 SafeScale(Vector3 s) => new(
        s.X == 0 ? 1 : s.X, s.Y == 0 ? 1 : s.Y, s.Z == 0 ? 1 : s.Z);

    public static string Normalize(string p) => p.Replace('\\', '/').Trim().ToLowerInvariant();
}
