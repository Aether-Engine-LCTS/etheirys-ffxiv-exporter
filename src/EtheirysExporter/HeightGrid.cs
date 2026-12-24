using System.Numerics;

namespace EtheirysExporter;

/// <summary>
/// A 1-yalm-per-cell elevation grid. Cell (i, j) is sampled at the cell centre
/// (OriginX + i + 0.5, OriginZ + j + 0.5), i.e. the centre of Minecraft block (i, j) when
/// 1 block = 1 yalm and the zone is offset so that OriginX/OriginZ land on block corners.
/// Heights are stored top-down: Layer 0 is the highest walkable (upward-facing) surface.
/// </summary>
internal sealed class HeightGrid
{
    public const float Void = float.NaN;

    public float OriginX { get; }
    public float OriginZ { get; }
    public int Width { get; }
    public int Depth { get; }
    public int Layers { get; }

    /// <summary>Index: ((layer * Depth) + j) * Width + i. NaN = no surface.</summary>
    public float[] Heights { get; }
    public byte[] Kinds { get; }
    /// <summary>Number of distinct walkable surfaces found in the cell (before capping at Layers).</summary>
    public byte[] LayerCounts { get; }

    // scratch: all hits per cell during rasterization
    private readonly List<Hit>?[] _hits;

    private readonly record struct Hit(float Y, byte Kind, sbyte Facing);

    /// <summary>+1 / -1: which geometric normal Y sign means "faces up" for this data; 0 = keep both sides.</summary>
    public int UpSign { get; set; }

    public HeightGrid(float originX, float originZ, int width, int depth, int layers = 2)
    {
        if (width <= 0 || depth <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        OriginX = originX;
        OriginZ = originZ;
        Width = width;
        Depth = depth;
        Layers = Math.Max(1, layers);
        Heights = new float[Layers * width * depth];
        Kinds = new byte[Layers * width * depth];
        Array.Fill(Heights, Void);
        LayerCounts = new byte[width * depth];
        _hits = new List<Hit>?[width * depth];
    }

    public int Index(int layer, int i, int j) => (layer * Depth + j) * Width + i;

    public float CellCenterX(int i) => OriginX + i + 0.5f;
    public float CellCenterZ(int j) => OriginZ + j + 0.5f;

    public float GetHeight(int i, int j, int layer = 0) => Heights[Index(layer, i, j)];

    /// <summary>Rasterizes triangles, recording every surface intersection at each covered cell centre.</summary>
    public void Rasterize(IEnumerable<Tri> tris)
    {
        foreach (var t in tris) RasterizeTriangle(t);
    }

    private void RasterizeTriangle(in Tri t)
    {
        // Skip non-finite triangles defensively.
        if (!IsFinite(t.A) || !IsFinite(t.B) || !IsFinite(t.C)) return;

        float ax = t.A.X, az = t.A.Z, bx = t.B.X, bz = t.B.Z, cx = t.C.X, cz = t.C.Z;
        var denom = (bz - cz) * (ax - cx) + (cx - bx) * (az - cz);
        if (MathF.Abs(denom) < 1e-9f) return; // vertical or degenerate in XZ: a wall, not a floor

        var minX = MathF.Min(ax, MathF.Min(bx, cx));
        var maxX = MathF.Max(ax, MathF.Max(bx, cx));
        var minZ = MathF.Min(az, MathF.Min(bz, cz));
        var maxZ = MathF.Max(az, MathF.Max(bz, cz));

        var i0 = Math.Max(0, (int)MathF.Floor(minX - OriginX - 0.5f));
        var i1 = Math.Min(Width - 1, (int)MathF.Ceiling(maxX - OriginX - 0.5f));
        var j0 = Math.Max(0, (int)MathF.Floor(minZ - OriginZ - 0.5f));
        var j1 = Math.Min(Depth - 1, (int)MathF.Ceiling(maxZ - OriginZ - 0.5f));

        const float eps = -1e-5f;
        for (var j = j0; j <= j1; j++)
        {
            var pz = CellCenterZ(j);
            for (var i = i0; i <= i1; i++)
            {
                var px = CellCenterX(i);
                var w0 = ((bz - cz) * (px - cx) + (cx - bx) * (pz - cz)) / denom;
                var w1 = ((cz - az) * (px - cx) + (ax - cx) * (pz - cz)) / denom;
                var w2 = 1f - w0 - w1;
                if (w0 < eps || w1 < eps || w2 < eps) continue;
                var y = w0 * t.A.Y + w1 * t.B.Y + w2 * t.C.Y;
                if (!float.IsFinite(y)) continue;
                // Y component of (B-A) x (C-A); its sign tells which way the face points.
                var ny = (t.B.Z - t.A.Z) * (t.C.X - t.A.X) - (t.B.X - t.A.X) * (t.C.Z - t.A.Z);
                var facing = (sbyte)(ny > 0 ? 1 : ny < 0 ? -1 : 0);
                var cell = j * Width + i;
                (_hits[cell] ??= new List<Hit>(4)).Add(new Hit(y, (byte)t.Kind, facing));
            }
        }
    }

    /// <summary>
    /// Resolves recorded hits into layers.
    /// Upward-facing vs downward-facing cannot be told from a single vertical sample, so hits are
    /// treated as surfaces and merged when within <paramref name="mergeTolerance"/> yalms
    /// (duplicate terrain/collision copies of the same ground). Layers are ordered highest first,
    /// which gives the "highest walkable" surface in layer 0 and the surface beneath an overhang
    /// or bridge in lower layers.
    /// </summary>
    /// <summary>
    /// Counts geometric normal signs weighted by triangle area is not needed; this tallies triangles whose
    /// face normal points to +Y vs -Y, so terrain plates (which face up) can calibrate winding.
    /// </summary>
    public static (int positive, int negative) WindingTally(IEnumerable<Tri> tris)
    {
        int pos = 0, neg = 0;
        foreach (var t in tris)
        {
            var ny = (t.B.Z - t.A.Z) * (t.C.X - t.A.X) - (t.B.X - t.A.X) * (t.C.Z - t.A.Z);
            if (ny > 1e-9f) pos++;
            else if (ny < -1e-9f) neg++;
        }
        return (pos, neg);
    }

    public void Resolve(float mergeTolerance = 0.05f)
    {
        for (var cell = 0; cell < _hits.Length; cell++)
        {
            var hits = _hits[cell];
            if (hits is null || hits.Count == 0) continue;
            if (UpSign != 0)
            {
                // Drop downward-facing surfaces (ceilings, undersides of bridges/arches) so the
                // stored layers are walkable tops only.
                hits.RemoveAll(h => h.Facing != 0 && h.Facing != UpSign);
                if (hits.Count == 0) { _hits[cell] = null; continue; }
            }
            hits.Sort((p, q) => q.Y.CompareTo(p.Y));

            var distinct = new List<Hit>();
            foreach (var h in hits)
            {
                if (distinct.Count > 0 && MathF.Abs(distinct[^1].Y - h.Y) <= mergeTolerance)
                {
                    // Prefer placed-structure / terrain-plate labels over terrain collision copies.
                    var prev = distinct[^1];
                    if (Priority(h.Kind) > Priority(prev.Kind)) distinct[^1] = prev with { Kind = h.Kind };
                    continue;
                }
                distinct.Add(h);
            }

            LayerCounts[cell] = (byte)Math.Min(255, distinct.Count);
            var j = cell / Width;
            var i = cell % Width;
            for (var l = 0; l < Layers && l < distinct.Count; l++)
            {
                var idx = Index(l, i, j);
                Heights[idx] = distinct[l].Y;
                Kinds[idx] = distinct[l].Kind;
            }
            _hits[cell] = null;
        }
    }

    private static int Priority(byte kind) => kind switch
    {
        (byte)SurfaceKind.Structure => 3,
        (byte)SurfaceKind.Terrain => 2,
        (byte)SurfaceKind.Water => 2,
        (byte)SurfaceKind.TerrainCollision => 1,
        _ => 0,
    };

    /// <summary>
    /// Terrain collision (tr*.pcb) duplicates the terrain plates and also carries placed-object
    /// collision in some zones. Where the top surface came from terrain collision and a terrain
    /// plate exists at that cell, relabel it as terrain.
    /// </summary>
    public void RelabelTerrainCollision()
    {
        for (var cell = 0; cell < Width * Depth; cell++)
        {
            var i = cell % Width;
            var j = cell / Width;
            for (var l = 0; l < Layers; l++)
            {
                var idx = Index(l, i, j);
                if (Kinds[idx] == (byte)SurfaceKind.TerrainCollision) Kinds[idx] = (byte)SurfaceKind.Terrain;
            }
        }
    }

    public (int filled, float minY, float maxY) Stats()
    {
        int filled = 0;
        float min = float.PositiveInfinity, max = float.NegativeInfinity;
        for (var cell = 0; cell < Width * Depth; cell++)
        {
            var h = Heights[cell];
            if (float.IsNaN(h)) continue;
            filled++;
            min = MathF.Min(min, h);
            max = MathF.Max(max, h);
        }
        return (filled, filled == 0 ? float.NaN : min, filled == 0 ? float.NaN : max);
    }

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
