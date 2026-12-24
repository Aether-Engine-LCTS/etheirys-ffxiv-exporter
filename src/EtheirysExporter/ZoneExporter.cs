using System.Numerics;

namespace EtheirysExporter;

internal sealed record ZoneLineRecord(uint FromTerritoryId, uint ExitInstanceId, float X, float Y, float Z,
    ushort DestTerritoryId, uint DestInstanceId, float? DestX, float? DestY, float? DestZ, int ExitType);

internal sealed class ZoneSummary
{
    public uint TerritoryId { get; set; }
    public string Folder { get; set; } = "";
    public string Name { get; set; } = "";
    public string PlaceName { get; set; } = "";
    public string Status { get; set; } = "ok";
    public float? MinX { get; set; }
    public float? MaxX { get; set; }
    public float? MinZ { get; set; }
    public float? MaxZ { get; set; }
    public float? MinY { get; set; }
    public float? MaxY { get; set; }
    public int Width { get; set; }
    public int Depth { get; set; }
    public bool HasTerrain { get; set; }
    public bool HasCollision { get; set; }
    public int ExitCount { get; set; }
    public List<string> Warnings { get; set; } = new();
}

/// <summary>Axis-aligned rectangle on the XZ plane.</summary>
internal struct Rect2
{
    public float MinX, MinZ, MaxX, MaxZ;
    public bool Valid;

    public void Include(float x0, float z0, float x1, float z1)
    {
        if (!float.IsFinite(x0) || !float.IsFinite(z0) || !float.IsFinite(x1) || !float.IsFinite(z1)) return;
        if (x1 < x0) (x0, x1) = (x1, x0);
        if (z1 < z0) (z0, z1) = (z1, z0);
        if (!Valid) { MinX = x0; MaxX = x1; MinZ = z0; MaxZ = z1; Valid = true; return; }
        MinX = MathF.Min(MinX, x0); MaxX = MathF.Max(MaxX, x1);
        MinZ = MathF.Min(MinZ, z0); MaxZ = MathF.Max(MaxZ, z1);
    }

    public void Include(Bounds3 b) => Include(b.Min.X, b.Min.Z, b.Max.X, b.Max.Z);
    public void Include(Vector3 p) => Include(p.X, p.Z, p.X, p.Z);
    public void Include(in Rect2 r) { if (r.Valid) { Include(r.MinX, r.MinZ, r.MinX, r.MinZ); Include(r.MaxX, r.MaxZ, r.MaxX, r.MaxZ); } }

    public readonly float CenterX => (MinX + MaxX) / 2;
    public readonly float CenterZ => (MinZ + MaxZ) / 2;

    public readonly bool Intersects(in Rect2 o) =>
        Valid && o.Valid && o.MaxX >= MinX && o.MinX <= MaxX && o.MaxZ >= MinZ && o.MinZ <= MaxZ;

    public readonly Rect2 Expanded(float m) => Valid
        ? new Rect2 { MinX = MinX - m, MaxX = MaxX + m, MinZ = MinZ - m, MaxZ = MaxZ + m, Valid = true }
        : this;

    public readonly Rect2 ClippedTo(in Rect2 o) => new()
    {
        MinX = MathF.Max(MinX, o.MinX), MaxX = MathF.Min(MaxX, o.MaxX),
        MinZ = MathF.Max(MinZ, o.MinZ), MaxZ = MathF.Min(MaxZ, o.MaxZ),
        Valid = true,
    };

    public override readonly string ToString() => $"[{MinX:0}..{MaxX:0}] x [{MinZ:0}..{MaxZ:0}]";
}

internal sealed class ZoneExporter
{
    /// <summary>Hard cap on either grid dimension (4096 x 4096 = 16.7M cells).</summary>
    public const int MaxGridDimension = 4096;
    /// <summary>How far (yalms) placed geometry may extend past the terrain / list.pcb core and still grow the grid.</summary>
    private const float CoreMargin = 256f;

    private readonly IGameSource _src;
    private readonly ILayoutSource? _layouts;
    private readonly Options _opt;

    /// <summary>
    /// Lightweight cross-zone cache: only what zone-line stitching and --skip-existing need (exit ranges and
    /// instance positions). Full layout contents, including the (possibly huge) collision placement lists,
    /// are never retained across zones.
    /// </summary>
    private readonly Dictionary<uint, LayoutIndex> _layoutIndex = new();

    /// <summary>Per-zone cache of placed .pcb local bounds, so each distinct mesh is read once (cleared after every zone).</summary>
    private readonly Dictionary<string, Bounds3?> _boundsCache = new(StringComparer.OrdinalIgnoreCase);

    // Per-zone cache of placed collision meshes (cleared after every zone).
    private readonly Dictionary<string, List<Tri>?> _pcbCache = new(StringComparer.OrdinalIgnoreCase);
    private long _pcbCacheTriangles;

    public List<ZoneLineRecord> ZoneLines { get; } = new();

    /// <summary>Receives short stage progress lines while a zone is exported (null = silent).</summary>
    public Action<string>? Progress { get; set; }

    /// <summary>Optional verbose trace sink (--verbose): called before each potentially allocating step.</summary>
    public Action<string>? Trace { get; set; }

    private void T(string msg) => Trace?.Invoke(msg);

    private static long WsMb()
    {
        using var p = System.Diagnostics.Process.GetCurrentProcess();
        p.Refresh();
        return p.WorkingSet64 / 1048576;
    }

    public ZoneExporter(IGameSource src, ILayoutSource? layouts, Options opt)
    {
        _src = src;
        _layouts = layouts;
        _opt = opt;
    }

    private LayoutContents ReadLayouts(TerritoryInfo t) => _layouts?.ReadZone(t.BasePath) ?? new LayoutContents();

    private LayoutIndex IndexFor(TerritoryInfo t)
    {
        if (_layoutIndex.TryGetValue(t.Id, out var idx)) return idx;
        var l = ReadLayouts(t);
        idx = new LayoutIndex(l.Exits, l.InstancePositions);
        _layoutIndex[t.Id] = idx;
        l.Collisions.Clear();
        return idx;
    }

    /// <summary>Number of territories whose lightweight layout index is cached (diagnostics/tests).</summary>
    internal int CachedLayoutIndexes => _layoutIndex.Count;

    /// <summary>Total collision placements retained in cross-zone caches; always 0 by design (diagnostics/tests).</summary>
    internal int RetainedCollisionPlacements => 0;

    /// <summary>Drops per-zone caches so memory does not accumulate across the whole-world export.</summary>
    public void ReleaseZoneResources()
    {
        _pcbCache.Clear();
        _pcbCacheTriangles = 0;
        _boundsCache.Clear();
        _layouts?.ClearCaches();
    }

    private byte[]? ReadBytesSafe(string path, List<string> warnings)
    {
        try { return _src.ReadBytes(path); }
        catch (Exception ex) { warnings.Add($"{path}: {ex.Message}"); return null; }
    }

    private List<Tri>? LoadPcb(string path, SurfaceKind kind, List<string> warnings)
    {
        if (_pcbCache.TryGetValue(path, out var cached)) return cached;
        List<Tri>? tris = null;
        try
        {
            var bytes = _src.ReadBytes(path);
            if (bytes != null)
            {
                if (PcbReader.IsList(bytes)) warnings.Add($"{path}: unexpected list.pcb where a mesh was expected");
                else tris = PcbReader.ReadMesh(bytes, kind);
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"{path}: {ex.Message}");
        }
        // keep at most ~4M cached triangles (~160 MB) per zone
        if (_pcbCacheTriangles > 4_000_000) { _pcbCache.Clear(); _pcbCacheTriangles = 0; }
        _pcbCache[path] = tris;
        _pcbCacheTriangles += tris?.Count ?? 0;
        return tris;
    }

    /// <summary>Candidate sqpack paths for a placed collision asset as referenced from a layout.</summary>
    internal static IEnumerable<string> PlacedPathCandidates(string raw, string basePath)
    {
        var p = raw.Replace('\\', '/').Trim().Trim('\0').Trim().ToLowerInvariant().TrimStart('/');
        if (p.Length == 0) yield break;
        var seen = new HashSet<string>();
        var list = new List<string> { p };
        if (!p.EndsWith(".pcb", StringComparison.Ordinal)) list.Add(p + ".pcb");
        if (!p.StartsWith("bg/", StringComparison.Ordinal) && !p.StartsWith("bgcommon/", StringComparison.Ordinal))
        {
            list.Add(basePath + p);
            if (!p.EndsWith(".pcb", StringComparison.Ordinal)) list.Add(basePath + p + ".pcb");
        }
        foreach (var c in list) if (seen.Add(c)) yield return c;
    }

    private string? ResolvePlacedPath(string raw, string basePath)
    {
        foreach (var c in PlacedPathCandidates(raw, basePath))
        {
            if (_pcbCache.ContainsKey(c)) return c;
            if (_src.Exists(c)) return c;
        }
        return null;
    }

    private sealed class TerrainChunk
    {
        public string Path = "";
        public string ListedAs = "";
        public Bounds3? Bounds;
    }

    private List<TerrainChunk> ReadTerrainChunks(TerritoryInfo t, out Bounds3? listBounds, List<string> warnings)
    {
        var chunks = new List<TerrainChunk>();
        listBounds = null;
        var listPath = t.BasePath + "collision/list.pcb";
        try
        {
            var listBytes = _src.ReadBytes(listPath);
            if (listBytes != null && PcbReader.IsList(listBytes))
            {
                var list = PcbReader.ReadList(listBytes);
                listBounds = list.Bounds;
                foreach (var e in list.Entries)
                {
                    var found = new TerrainChunk { ListedAs = e.FileName, Bounds = e.Bounds };
                    foreach (var name in e.FileNameCandidates)
                    {
                        var path = t.BasePath + "collision/" + name;
                        if (_src.Exists(path)) { found.Path = path; break; }
                    }
                    if (found.Path.Length == 0)
                        warnings.Add($"{e.FileName}: listed in list.pcb but not found (tried {string.Join(", ", e.FileNameCandidates)})");
                    chunks.Add(found);
                }
            }
        }
        catch (Exception ex) { warnings.Add($"{listPath}: {ex.Message}"); }
        return chunks;
    }

    private List<Tri>? LoadChunk(TerrainChunk c, List<string> warnings) =>
        c.Path.Length == 0 ? null : LoadPcb(c.Path, SurfaceKind.TerrainCollision, warnings);

    /// <summary>True if the zone already has a finished export (meta.json is written last).</summary>
    public static bool IsExported(TerritoryInfo t, string outRoot)
    {
        var dir = Path.Combine(outRoot, "zones", t.Folder);
        return File.Exists(Path.Combine(dir, "meta.json"));
    }

    /// <summary>For --skip-existing: rebuilds the summary and zone-line records of an already exported zone.</summary>
    public ZoneSummary LoadExisting(TerritoryInfo t, string outRoot, IReadOnlyDictionary<uint, TerritoryInfo> allById)
    {
        var dir = Path.Combine(outRoot, "zones", t.Folder);
        var summary = new ZoneSummary
        {
            TerritoryId = t.Id, Folder = "zones/" + t.Folder, Name = t.Name, PlaceName = t.PlaceName, Status = "skipped",
        };
        try
        {
            var meta = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "meta.json")))!;
            if (meta["heightmap"] is { } hm)
            {
                summary.Width = (int)hm["width"]!; summary.Depth = (int)hm["depth"]!;
                summary.MinX = (float)hm["originX"]!; summary.MinZ = (float)hm["originZ"]!;
                summary.MaxX = summary.MinX + summary.Width; summary.MaxZ = summary.MinZ + summary.Depth;
            }
            else summary.Status = "skipped (no-geometry)";
            summary.HasTerrain = (bool?)meta["terrain"]?["present"] ?? false;
            summary.HasCollision = File.Exists(Path.Combine(dir, "heightmap.f32.gz"));
            if (meta["warnings"] is System.Text.Json.Nodes.JsonArray wa)
                foreach (var w in wa) if (w != null) summary.Warnings.Add(w.ToString());
        }
        catch (Exception ex)
        {
            summary.Warnings.Add("could not read existing meta.json: " + ex.Message);
        }
        var layouts = IndexFor(t);
        summary.ExitCount = layouts.Exits.Count;
        foreach (var ex in layouts.Exits) ZoneLines.Add(MakeZoneLine(t, ex, allById));
        return summary;
    }

    private ZoneLineRecord MakeZoneLine(TerritoryInfo t, ExitInfo ex, IReadOnlyDictionary<uint, TerritoryInfo> allById)
    {
        Vector3? dest = null;
        if (ex.DestTerritoryId != 0 && allById.TryGetValue(ex.DestTerritoryId, out var dt))
        {
            var dl = IndexFor(dt);
            if (dl.InstancePositions.TryGetValue(ex.DestInstanceId, out var dp)) dest = dp;
        }
        return new ZoneLineRecord(t.Id, ex.InstanceId, ex.Position.X, ex.Position.Y, ex.Position.Z,
            ex.DestTerritoryId, ex.DestInstanceId, dest?.X, dest?.Y, dest?.Z, ex.ExitType);
    }

    private static Rect2 TransformBounds(Bounds3 b, Matrix4x4 m)
    {
        var r = new Rect2();
        for (var k = 0; k < 8; k++)
        {
            var c = new Vector3((k & 1) == 0 ? b.Min.X : b.Max.X, (k & 2) == 0 ? b.Min.Y : b.Max.Y, (k & 4) == 0 ? b.Min.Z : b.Max.Z);
            var w = Vector3.Transform(c, m);
            r.Include(w);
        }
        return r;
    }

    /// <summary>World-space XZ rectangle covered by the zone's map texture (2048 px, see xivapi MapCoordinates.md).</summary>
    internal static Rect2? MapBounds(TerritoryInfo t)
    {
        if (t.SizeFactor == 0 || t.MapId == 0) return null;
        var half = 1024f * 100f / t.SizeFactor;
        var r = new Rect2();
        r.Include(-t.OffsetX - half, -t.OffsetY - half, -t.OffsetX + half, -t.OffsetY + half);
        return r;
    }

    public ZoneSummary Export(TerritoryInfo t, string outRoot, IReadOnlyDictionary<uint, TerritoryInfo> allById)
    {
        try { return ExportCore(t, outRoot, allById); }
        finally { ReleaseZoneResources(); }
    }

    private ZoneSummary ExportCore(TerritoryInfo t, string outRoot, IReadOnlyDictionary<uint, TerritoryInfo> allById)
    {
        var warnings = new List<string>();
        var summary = new ZoneSummary
        {
            TerritoryId = t.Id, Folder = "zones/" + t.Folder, Name = t.Name, PlaceName = t.PlaceName,
        };
        var dir = Path.Combine(outRoot, "zones", t.Folder);
        Directory.CreateDirectory(dir);

        // 1. Terrain plate index (bounds only; plate models are streamed later)
        TerrainIndex? terrain = null;
        T($"reading terrain.tera ({t.BasePath}bgplate/terrain.tera)");
        try { terrain = TerrainLoader.ReadIndex(_src, t.BasePath, warnings); }
        catch (Exception ex) { warnings.Add($"terrain: {ex.Message}"); }
        if (terrain is null) warnings.Add("no bgplate/terrain.tera (normal for cities; collision supplies the surfaces)");

        // 2. Terrain collision chunks (tr*.pcb) via collision/list.pcb
        T($"terrain.tera: {(terrain is null ? "none" : terrain.PlateCount + " plates")}; reading collision/list.pcb");
        var chunks = ReadTerrainChunks(t, out var listBounds, warnings);
        T($"list.pcb: {chunks.Count} chunks; reading layouts");

        // 3. Placed object collision from layouts: resolve paths once, compute world AABBs cheaply.
        var layouts = ReadLayouts(t);
        _layoutIndex[t.Id] = new LayoutIndex(layouts.Exits, layouts.InstancePositions);
        warnings.AddRange(layouts.Warnings);
        Stage($"layouts read: {layouts.Collisions.Count} collision placements, {layouts.InstancePositions.Count} instances, {chunks.Count} list.pcb chunks, terrain plates {terrain?.PlateCount ?? 0}");
        var structureBoxes = new List<object>();
        var placements = new List<(CollisionPlacement Placement, IGrouping<string, CollisionPlacement> Group, string? Path, Rect2 Bounds)>();
        var missingPaths = new SortedSet<string>(StringComparer.Ordinal);
        var missingCollision = 0;
        T($"grouping/bounds pass over {layouts.Collisions.Count} collision placements");
        var grouped = 0;
        foreach (var group in layouts.Collisions.GroupBy(c => c.Path + "|" + MatKey(c.Transform)))
        {
            grouped++;
            if (Trace != null && grouped % 2000 == 0) T($"bounds pass: {grouped} placement groups, {_boundsCache.Count} cached .pcb bounds");
            var placement = group.First();
            var path = ResolvePlacedPath(placement.Path, t.BasePath);
            var bounds = new Rect2();
            if (path is null) { missingCollision++; missingPaths.Add(placement.Path); }
            else
            {
                if (!_boundsCache.TryGetValue(path, out var local))
                {
                    try
                    {
                        var bytes = _src.ReadBytes(path);
                        local = bytes != null && !PcbReader.IsList(bytes) ? PcbReader.ReadMeshBounds(bytes) : null;
                    }
                    catch (Exception ex) { warnings.Add($"{path}: {ex.Message}"); local = null; }
                    _boundsCache[path] = local;
                }
                if (local is { } lb) bounds = TransformBounds(lb, placement.Transform);
                else path = null;
                if (path is null) { missingCollision++; missingPaths.Add(placement.Path); }
            }
            placements.Add((placement, group, path, bounds));
        }
        T($"bounds pass done: {placements.Count} placement groups, {_boundsCache.Count} cached .pcb bounds; computing grid bounds");
        if (missingCollision > 0)
            warnings.Add($"{missingCollision} placed collision file(s) could not be read: " + string.Join(", ", missingPaths.Take(6)) + (missingPaths.Count > 6 ? ", ..." : ""));


        // 4. Grid bounds, anchored to the walkable core (terrain plates, else list.pcb chunks).
        Rect2 core = default;
        string coreSource = "";
        if (terrain is { PlateCount: > 0 })
        {
            var prects = new List<Rect2>();
            foreach (var pl in terrain.Plates)
            {
                var r = new Rect2();
                r.Include(pl.CenterX - terrain.PlateSize / 2f, pl.CenterZ - terrain.PlateSize / 2f, pl.CenterX + terrain.PlateSize / 2f, pl.CenterZ + terrain.PlateSize / 2f);
                prects.Add(r);
            }
            core = RobustUnion(prects, out var droppedPlates);
            if (core.Valid) coreSource = "terrain plates";
            if (droppedPlates > 0) warnings.Add($"{droppedPlates} terrain plate(s) far from the rest of the zone ignored for grid bounds");
        }
        if (!core.Valid)
        {
            // Union of the list.pcb chunk rectangles, ignoring chunks far from the median chunk centre.
            var crects = new List<Rect2>();
            foreach (var c in chunks)
                if (c.Bounds is { } cb && cb.Max.X >= cb.Min.X && cb.Max.Z >= cb.Min.Z) { var r = new Rect2(); r.Include(cb); crects.Add(r); }
            core = RobustUnion(crects, out var droppedChunks);
            if (core.Valid)
            {
                coreSource = "list.pcb chunk bounds";
                if (droppedChunks > 0) warnings.Add($"{droppedChunks} list.pcb chunk(s) far from the rest of the zone ignored for grid bounds");
            }
            else if (listBounds is { } lb && lb.Max.X > lb.Min.X && lb.Max.Z > lb.Min.Z) { core.Include(lb); coreSource = "list.pcb bounds"; }
        }

        Rect2 gridRect = default;
        if (core.Valid)
        {
            gridRect = core;
            // chunk geometry can stick out slightly past the nominal plate/list bounds
            foreach (var c in chunks)
            {
                if (c.Bounds is not { } cb) continue;
                var cr = new Rect2(); cr.Include(cb);
                if (cr.Intersects(core.Expanded(CoreMargin))) gridRect.Include(cr.ClippedTo(core.Expanded(CoreMargin)));
            }
            var limit = core.Expanded(CoreMargin);
            var ignored = 0;
            foreach (var p in placements)
            {
                if (!p.Bounds.Valid) continue;
                if (p.Bounds.Intersects(limit)) gridRect.Include(p.Bounds.ClippedTo(limit));
                else ignored++;
            }
            foreach (var pos in layouts.InstancePositions.Values)
            {
                var pr = new Rect2(); pr.Include(pos);
                if (pr.Intersects(limit)) gridRect.Include(pos);
            }
            if (ignored > 0)
                warnings.Add($"{ignored} placed collision mesh(es) lie more than {CoreMargin:0} yalms outside the {coreSource} {core} (skybox/background); they do not expand the grid");
        }
        else
        {
            // No terrain and no list.pcb: fall back to placed geometry + layout points, dropping far outliers
            // around the median placement centre, and clamp to the map's playable rectangle when available.
            var rects = placements.Where(p => p.Bounds.Valid).Select(p => p.Bounds).ToList();
            gridRect = RobustUnion(rects, out var droppedPlaced);
            if (droppedPlaced > 0) warnings.Add($"{droppedPlaced} placed collision mesh(es) far from the rest of the zone ignored for grid bounds");
            var limit0 = gridRect.Valid ? gridRect.Expanded(CoreMargin) : (Rect2?)null;
            foreach (var pos in layouts.InstancePositions.Values)
            {
                if (limit0 is { } l0) { var pr = new Rect2(); pr.Include(pos); if (!pr.Intersects(l0)) continue; }
                gridRect.Include(pos);
            }
            if (MapBounds(t) is { } mb && gridRect.Valid)
            {
                var mbe = mb.Expanded(CoreMargin);
                if ((gridRect.MaxX - gridRect.MinX) > (mbe.MaxX - mbe.MinX) || (gridRect.MaxZ - gridRect.MinZ) > (mbe.MaxZ - mbe.MinZ))
                {
                    var clipped = gridRect.ClippedTo(mbe);
                    if (clipped.MaxX > clipped.MinX && clipped.MaxZ > clipped.MinZ)
                    {
                        warnings.Add($"grid bounds {gridRect} clamped to map playable area {mbe}");
                        gridRect = clipped;
                    }
                }
            }
            if (gridRect.Valid) coreSource = "placed geometry";
        }

        if (gridRect.Valid)
            Stage($"bounds {(int)MathF.Ceiling(gridRect.MaxX) - (int)MathF.Floor(gridRect.MinX)}x{(int)MathF.Ceiling(gridRect.MaxZ) - (int)MathF.Floor(gridRect.MinZ)} ({placements.Count} placements, {chunks.Count} chunks, from {coreSource})");
        else Stage("bounds: no geometry found");

        HeightGrid? grid = null;
        float minX = gridRect.MinX, maxX = gridRect.MaxX, minZ = gridRect.MinZ, maxZ = gridRect.MaxZ;
        if (gridRect.Valid && maxX > minX && maxZ > minZ)
        {
            minX = MathF.Floor(minX); minZ = MathF.Floor(minZ);
            maxX = MathF.Ceiling(maxX); maxZ = MathF.Ceiling(maxZ);
            var width = (int)Math.Min(int.MaxValue, maxX - minX);
            var depth = (int)Math.Min(int.MaxValue, maxZ - minZ);
            if (width > MaxGridDimension || depth > MaxGridDimension || (long)width * depth > _opt.MaxCells)
            {
                warnings.Add($"grid {width}x{depth} exceeds the limit ({MaxGridDimension}x{MaxGridDimension}, --max-cells {_opt.MaxCells}); heightmap skipped");
            }
            else
            {
                T($"allocating grid {width}x{depth} x {_opt.Layers} layers");
                grid = new HeightGrid(minX, minZ, width, depth, _opt.Layers);

                // Pass A: calibrate winding (terrain plates face up), streaming and discarding each mesh.
                int tpos = 0, tneg = 0, cpos = 0, cneg = 0;
                if (terrain != null)
                    terrain.ForEachPlate(_src, warnings, (tris, water, shift) =>
                    {
                        var (p, n) = HeightGrid.WindingTally(tris, shift);
                        tpos += p; tneg += n;
                    }, includeWarnings: true);
                if (tpos + tneg == 0)
                {
                    foreach (var c in chunks)
                    {
                        var mesh = LoadChunk(c, warnings);
                        if (mesh is null) continue;
                        var (p, n) = HeightGrid.WindingTally(mesh);
                        cpos += p; cneg += n;
                    }
                }
                var (pos, neg) = tpos + tneg > 0 ? (tpos, tneg) : (cpos, cneg);
                if (pos + neg == 0)
                {
                    foreach (var p in placements)
                    {
                        if (p.Path is null) continue;
                        var mesh = LoadPcb(p.Path, SurfaceKind.Structure, warnings);
                        if (mesh is null) continue;
                        var (pp, nn) = HeightGrid.WindingTally(mesh, p.Placement.Transform);
                        pos += pp; neg += nn;
                    }
                }
                grid.UpSign = pos == neg ? 0 : pos > neg ? 1 : -1;
                Stage($"grid {grid.Width}x{grid.Depth} allocated, winding calibrated");

                // Pass B: rasterize, streaming each plate / chunk / placed mesh and discarding it right away.
                if (terrain != null)
                {
                    T($"rasterizing {terrain.PlateCount} terrain plates");
                    var plateWarnings = new List<string>();
                    terrain.ForEachPlate(_src, plateWarnings, (tris, water, shift) =>
                    {
                        grid.Rasterize(tris, shift, SurfaceKind.Terrain);
                        grid.Rasterize(water, shift, SurfaceKind.Water);
                    }, includeWarnings: false);
                }
                var ci = 0;
                var lastWs = WsMb();
                foreach (var c in chunks)
                {
                    ci++;
                    if (Trace != null && (ci % 100 == 1 || WsMb() - lastWs > 200))
                    {
                        lastWs = WsMb();
                        T($"terrain chunk {ci}/{chunks.Count}: {c.Path}, {grid.PooledHits} pooled lower hits");
                    }
                    var mesh = LoadChunk(c, warnings);
                    if (mesh is null) continue;
                    grid.Rasterize(mesh);
                }
                Stage($"terrain rasterized, {grid.PooledHits} pooled lower hits");
                var done = 0;
                var step = Math.Max(1, placements.Count / 10);
                lastWs = WsMb();
                T($"rasterizing {placements.Count} placed meshes");
                foreach (var p in placements)
                {
                    done++;
                    if (Trace != null && (done % 100 == 1 || WsMb() - lastWs > 200))
                    {
                        lastWs = WsMb();
                        T($"placed mesh {done}/{placements.Count}: {p.Path}, {grid.PooledHits} pooled lower hits, pcb cache {_pcbCache.Count} meshes/{_pcbCacheTriangles} tris");
                    }
                    if (done % step == 0 && placements.Count >= 2000)
                        Stage($"placed meshes {done}/{placements.Count}, {grid.PooledHits} pooled lower hits");
                    var placement = p.Placement;
                    var mesh = p.Path is null ? null : LoadPcb(p.Path, SurfaceKind.Structure, warnings);
                    if (mesh is null || mesh.Count == 0) continue;
                    // Transform on the fly: no per-placement copy of the world-space triangle list.
                    grid.Rasterize(mesh, placement.Transform, SurfaceKind.Structure);
                    var mn = new Vector3(float.PositiveInfinity);
                    var mx2 = new Vector3(float.NegativeInfinity);
                    foreach (var tr in mesh)
                    {
                        var w = tr.Transform(placement.Transform);
                        mn = Vector3.Min(mn, w.Min);
                        mx2 = Vector3.Max(mx2, w.Max);
                    }
                    structureBoxes.Add(new
                    {
                        collision = placement.Path,
                        source = placement.Source,
                        instances = p.Group.Select(g => g.InstanceId).Distinct().ToArray(),
                        position = R(placement.Transform.Translation),
                        min = R(mn),
                        max = R(mx2),
                        triangles = mesh.Count,
                    });
                }
                Stage($"placed meshes rasterized, {grid.PooledHits} pooled lower hits; resolving layers");
                T("resolving layers");
                grid.Resolve();
                Stage("layers resolved");
                grid.RelabelTerrainCollision();
            }
        }
        else
        {
            warnings.Add("no terrain, collision or layout geometry found; nothing to rasterize");
        }

        summary.HasTerrain = terrain is { PlateCount: > 0 };
        summary.HasCollision = chunks.Any(c => c.Path.Length > 0) || structureBoxes.Count > 0;

        // 5. Write heightmaps
        T($"writing files to {dir}");
        object? heightmapHeader = null;
        if (grid != null)
        {
            HeightmapCodec.WriteFloat32Gz(Path.Combine(dir, "heightmap.f32.gz"), grid.Heights.AsSpan(0, grid.Width * grid.Depth));
            HeightmapCodec.WriteGz(Path.Combine(dir, "surface.u8.gz"), grid.Kinds.AsSpan(0, grid.Width * grid.Depth));
            if (grid.Layers > 1)
            {
                HeightmapCodec.WriteFloat32Gz(Path.Combine(dir, "layers.f32.gz"), grid.Heights);
                HeightmapCodec.WriteGz(Path.Combine(dir, "layers-surface.u8.gz"), grid.Kinds);
            }
            HeightmapCodec.WriteGz(Path.Combine(dir, "layer-count.u8.gz"), grid.LayerCounts);
            var (filled, minY, maxY) = grid.Stats();
            heightmapHeader = new
            {
                format = "float32-le gzip",
                file = "heightmap.f32.gz",
                surfaceFile = "surface.u8.gz",
                layersFile = grid.Layers > 1 ? "layers.f32.gz" : null,
                layersSurfaceFile = grid.Layers > 1 ? "layers-surface.u8.gz" : null,
                layerCountFile = "layer-count.u8.gz",
                originX = grid.OriginX,
                originZ = grid.OriginZ,
                width = grid.Width,
                depth = grid.Depth,
                layers = grid.Layers,
                scaleYalmsPerCell = 1.0,
                samplePoint = "cell centre: x = originX + i + 0.5, z = originZ + j + 0.5",
                order = "row-major, index = j * width + i; layers stored one after another, layer 0 = highest walkable surface",
                voidSentinel = "NaN",
                surfaceMask = new Dictionary<string, int> { ["void"] = 0, ["terrain"] = 1, ["structure"] = 2, ["water"] = 3 },
                upSign = grid.UpSign,
                filledCells = filled,
                totalCells = grid.Width * grid.Depth,
            };
            HeightmapCodec.WriteJson(Path.Combine(dir, "heightmap.json"), heightmapHeader);
            summary.MinX = grid.OriginX; summary.MaxX = grid.OriginX + grid.Width;
            summary.MinZ = grid.OriginZ; summary.MaxZ = grid.OriginZ + grid.Depth;
            summary.MinY = float.IsNaN(minY) ? null : minY;
            summary.MaxY = float.IsNaN(maxY) ? null : maxY;
            summary.Width = grid.Width; summary.Depth = grid.Depth;
            if (filled == 0) { summary.Status = "empty"; warnings.Add("heightmap has no filled cells"); }
        }
        else summary.Status = "no-geometry";

        HeightmapCodec.WriteJson(Path.Combine(dir, "structures.json"), new
        {
            territoryId = t.Id,
            note = "Axis-aligned world-space bounds (yalms) of placed collision meshes from the zone layouts.",
            count = structureBoxes.Count,
            structures = structureBoxes,
        });

        // 6. Zone lines and stitching
        var exits = new List<object>();
        foreach (var ex in layouts.Exits)
        {
            var line = MakeZoneLine(t, ex, allById);
            ZoneLines.Add(line);
            exits.Add(new
            {
                instanceId = ex.InstanceId,
                position = R(ex.Position),
                triggerScale = R(ex.Scale),
                shape = ex.Shape,
                exitType = ex.ExitType,
                destTerritoryId = ex.DestTerritoryId,
                destInstanceId = ex.DestInstanceId,
                returnInstanceId = ex.ReturnInstanceId,
                destPosition = line.DestX is { } dx ? new[] { MathF.Round(dx, 3), MathF.Round(line.DestY ?? 0, 3), MathF.Round(line.DestZ ?? 0, 3) } : null,
                layer = ex.Layer,
            });
        }
        summary.ExitCount = layouts.Exits.Count;

        var meta = new
        {
            territoryId = t.Id,
            name = t.Name,
            bg = t.Bg,
            basePath = t.BasePath,
            intendedUse = t.IntendedUse,
            expansion = t.ExVersion,
            placeName = new { id = t.PlaceNameId, name = t.PlaceName },
            placeNameZone = new { id = t.PlaceNameZoneId, name = t.PlaceNameZone },
            placeNameRegion = new { id = t.PlaceNameRegionId, name = t.PlaceNameRegion },
            map = new { id = t.MapId, key = t.MapKey, sizeFactor = t.SizeFactor, offsetX = t.OffsetX, offsetY = t.OffsetY },
            coordinates = "FFXIV world yalms, Y up. 1 yalm = 1 Minecraft block.",
            terrain = new { present = summary.HasTerrain, plates = terrain?.PlatesLoaded ?? 0, plateSize = terrain?.PlateSize ?? 0 },
            collision = new { terrainChunks = chunks.Any(c => c.Path.Length > 0), placedMeshes = structureBoxes.Count },
            gridBoundsSource = coreSource,
            layoutFiles = layouts.FilesRead,
            aetherytes = layouts.Aetherytes.Select(a => new { instanceId = a.InstanceId, baseId = a.BaseId, position = R(a.Position) }),
            zoneLines = exits,
            popRanges = layouts.Pops.Select(p => new { instanceId = p.InstanceId, popType = p.PopType, position = R(p.Position) }),
            npcClusters = Cluster(layouts.EventNpcs.Select(n => n.Position).ToList(), 24f),
            eventNpcCount = layouts.EventNpcs.Count,
            heightmap = heightmapHeader,
            warnings,
        };
        HeightmapCodec.WriteJson(Path.Combine(dir, "meta.json"), meta);
        summary.Warnings = warnings;
        return summary;
    }

    /// <summary>
    /// Union of rectangles, dropping those whose centre is far from the median centre
    /// (more than max(1024, 8 * median absolute deviation + 256) yalms away on either axis).
    /// </summary>
    internal static Rect2 RobustUnion(List<Rect2> rects, out int dropped)
    {
        dropped = 0;
        Rect2 all = default;
        foreach (var r in rects) all.Include(r);
        if (rects.Count < 3) return all;
        var mx = Median(rects.Select(r => r.CenterX).ToList());
        var mz = Median(rects.Select(r => r.CenterZ).ToList());
        var dx = Median(rects.Select(r => MathF.Abs(r.CenterX - mx)).ToList());
        var dz = Median(rects.Select(r => MathF.Abs(r.CenterZ - mz)).ToList());
        var rx = MathF.Max(1024f, 8f * dx + 256f);
        var rz = MathF.Max(1024f, 8f * dz + 256f);
        Rect2 filtered = default;
        foreach (var r in rects)
        {
            if (MathF.Abs(r.CenterX - mx) <= rx && MathF.Abs(r.CenterZ - mz) <= rz) filtered.Include(r);
            else dropped++;
        }
        return filtered.Valid ? filtered : all;
    }

    private void Stage(string msg)
    {
        if (Progress is null) return;
        using var proc = System.Diagnostics.Process.GetCurrentProcess();
        Progress($"{msg}, memory {proc.WorkingSet64 / 1048576.0:0} MB");
    }

    private static float Median(List<float> v)
    {
        v.Sort();
        return v.Count == 0 ? 0 : v[v.Count / 2];
    }

    private static string MatKey(Matrix4x4 m) => string.Join(",", new[]
    {
        m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33, m.M41, m.M42, m.M43
    }.Select(v => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture)));

    internal static float[] R(Vector3 v) => new[] { MathF.Round(v.X, 3), MathF.Round(v.Y, 3), MathF.Round(v.Z, 3) };

    /// <summary>Greedy clustering of NPC positions on the XZ plane; clusters with >= 3 NPCs are treated as settlement/hub candidates.</summary>
    internal static List<object> Cluster(List<Vector3> pts, float radius)
    {
        var used = new bool[pts.Count];
        var result = new List<object>();
        for (var i = 0; i < pts.Count; i++)
        {
            if (used[i]) continue;
            var members = new List<int> { i };
            used[i] = true;
            for (var k = 0; k < members.Count; k++)
            {
                var p = pts[members[k]];
                for (var j = 0; j < pts.Count; j++)
                {
                    if (used[j]) continue;
                    var dx = pts[j].X - p.X; var dz = pts[j].Z - p.Z;
                    if (dx * dx + dz * dz <= radius * radius) { used[j] = true; members.Add(j); }
                }
            }
            if (members.Count < 3) continue;
            var c = Vector3.Zero;
            foreach (var m in members) c += pts[m];
            c /= members.Count;
            result.Add(new { position = R(c), npcCount = members.Count });
        }
        return result;
    }
}

/// <summary>Lightweight per-territory layout summary kept across zones.</summary>
internal sealed record LayoutIndex(List<ExitInfo> Exits, Dictionary<uint, Vector3> InstancePositions);

internal static class AdjacencyGraph
{
    public static object Build(IEnumerable<ZoneLineRecord> lines, IReadOnlySet<uint> exported)
    {
        var edges = lines
            .GroupBy(l => (l.FromTerritoryId, To: (uint)l.DestTerritoryId))
            .Select(g => new
            {
                from = g.Key.FromTerritoryId,
                to = g.Key.To,
                zoneLines = g.Count(),
                toExported = exported.Contains(g.Key.To),
            })
            .OrderBy(e => e.from).ThenBy(e => e.to)
            .ToList();
        return new
        {
            note = "Directed edges from ExitRange zone lines. 'to' is the destination TerritoryType id stored in the ExitRange.",
            edges,
        };
    }
}
