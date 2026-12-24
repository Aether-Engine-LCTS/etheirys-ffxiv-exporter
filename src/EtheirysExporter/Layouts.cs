using System.Numerics;
using Lumina;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;

namespace EtheirysExporter;

internal sealed record CollisionPlacement(string Path, Matrix4x4 Transform, string Source, uint InstanceId);

internal sealed record VisualPlacement(string ModelPath, string? CollisionPath, Matrix4x4 Transform, string Source, uint InstanceId);

internal sealed record LightInfo(uint InstanceId, string Type, Vector3 Position, byte R, byte G, byte B,
    float Intensity, float Range, float Attenuation, string SourceAsset, string Layer);

internal sealed record ExitInfo(uint InstanceId, Vector3 Position, Vector3 Scale, int Shape, ushort DestTerritoryId,
    ushort ZoneId, uint DestInstanceId, uint ReturnInstanceId, int ExitType, string Layer);

internal sealed record PopInfo(uint InstanceId, Vector3 Position, int PopType, string Layer);

internal sealed record PlacedPoint(uint InstanceId, Vector3 Position, uint BaseId, string Layer);

internal sealed class LayoutContents
{
    public List<CollisionPlacement> Collisions { get; } = new();
    public List<VisualPlacement> Visuals { get; } = new();
    public List<LightInfo> Lights { get; } = new();
    public List<ExitInfo> Exits { get; } = new();
    public List<PopInfo> Pops { get; } = new();
    public Dictionary<uint, Vector3> InstancePositions { get; } = new();
    public List<PlacedPoint> Aetherytes { get; } = new();
    public List<PlacedPoint> EventNpcs { get; } = new();
    public List<string> FilesRead { get; } = new();
    public List<string> Warnings { get; } = new();
}

/// <summary>Reads a zone's layouts (implemented by <see cref="LayoutReader"/>; tests can substitute a fake).</summary>
internal interface ILayoutSource
{
    LayoutContents ReadZone(string basePath);
    void ClearCaches();
}

/// <summary>
/// Walks a zone's layout files (level/bg.lgb, planmap.lgb, planevent.lgb, planlive.lgb; planner.lgb is
/// deliberately not read: it is not a standard LGB1 layout and made Lumina try to allocate ~82 GB)
/// and nested shared groups (.sgb), collecting placed collision meshes, visual .mdl meshes,
/// light sources, zone-line ExitRanges, PopRanges, Aetherytes and EventNPC positions.
/// </summary>
internal sealed class LayoutReader : ILayoutSource
{
    /// <summary>Deepest nested shared-group level expanded (the zone layouts themselves are depth 0).</summary>
    public const int MaxSharedGroupDepth = 8;

    /// <summary>Safety cap on collision placements collected for one zone.</summary>
    public const int MaxCollisionPlacements = 2_000_000;

    /// <summary>Safety cap on visual .mdl placements collected for one zone.</summary>
    public const int MaxVisualPlacements = 2_000_000;

    /// <summary>Safety cap on light sources collected for one zone.</summary>
    public const int MaxLights = 200_000;

    private sealed class SgbExpansion
    {
        public List<CollisionPlacement> Collisions { get; } = new();
        public List<VisualPlacement> Visuals { get; } = new();
        public List<LightInfo> Lights { get; } = new();
        public int TotalItems => Collisions.Count + Visuals.Count + Lights.Count;
    }

    private readonly Func<string, LayerCommon.Layer[]?> _readLgb;
    private readonly Func<string, LayerGroup[]?> _readSgb;
    private readonly Dictionary<string, SgbExpansion> _sgbCache = new(StringComparer.OrdinalIgnoreCase);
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
                if (n > 100) T($"layer {lf}/{layer.Name}: {n} instances (collisions={result.Collisions.Count}, visuals={result.Visuals.Count}, lights={result.Lights.Count})");
                WalkLayer(layer, Matrix4x4.Identity, lf, result, 0);
            }
            T($"walked {path}: {result.Collisions.Count} collisions, {result.Visuals.Count} visuals, {result.Lights.Count} lights");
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
                    string? normCp = null;
                    if (!string.IsNullOrEmpty(cp) && bg.CollisionType != ModelCollisionType.None)
                    {
                        normCp = Normalize(cp);
                        if (result.Collisions.Count < MaxCollisionPlacements)
                            result.Collisions.Add(new CollisionPlacement(normCp, world, source, inst.InstanceId));
                        else CapWarn(result);
                    }
                    var mp = bg.AssetPath;
                    if (!string.IsNullOrEmpty(mp))
                    {
                        if (result.Visuals.Count < MaxVisualPlacements)
                            result.Visuals.Add(new VisualPlacement(Normalize(mp), normCp, world, source, inst.InstanceId));
                        else VisualCapWarn(result);
                    }
                    break;
                }
                case LayerEntryType.CollisionBox when inst.Object is LayerCommon.CollisionBoxInstanceObject cb:
                {
                    if (!string.IsNullOrEmpty(cb.CollisionAssetPath))
                    {
                        if (result.Collisions.Count < MaxCollisionPlacements)
                            result.Collisions.Add(new CollisionPlacement(Normalize(cb.CollisionAssetPath), world, source, inst.InstanceId));
                        else CapWarn(result);
                    }
                    break;
                }
                case LayerEntryType.LayLight when inst.Object is LayerCommon.LightInstanceObject light:
                {
                    if (light.LightType == LightType.None) break;
                    if (result.Lights.Count >= MaxLights) break;
                    var maxScale = MaxScale(world);
                    var range = light.RangeRate > 0f ? maxScale * light.RangeRate : maxScale;
                    var c = light.DiffuseColorHDRI;
                    result.Lights.Add(new LightInfo(
                        inst.InstanceId,
                        light.LightType.ToString().ToLowerInvariant(),
                        pos,
                        c.Red, c.Green, c.Blue,
                        c.Intensity,
                        range,
                        light.Attenuation,
                        source,
                        layerName));
                    break;
                }
                case LayerEntryType.SharedGroup when inst.Object is LayerCommon.SharedGroupInstanceObject sg:
                {
                    if (depth >= MaxSharedGroupDepth || string.IsNullOrEmpty(sg.AssetPath)) break;
                    if (result.Collisions.Count >= MaxCollisionPlacements && result.Visuals.Count >= MaxVisualPlacements)
                    {
                        CapWarn(result);
                        break;
                    }
                    var sgbPath = Normalize(sg.AssetPath);
                    var expanded = LoadSgb(sgbPath, result, depth + 1);
                    foreach (var c in expanded.Collisions)
                    {
                        if (result.Collisions.Count >= MaxCollisionPlacements) { CapWarn(result); break; }
                        result.Collisions.Add(c with { Transform = c.Transform * world, Source = source });
                    }
                    foreach (var v in expanded.Visuals)
                    {
                        if (result.Visuals.Count >= MaxVisualPlacements) { VisualCapWarn(result); break; }
                        result.Visuals.Add(v with { Transform = v.Transform * world, Source = source });
                    }
                    var parentScale = MaxScale(world);
                    foreach (var l in expanded.Lights)
                    {
                        if (result.Lights.Count >= MaxLights) break;
                        result.Lights.Add(l with
                        {
                            Position = Vector3.Transform(l.Position, world),
                            Range = l.Range * parentScale,
                            SourceAsset = l.SourceAsset == "sgb" ? sgbPath : l.SourceAsset,
                        });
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

    private void VisualCapWarn(LayoutContents result)
    {
        var w = $"layout visual placements reached the safety cap ({MaxVisualPlacements}); further visual placements were skipped";
        if (!result.Warnings.Contains(w)) result.Warnings.Add(w);
    }

    private SgbExpansion LoadSgb(string path, LayoutContents result, int depth)
    {
        if (_sgbCache.TryGetValue(path, out var cached)) return cached;
        var exp = new SgbExpansion();
        _sgbCache[path] = exp; // prevent recursion loops
        try
        {
            T($"reading sgb[d={depth}] {path} (cache={_sgbCache.Count}/{_sgbCachePlacements} placements, collisions={result.Collisions.Count}, visuals={result.Visuals.Count})");
            var groups = _readSgb(path);
            if (groups is null) return exp;
            var inner = new LayoutContents();
            foreach (var grp in groups)
                foreach (var layer in grp.Layers ?? Array.Empty<LayerCommon.Layer>())
                    WalkLayer(layer, Matrix4x4.Identity, path, inner, depth);
            exp.Collisions.AddRange(inner.Collisions);
            exp.Visuals.AddRange(inner.Visuals);
            exp.Lights.AddRange(inner.Lights);
            foreach (var w in inner.Warnings) result.Warnings.Add(w);
            if (Trace != null || exp.TotalItems > 50)
                T($"parsed sgb[d={depth}] {path}: {groups.Length} groups, {exp.Collisions.Count} collisions, {exp.Visuals.Count} visuals, {exp.Lights.Count} lights");
        }
        catch (Exception ex)
        {
            result.Warnings.Add($"{path}: {ex.Message}");
            T($"failed sgb[d={depth}] {path}: {ex.Message}");
        }
        if (_sgbCachePlacements + exp.TotalItems > MaxCachedSgbPlacements)
        {
            _sgbCache.Remove(path);
            if (!_sgbCacheBudgetWarned)
            {
                _sgbCacheBudgetWarned = true;
                var w = $"shared-group cache passed {MaxCachedSgbPlacements} placements; further .sgb results are not cached";
                result.Warnings.Add(w);
                T(w);
            }
        }
        else _sgbCachePlacements += exp.TotalItems;
        return exp;
    }

    private static float MaxScale(Matrix4x4 m)
    {
        var sx = new Vector3(m.M11, m.M12, m.M13).Length();
        var sy = new Vector3(m.M21, m.M22, m.M23).Length();
        var sz = new Vector3(m.M31, m.M32, m.M33).Length();
        var mx = MathF.Max(sx, MathF.Max(sy, sz));
        return mx > 1e-6f ? mx : 1f;
    }

    private static Vector3 SafeScale(Vector3 s) => new(
        s.X == 0 ? 1 : s.X, s.Y == 0 ? 1 : s.Y, s.Z == 0 ? 1 : s.Z);

    public static string Normalize(string p) => p.Replace('\\', '/').Trim().ToLowerInvariant();
}
