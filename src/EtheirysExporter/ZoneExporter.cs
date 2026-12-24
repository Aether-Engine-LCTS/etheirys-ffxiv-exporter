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

internal sealed class ZoneExporter
{
    private readonly IGameSource _src;
    private readonly LayoutReader? _layouts;
    private readonly Options _opt;
    private readonly Dictionary<uint, LayoutContents> _layoutCache = new();
    private readonly Dictionary<string, List<Tri>?> _pcbCache = new(StringComparer.OrdinalIgnoreCase);

    public List<ZoneLineRecord> ZoneLines { get; } = new();

    public ZoneExporter(IGameSource src, LayoutReader? layouts, Options opt)
    {
        _src = src;
        _layouts = layouts;
        _opt = opt;
    }

    private LayoutContents LayoutsFor(TerritoryInfo t)
    {
        if (_layoutCache.TryGetValue(t.Id, out var l)) return l;
        l = _layouts?.ReadZone(t.BasePath) ?? new LayoutContents();
        _layoutCache[t.Id] = l;
        return l;
    }

    private List<Tri>? LoadPcb(string path, SurfaceKind kind, List<string> warnings)
    {
        var key = kind + ":" + path;
        if (_pcbCache.TryGetValue(key, out var cached)) return cached;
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
        if (_pcbCache.Count > 4000) _pcbCache.Clear();
        _pcbCache[key] = tris;
        return tris;
    }

    public ZoneSummary Export(TerritoryInfo t, string outRoot, IReadOnlyDictionary<uint, TerritoryInfo> allById)
    {
        var warnings = new List<string>();
        var summary = new ZoneSummary
        {
            TerritoryId = t.Id, Folder = "zones/" + t.Folder, Name = t.Name, PlaceName = t.PlaceName,
        };
        var dir = Path.Combine(outRoot, "zones", t.Folder);
        Directory.CreateDirectory(dir);

        // 1. Terrain plates
        TerrainResult? terrain = null;
        try { terrain = TerrainLoader.Load(_src, t.BasePath, warnings); }
        catch (Exception ex) { warnings.Add($"terrain: {ex.Message}"); }
        if (terrain is null) warnings.Add("no bgplate/terrain.tera (normal for cities; collision supplies the surfaces)");

        // 2. Terrain collision chunks (tr*.pcb) via collision/list.pcb
        var terrainCollision = new List<Tri>();
        Bounds3? listBounds = null;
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
                    var chunk = LoadPcb(t.BasePath + "collision/" + e.FileName, SurfaceKind.TerrainCollision, warnings);
                    if (chunk is null) { warnings.Add($"{e.FileName}: listed in list.pcb but not found"); continue; }
                    terrainCollision.AddRange(chunk);
                }
            }
        }
        catch (Exception ex) { warnings.Add($"{listPath}: {ex.Message}"); }

        // 3. Placed object collision from layouts
        var layouts = LayoutsFor(t);
        warnings.AddRange(layouts.Warnings);
        var structures = new List<Tri>();
        var structureBoxes = new List<object>();
        var missingCollision = 0;
        foreach (var group in layouts.Collisions.GroupBy(c => c.Path + "|" + MatKey(c.Transform)))
        {
            var placement = group.First();
            var mesh = LoadPcb(placement.Path, SurfaceKind.Structure, warnings);
            if (mesh is null) { missingCollision++; continue; }
            var world = mesh.Select(tr => tr.Transform(placement.Transform, SurfaceKind.Structure)).ToList();
            if (world.Count == 0) continue;
            structures.AddRange(world);
            var mn = world.Select(w => w.Min).Aggregate(Vector3.Min);
            var mx = world.Select(w => w.Max).Aggregate(Vector3.Max);
            structureBoxes.Add(new
            {
                collision = placement.Path,
                source = placement.Source,
                instances = group.Select(g => g.InstanceId).Distinct().ToArray(),
                position = R(placement.Transform.Translation),
                min = R(mn),
                max = R(mx),
                triangles = world.Count,
            });
        }
        if (missingCollision > 0) warnings.Add($"{missingCollision} placed collision file(s) could not be read");

        summary.HasTerrain = terrain is { Plates: > 0 };
        summary.HasCollision = terrainCollision.Count > 0 || structures.Count > 0;

        // 4. Grid bounds: union of terrain plates, list.pcb bounds, collision geometry and layout points.
        float minX = float.PositiveInfinity, maxX = float.NegativeInfinity, minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
        void Include(float x, float z)
        {
            if (!float.IsFinite(x) || !float.IsFinite(z)) return;
            minX = MathF.Min(minX, x); maxX = MathF.Max(maxX, x);
            minZ = MathF.Min(minZ, z); maxZ = MathF.Max(maxZ, z);
        }
        if (terrain?.Bounds is { } tb) { Include(tb.Min.X, tb.Min.Z); Include(tb.Max.X, tb.Max.Z); }
        if (listBounds is { } lb && lb.Max.X > lb.Min.X) { Include(lb.Min.X, lb.Min.Z); Include(lb.Max.X, lb.Max.Z); }
        foreach (var tr in terrainCollision) { Include(tr.Min.X, tr.Min.Z); Include(tr.Max.X, tr.Max.Z); }
        foreach (var tr in structures) { Include(tr.Min.X, tr.Min.Z); Include(tr.Max.X, tr.Max.Z); }
        foreach (var p in layouts.InstancePositions.Values) Include(p.X, p.Z);

        HeightGrid? grid = null;
        if (float.IsFinite(minX) && maxX > minX && maxZ > minZ)
        {
            minX = MathF.Floor(minX); minZ = MathF.Floor(minZ);
            maxX = MathF.Ceiling(maxX); maxZ = MathF.Ceiling(maxZ);
            var width = (int)(maxX - minX);
            var depth = (int)(maxZ - minZ);
            if ((long)width * depth > _opt.MaxCells)
            {
                warnings.Add($"grid {width}x{depth} exceeds --max-cells {_opt.MaxCells}; heightmap skipped");
            }
            else
            {
                grid = new HeightGrid(minX, minZ, width, depth, _opt.Layers);
                var terrainTris = terrain?.Triangles ?? new List<Tri>();
                var (pos, neg) = HeightGrid.WindingTally(terrainTris.Count > 0 ? terrainTris : terrainCollision.Count > 0 ? terrainCollision : structures);
                grid.UpSign = pos == neg ? 0 : pos > neg ? 1 : -1;

                grid.Rasterize(terrainTris);
                if (terrain != null) grid.Rasterize(terrain.Water);
                grid.Rasterize(terrainCollision);
                grid.Rasterize(structures);
                grid.Resolve();
                grid.RelabelTerrainCollision();
            }
        }
        else
        {
            warnings.Add("no terrain, collision or layout geometry found; nothing to rasterize");
        }

        // 5. Write heightmaps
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
            Vector3? dest = null;
            if (ex.DestTerritoryId != 0 && allById.TryGetValue(ex.DestTerritoryId, out var dt))
            {
                var dl = LayoutsFor(dt);
                if (dl.InstancePositions.TryGetValue(ex.DestInstanceId, out var dp)) dest = dp;
            }
            ZoneLines.Add(new ZoneLineRecord(t.Id, ex.InstanceId, ex.Position.X, ex.Position.Y, ex.Position.Z,
                ex.DestTerritoryId, ex.DestInstanceId, dest?.X, dest?.Y, dest?.Z, ex.ExitType));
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
                destPosition = dest is { } d ? R(d) : null,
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
            terrain = new { present = summary.HasTerrain, plates = terrain?.Plates ?? 0, plateSize = terrain?.PlateSize ?? 0 },
            collision = new { terrainChunks = terrainCollision.Count > 0, placedMeshes = structureBoxes.Count },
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
