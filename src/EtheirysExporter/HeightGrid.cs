using System.Numerics;

namespace EtheirysExporter;

/// <summary>
/// A 1-yalm-per-cell elevation grid. Cell (i, j) is sampled at the cell centre
/// (OriginX + i + 0.5, OriginZ + j + 0.5), i.e. the centre of Minecraft block (i, j) when
/// 1 block = 1 yalm and the zone is offset so that OriginX/OriginZ land on block corners.
/// Heights are stored top-down: Layer 0 is the highest walkable (upward-facing) surface.
///
/// Memory layout (flat primitive arrays, no per-cell heap objects):
///  - every cell keeps its highest hit so far in <c>_topY/_topKind/_topFacing</c>;
///  - lower hits (cells crossed by more than one surface: bridges, overhangs, duplicate
///    terrain/collision copies) go into a compact pool chained per cell. Hits of the same facing
///    within the merge tolerance are merged on insert, and each cell keeps at most
///    max(Layers * 4, 16) lower hits (the highest ones), so dense multi-storey city collision
///    (many overlapping floors, walls, boxes) cannot grow the pool without bound.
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

    // inline highest hit per cell
    private readonly float[] _topY;
    private readonly byte[] _topKind;
    private readonly sbyte[] _topFacing; // sbyte.MinValue = cell has no hit yet
    private const sbyte Empty = sbyte.MinValue;

    // pool of lower hits: parallel arrays + per-cell singly linked chains (descending insertion order irrelevant)
    private float[] _poolY = Array.Empty<float>();
    private byte[] _poolKind = Array.Empty<byte>();
    private sbyte[] _poolFacing = Array.Empty<sbyte>();
    private int[] _poolNext = Array.Empty<int>();
    private int _poolCount;
    private int[]? _chainHead; // allocated lazily on the first lower hit; -1 = none

    /// <summary>+1 / -1: which geometric normal Y sign means "faces up" for this data; 0 = keep both sides.</summary>
    public int UpSign { get; set; }

    /// <summary>Number of lower hits stored in the sparse pool (diagnostics).</summary>
    public int PooledHits => _poolCount;

    public HeightGrid(float originX, float originZ, int width, int depth, int layers = 2)
    {
        if (width <= 0 || depth <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        OriginX = originX;
        OriginZ = originZ;
        Width = width;
        Depth = depth;
        Layers = Math.Max(1, layers);
        var cells = checked(width * depth);
        Heights = new float[checked(Layers * cells)];
        Kinds = new byte[Layers * cells];
        Array.Fill(Heights, Void);
        LayerCounts = new byte[cells];
        _topY = new float[cells];
        _topKind = new byte[cells];
        _topFacing = new sbyte[cells];
        Array.Fill(_topFacing, Empty);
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

    /// <summary>Rasterizes triangles, optionally transformed into world space first.</summary>
    public void Rasterize(IEnumerable<Tri> tris, Matrix4x4 transform, SurfaceKind? kind = null)
    {
        foreach (var t in tris) RasterizeTriangle(t.Transform(transform, kind));
    }

    /// <summary>Maximum lower hits stored per cell; the lowest excess hits are evicted.</summary>
    private int LowerHitCap => Math.Max(Layers * 4, 16);

    private int _poolFree = -1; // free list of released pool slots (linked through _poolNext)
    private int _lowerCap;

    private void Record(int cell, float y, byte kind, sbyte facing)
    {
        // Downward-facing surfaces (ceilings, undersides) are dropped by Resolve when the up direction is
        // known, so they are never stored; they would otherwise use up the per-cell cap and pool memory.
        if (IsDown(facing)) return;
        var tf = _topFacing[cell];
        if (tf == Empty)
        {
            _topY[cell] = y; _topKind[cell] = kind; _topFacing[cell] = facing;
            return;
        }
        if (y > _topY[cell])
        {
            // new highest hit: demote the previous top into the pool
            float oy = _topY[cell]; byte ok = _topKind[cell];
            _topY[cell] = y; _topKind[cell] = kind; _topFacing[cell] = facing;
            PushLower(cell, oy, ok, tf);
            return;
        }
        // Exact duplicate of the top (same height and facing): keep the higher-priority label.
        if (y == _topY[cell] && facing == tf)
        {
            if (Priority(kind) > Priority(_topKind[cell])) _topKind[cell] = kind;
            return;
        }
        PushLower(cell, y, kind, facing);
    }

    /// <summary>
    /// Stores a lower hit. Exact duplicates (identical height and facing) are merged on insert, keeping the
    /// higher-priority kind, and each cell keeps at most <see cref="LowerHitCap"/> lower hits: when the cap is
    /// exceeded the lowest stored lower hit is evicted. Only exactly identical hits are merged early, because
    /// Resolve groups hits by distance to the highest hit of each group, which later, higher hits can change;
    /// identical hits always end up in the same group, so merging them never changes the result.
    /// </summary>
    private void PushLower(int cell, float y, byte kind, sbyte facing)
    {
        _chainHead ??= CreateHead();
        if (_lowerCap == 0) _lowerCap = LowerHitCap;
        var count = 0;
        var lowest = -1;
        for (var k = _chainHead[cell]; k >= 0; k = _poolNext[k])
        {
            count++;
            if (_poolY[k] == y && _poolFacing[k] == facing)
            {
                if (Priority(kind) > Priority(_poolKind[k])) _poolKind[k] = kind;
                return;
            }
            if (lowest < 0 || _poolY[k] < _poolY[lowest] || (_poolY[k] == _poolY[lowest] && IsDown(facing: _poolFacing[k]) && !IsDown(_poolFacing[lowest])))
                lowest = k;
        }
        if (count >= _lowerCap)
        {
            // Full: keep the highest hits. Evict the lowest stored hit unless the new hit is lower still.
            var lowestY = _poolY[lowest];
            // Drop the new hit if it is below the lowest stored hit, or ties it without being more useful
            // (a walkable hit replaces a downward-facing one at the same height).
            if (y < lowestY || (y == lowestY && (IsDown(facing) || !IsDown(_poolFacing[lowest])))) return;
            _poolY[lowest] = y; _poolKind[lowest] = kind; _poolFacing[lowest] = facing;
            return;
        }
        int slot = AllocSlot();
        _poolY[slot] = y; _poolKind[slot] = kind; _poolFacing[slot] = facing;
        _poolNext[slot] = _chainHead[cell];
        _chainHead[cell] = slot;
    }

    /// <summary>True if this facing is a downward-facing surface that Resolve would drop.</summary>
    private bool IsDown(sbyte facing) => UpSign != 0 && facing != 0 && facing != UpSign;

    private int AllocSlot()
    {
        if (_poolFree >= 0)
        {
            var slot = _poolFree;
            _poolFree = _poolNext[slot];
            return slot;
        }
        if (_poolCount == _poolY.Length)
        {
            var n = _poolY.Length == 0 ? 1024 : checked(_poolY.Length * 2);
            Array.Resize(ref _poolY, n);
            Array.Resize(ref _poolKind, n);
            Array.Resize(ref _poolFacing, n);
            Array.Resize(ref _poolNext, n);
        }
        return _poolCount++;
    }

    private int[] CreateHead()
    {
        var h = new int[Width * Depth];
        Array.Fill(h, -1);
        return h;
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
        if (i0 > i1 || j0 > j1) return;

        // Y component of (B-A) x (C-A); its sign tells which way the face points.
        var ny = (t.B.Z - t.A.Z) * (t.C.X - t.A.X) - (t.B.X - t.A.X) * (t.C.Z - t.A.Z);
        var facing = (sbyte)(ny > 0 ? 1 : ny < 0 ? -1 : 0);
        var kind = (byte)t.Kind;

        const float eps = -1e-5f;
        for (var j = j0; j <= j1; j++)
        {
            var pz = CellCenterZ(j);
            var row = j * Width;
            for (var i = i0; i <= i1; i++)
            {
                var px = CellCenterX(i);
                var w0 = ((bz - cz) * (px - cx) + (cx - bx) * (pz - cz)) / denom;
                var w1 = ((cz - az) * (px - cx) + (ax - cx) * (pz - cz)) / denom;
                var w2 = 1f - w0 - w1;
                if (w0 < eps || w1 < eps || w2 < eps) continue;
                var y = w0 * t.A.Y + w1 * t.B.Y + w2 * t.C.Y;
                if (!float.IsFinite(y)) continue;
                Record(row + i, y, kind, facing);
            }
        }
    }

    /// <summary>
    /// Counts geometric normal signs weighted by triangle area is not needed; this tallies triangles whose
    /// face normal points to +Y vs -Y, so terrain plates (which face up) can calibrate winding.
    /// </summary>
    public static (int positive, int negative) WindingTally(IEnumerable<Tri> tris) => WindingTally(tris, Matrix4x4.Identity);

    public static (int positive, int negative) WindingTally(IEnumerable<Tri> tris, Matrix4x4 transform)
    {
        int pos = 0, neg = 0;
        var identity = transform.IsIdentity;
        foreach (var t0 in tris)
        {
            var t = identity ? t0 : t0.Transform(transform);
            var ny = (t.B.Z - t.A.Z) * (t.C.X - t.A.X) - (t.B.X - t.A.X) * (t.C.Z - t.A.Z);
            if (ny > 1e-9f) pos++;
            else if (ny < -1e-9f) neg++;
        }
        return (pos, neg);
    }

    /// <summary>
    /// Resolves recorded hits into layers.
    /// Upward-facing vs downward-facing cannot be told from a single vertical sample, so hits are
    /// treated as surfaces and merged when within <paramref name="mergeTolerance"/> yalms
    /// (duplicate terrain/collision copies of the same ground). Layers are ordered highest first,
    /// which gives the "highest walkable" surface in layer 0 and the surface beneath an overhang
    /// or bridge in lower layers.
    /// </summary>
    public void Resolve(float mergeTolerance = 0.05f)
    {
        var cells = Width * Depth;
        // scratch buffers reused for every cell (sorted descending by Y)
        var ys = new float[16];
        var kinds = new byte[16];
        var facings = new sbyte[16];
        var dys = new float[16];
        var dkinds = new byte[16];

        for (var cell = 0; cell < cells; cell++)
        {
            if (_topFacing[cell] == Empty) continue;
            var n = 0;
            Add(ref ys, ref kinds, ref facings, ref n, _topY[cell], _topKind[cell], _topFacing[cell]);
            if (_chainHead != null)
                for (var k = _chainHead[cell]; k >= 0; k = _poolNext[k])
                    Add(ref ys, ref kinds, ref facings, ref n, _poolY[k], _poolKind[k], _poolFacing[k]);

            // insertion sort, descending Y (lists are tiny)
            for (var a = 1; a < n; a++)
            {
                float y = ys[a]; byte kd = kinds[a]; sbyte f = facings[a];
                var b = a - 1;
                while (b >= 0 && ys[b] < y) { ys[b + 1] = ys[b]; kinds[b + 1] = kinds[b]; facings[b + 1] = facings[b]; b--; }
                ys[b + 1] = y; kinds[b + 1] = kd; facings[b + 1] = f;
            }

            var m = 0;
            for (var a = 0; a < n; a++)
            {
                // Drop downward-facing surfaces (ceilings, undersides of bridges/arches) so the
                // stored layers are walkable tops only.
                if (UpSign != 0 && facings[a] != 0 && facings[a] != UpSign) continue;
                if (m > 0 && MathF.Abs(dys[m - 1] - ys[a]) <= mergeTolerance)
                {
                    // Prefer placed-structure / terrain-plate labels over terrain collision copies.
                    if (Priority(kinds[a]) > Priority(dkinds[m - 1])) dkinds[m - 1] = kinds[a];
                    continue;
                }
                if (m == dys.Length) { Array.Resize(ref dys, m * 2); Array.Resize(ref dkinds, m * 2); }
                dys[m] = ys[a]; dkinds[m] = kinds[a]; m++;
            }
            if (m == 0) continue;

            LayerCounts[cell] = (byte)Math.Min(255, m);
            var j = cell / Width;
            var i = cell % Width;
            for (var l = 0; l < Layers && l < m; l++)
            {
                var idx = Index(l, i, j);
                Heights[idx] = dys[l];
                Kinds[idx] = dkinds[l];
            }
        }

        // release rasterization scratch
        _poolY = Array.Empty<float>();
        _poolKind = Array.Empty<byte>();
        _poolFacing = Array.Empty<sbyte>();
        _poolNext = Array.Empty<int>();
        _chainHead = null;
        _poolCount = 0;
        _poolFree = -1;
    }

    private static void Add(ref float[] ys, ref byte[] kinds, ref sbyte[] facings, ref int n, float y, byte kind, sbyte facing)
    {
        if (n == ys.Length)
        {
            Array.Resize(ref ys, n * 2);
            Array.Resize(ref kinds, n * 2);
            Array.Resize(ref facings, n * 2);
        }
        ys[n] = y; kinds[n] = kind; facings[n] = facing; n++;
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
