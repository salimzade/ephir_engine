using System.Numerics;
using Ephir.Physics;

namespace Ephir.Scenes.Navigation;

public sealed partial class NavMesh
{
    /// <summary>A floor in one column of cells: its height, walking cost (0: blocked) and the polygon it belongs to.</summary>
    struct Span
    {
        public float Y, Cost;
        public int Poly; // -1: none (blocked, cut out, or not built yet)
        public bool Carved;

        public readonly bool Walkable => Cost > 0 && !Carved;
    }

    /// <summary>A square block of columns that is scanned, cut and turned into polygons on its own.</summary>
    sealed class Tile(int x0, int z0, int w, int d)
    {
        public readonly int X0 = x0, Z0 = z0, W = w, D = d;
        public int[] First = new int[w * d + 1]; // the spans of column i are First[i] .. First[i + 1]
        public Span[] Spans = [];
        public readonly List<int> Polys = [];
    }

    /// <summary>A walkable rectangle of cells on one floor (X1, Z1 exclusive), and its ways to other polygons.</summary>
    sealed class Poly
    {
        public int Id, Tile, X0, Z0, X1, Z1, Component;
        public float Cost, MinY, MaxY;
        public readonly List<Edge> Edges = []; // portals to the polygons next to it
        public readonly List<Edge> Links = []; // off-mesh links that start here
    }

    /// <summary>A portal (A–B, the shared side) or an off-mesh link (from A to B).</summary>
    struct Edge
    {
        public int To;
        public Vector3 A, B;
        public NavLink? Link;
        public float Cost; // links only: length × cost scale
    }

    static readonly int[] DX = [1, -1, 0, 0], DZ = [0, 0, 1, -1];

    int _cellsX, _cellsZ, _tilesX, _tilesZ, _tileCells;
    float _cell;
    Vector3 _origin;
    Tile[] _tiles = [];
    readonly List<Poly?> _polys = [];
    readonly Stack<int> _freePolys = new();
    int _polyCount;
    float _minCost = 1f;

    int SettingsHash() => HashCode.Combine(Origin, Size, CellSize, TileSize,
        HashCode.Combine(AgentRadius, AgentHeight, StepHeight, MaxSlope, LayerMask));

    Tile TileAt(int cx, int cz) => _tiles[cz / _tileCells * _tilesX + cx / _tileCells];

    /// <summary>The spans of column (cx, cz): indices into the tile's array.</summary>
    (Tile Tile, int First, int End) Column(int cx, int cz)
    {
        var t = TileAt(cx, cz);
        int i = (cz - t.Z0) * t.W + (cx - t.X0);
        return (t, t.First[i], t.First[i + 1]);
    }

    bool InBounds(int cx, int cz) => cx >= 0 && cz >= 0 && cx < _cellsX && cz < _cellsZ;

    /// <summary>The walkable span next to a floor at height <paramref name="y"/>, one step away in direction <paramref name="dir"/>, within StepHeight.</summary>
    bool Neighbor(int cx, int cz, float y, int dir, out Tile tile, out int span)
    {
        int nx = cx + DX[dir], nz = cz + DZ[dir];
        tile = null!;
        span = -1;
        if (!InBounds(nx, nz)) return false;
        var (t, first, end) = Column(nx, nz);
        float best = StepHeight + 1e-4f;
        for (int k = first; k < end; k++)
        {
            ref var s = ref t.Spans[k];
            if (!s.Walkable) continue;
            float d = MathF.Abs(s.Y - y);
            if (d <= best) (best, span) = (d, k);
        }
        tile = t;
        return span >= 0;
    }

    Vector3 CellCenter(int cx, int cz, float y) => new(_origin.X + (cx + 0.5f) * _cell, y, _origin.Z + (cz + 0.5f) * _cell);

    // ---------------------------------------------------------------- full build

    /// <summary>Scans the colliders and makes the polygons now. Queries build on demand; call this after big changes.</summary>
    public void Build()
    {
        _dirty = _lookForChanges = false;
        _builtSettings = SettingsHash();
        NavSources.Collect(Scene, _builtFrom, skipObstacles: true);
        _origin = Origin;
        _cell = MathF.Max(0.05f, CellSize);
        _tileCells = Math.Clamp(TileSize, 8, 256);
        _cellsX = Math.Clamp((int)MathF.Ceiling(Size.X / _cell), 1, MaxCells);
        _cellsZ = Math.Clamp((int)MathF.Ceiling(Size.Z / _cell), 1, MaxCells);
        _tilesX = (_cellsX + _tileCells - 1) / _tileCells;
        _tilesZ = (_cellsZ + _tileCells - 1) / _tileCells;
        _tiles = new Tile[_tilesX * _tilesZ];
        for (int tz = 0; tz < _tilesZ; tz++)
        for (int tx = 0; tx < _tilesX; tx++)
        {
            int x0 = tx * _tileCells, z0 = tz * _tileCells;
            _tiles[tz * _tilesX + tx] = new Tile(x0, z0, Math.Min(_tileCells, _cellsX - x0), Math.Min(_tileCells, _cellsZ - z0));
        }
        _polys.Clear();
        _freePolys.Clear();
        _polyCount = 0;
        _carved.Clear();
        var all = Enumerable.Range(0, _tiles.Length).ToHashSet();
        CollectCarvers(_carvers);
        foreach (var o in _carvers) _carved[o.Obstacle] = o.Footprint;
        Rebuild(all, all);
        _built = true;
    }

    /// <summary>Scans (<paramref name="scan"/>) and redraws (<paramref name="redraw"/>) tiles, then joins them up again.</summary>
    void Rebuild(HashSet<int> scan, HashSet<int> redraw)
    {
        if (scan.Count > 0)
        {
            var areas = Scene.ComponentsOf<NavArea>().Where(a => a.IsActive).ToList();
            using var batch = Scene.Physics.BeginQueries();
            foreach (int t in scan) ScanTile(_tiles[t], areas);
            TilesScanned += scan.Count;
        }
        redraw.UnionWith(scan);
        foreach (int t in redraw)
        {
            Carve(_tiles[t]);
            MakePolys(t);
        }
        // Portals across tile borders: the polygons of the neighbors need joining too.
        var join = new HashSet<int>(redraw);
        foreach (int t in redraw)
        {
            int tx = t % _tilesX, tz = t / _tilesX;
            if (tx > 0) join.Add(t - 1);
            if (tx < _tilesX - 1) join.Add(t + 1);
            if (tz > 0) join.Add(t - _tilesX);
            if (tz < _tilesZ - 1) join.Add(t + _tilesX);
        }
        foreach (int t in join)
        foreach (int p in _tiles[t].Polys)
            MakePortals(_polys[p]!);
        _minCost = 1f;
        foreach (var p in _polys)
            if (p is not null && p.Cost < _minCost) _minCost = p.Cost;
        ConnectLinks();
        BuildCount++;
    }

    // ---------------------------------------------------------------- scanning

    /// <summary>Finds every floor in the tile's columns with rays down from the top of the volume, storey by storey.</summary>
    void ScanTile(Tile t, List<NavArea> areas)
    {
        var physics = Scene.Physics;
        float minUp = MathF.Cos(MaxSlope * MathF.PI / 180f);
        // The clearance box starts above step height (anything lower can be stepped over) and is a hair narrower than
        // the agent, so a wall that only touches the cell's edge doesn't block it.
        float lift = MathF.Max(0.05f, StepHeight) + 0.02f;
        float width = MathF.Max(0.02f, AgentRadius * 2 - 0.04f);
        var boxSize = new Vector3(width, MathF.Max(0.05f, AgentHeight - lift), width);
        float top = _origin.Y + Size.Y;
        var spans = new List<Span>(t.W * t.D);
        for (int lz = 0; lz < t.D; lz++)
        for (int lx = 0; lx < t.W; lx++)
        {
            t.First[lz * t.W + lx] = spans.Count;
            var p = CellCenter(t.X0 + lx, t.Z0 + lz, top);
            float last = float.MaxValue;
            foreach (var hit in physics.RaycastAll(p, -Vector3.UnitY, Size.Y + 0.05f, LayerMask))
            {
                if (hit.Rigidbody is not null || !NavSources.Counts(hit.Collider, skipObstacles: true)) continue;
                float y = hit.Point.Y;
                if (last - y < 0.05f) continue; // the same floor from two colliders
                last = y;
                if (hit.Normal.Y < minUp) continue; // a wall or a steep roof

                var center = new Vector3(p.X, y + lift + boxSize.Y * 0.5f, p.Z);
                bool blocked = false;
                foreach (var c in physics.OverlapBox(center, boxSize, null, LayerMask, includeTriggers: false))
                    if (NavSources.Counts(c, skipObstacles: true)) { blocked = true; break; }
                if (blocked) continue;

                float cost = 1f;
                bool inArea = false;
                var floor = new Vector3(p.X, y, p.Z);
                foreach (var area in areas)
                {
                    if (!area.Contains(floor)) continue;
                    if (area.Blocked) { cost = 0; break; }
                    cost = inArea ? MathF.Max(cost, area.ClampedCost) : area.ClampedCost; // overlapping areas: the dearest wins
                    inArea = true;
                }
                if (cost > 0) spans.Add(new Span { Y = y, Cost = cost, Poly = -1 });
            }
        }
        t.First[^1] = spans.Count;
        t.Spans = spans.ToArray();
    }

    // ---------------------------------------------------------------- carving

    readonly record struct Carver(NavObstacle Obstacle, NavObstacle.Footprint Footprint);

    readonly List<Carver> _carvers = [];
    readonly Dictionary<NavObstacle, NavObstacle.Footprint> _carved = [];

    void CollectCarvers(List<Carver> into)
    {
        into.Clear();
        foreach (var o in Scene.ComponentsOf<NavObstacle>())
            if (!o.IsRemoved && o.IsCarving) into.Add(new Carver(o, o.WorldFootprint));
    }

    /// <summary>Cuts out the floors under standing obstacles (with room for an agent around them). No physics: only marks spans.</summary>
    void Carve(Tile t)
    {
        for (int i = 0; i < t.Spans.Length; i++) t.Spans[i].Carved = false;
        foreach (var (_, f) in _carved)
        {
            var (min, max) = f.Area(AgentRadius);
            var (lo, hi) = f.Heights;
            int x0 = Math.Max(t.X0, (int)MathF.Floor((min.X - _origin.X) / _cell)), x1 = Math.Min(t.X0 + t.W - 1, (int)MathF.Floor((max.X - _origin.X) / _cell));
            int z0 = Math.Max(t.Z0, (int)MathF.Floor((min.Y - _origin.Z) / _cell)), z1 = Math.Min(t.Z0 + t.D - 1, (int)MathF.Floor((max.Y - _origin.Z) / _cell));
            for (int cz = z0; cz <= z1; cz++)
            for (int cx = x0; cx <= x1; cx++)
            {
                if (f.Distance(CellCenter(cx, cz, f.Center.Y)) > AgentRadius) continue;
                int i = (cz - t.Z0) * t.W + (cx - t.X0);
                for (int k = t.First[i]; k < t.First[i + 1]; k++)
                {
                    ref var s = ref t.Spans[k];
                    // The agent standing here (feet to head) would run into it: floors far above or below stay.
                    if (s.Y < hi - 0.02f && s.Y + AgentHeight > lo) s.Carved = true;
                }
            }
        }
    }

    /// <summary>Looks for obstacles that started or stopped cutting, or moved, and redraws only the tiles they touch.</summary>
    void CheckObstacles()
    {
        CollectCarvers(_carvers);
        HashSet<int>? redraw = null;
        void Touch(NavObstacle.Footprint f)
        {
            redraw ??= [];
            var (min, max) = f.Area(AgentRadius + _cell);
            int x0 = Math.Max(0, (int)MathF.Floor((min.X - _origin.X) / _cell)), x1 = Math.Min(_cellsX - 1, (int)MathF.Floor((max.X - _origin.X) / _cell));
            int z0 = Math.Max(0, (int)MathF.Floor((min.Y - _origin.Z) / _cell)), z1 = Math.Min(_cellsZ - 1, (int)MathF.Floor((max.Y - _origin.Z) / _cell));
            if (x0 > x1 || z0 > z1) return;
            for (int tz = z0 / _tileCells; tz <= z1 / _tileCells; tz++)
            for (int tx = x0 / _tileCells; tx <= x1 / _tileCells; tx++)
                redraw.Add(tz * _tilesX + tx);
        }
        foreach (var (o, f) in _carvers)
        {
            if (_carved.TryGetValue(o, out var old) && old == f) continue;
            if (_carved.ContainsKey(o)) Touch(old);
            Touch(f);
            _carved[o] = f;
        }
        if (_carved.Count > _carvers.Count)
            foreach (var o in _carved.Keys.ToList())
            {
                if (_carvers.Exists(c => c.Obstacle == o)) continue;
                Touch(_carved[o]);
                _carved.Remove(o);
            }
        if (redraw is not null)
        {
            CarveCount++;
            Rebuild([], redraw);
        }
    }

    // ---------------------------------------------------------------- polygons

    Poly NewPoly()
    {
        int id;
        if (_freePolys.Count > 0) id = _freePolys.Pop();
        else
        {
            id = _polys.Count;
            _polys.Add(null);
        }
        var p = new Poly { Id = id };
        _polys[id] = p;
        _polyCount++;
        return p;
    }

    /// <summary>The walkable span one step away inside the same tile that can join a rectangle.</summary>
    int Grow(Tile t, int cx, int cz, int span, int dir, float seedY, float cost)
    {
        int nx = cx + DX[dir], nz = cz + DZ[dir];
        if (nx < t.X0 || nz < t.Z0 || nx >= t.X0 + t.W || nz >= t.Z0 + t.D) return -1;
        if (!Neighbor(cx, cz, t.Spans[span].Y, dir, out _, out int k)) return -1;
        ref var s = ref t.Spans[k];
        // One cost and one height band per polygon, so it can be drawn flat and its sides give good portal heights.
        return s.Poly < 0 && s.Cost == cost && MathF.Abs(s.Y - seedY) <= MathF.Max(StepHeight, 0.05f) ? k : -1;
    }

    /// <summary>Covers the tile's walkable floors with rectangles, greedily: along X first, then as many rows as fit.</summary>
    void MakePolys(int tileIndex)
    {
        var t = _tiles[tileIndex];
        foreach (int id in t.Polys)
        {
            _polys[id] = null;
            _freePolys.Push(id);
            _polyCount--;
        }
        t.Polys.Clear();
        for (int i = 0; i < t.Spans.Length; i++) t.Spans[i].Poly = -1;

        var row = new List<int>();
        var next = new List<int>();
        var cells = new List<int>();
        for (int lz = 0; lz < t.D; lz++)
        for (int lx = 0; lx < t.W; lx++)
        {
            int column = lz * t.W + lx;
            for (int seed = t.First[column]; seed < t.First[column + 1]; seed++)
            {
                ref var s0 = ref t.Spans[seed];
                if (!s0.Walkable || s0.Poly >= 0) continue;
                float y0 = s0.Y, cost = s0.Cost;
                int cx = t.X0 + lx, cz = t.Z0 + lz;
                row.Clear();
                row.Add(seed);
                for (int k = seed; ;)
                {
                    int n = Grow(t, cx + row.Count - 1, cz, k, 0, y0, cost);
                    if (n < 0) break;
                    row.Add(n);
                    k = n;
                }
                cells.Clear();
                cells.AddRange(row);
                int rows = 1;
                while (true)
                {
                    next.Clear();
                    bool ok = true;
                    for (int i = 0; i < row.Count && ok; i++)
                    {
                        int n = Grow(t, cx + i, cz + rows - 1, row[i], 2, y0, cost);
                        // Side by side in the new row too, not only above the old one.
                        if (n < 0 || (i > 0 && Grow(t, cx + i - 1, cz + rows, next[i - 1], 0, y0, cost) != n)) ok = false;
                        else next.Add(n);
                    }
                    if (!ok) break;
                    (row, next) = (next, row);
                    cells.AddRange(row);
                    rows++;
                }
                var p = NewPoly();
                (p.Tile, p.X0, p.Z0, p.X1, p.Z1, p.Cost) = (tileIndex, cx, cz, cx + row.Count, cz + rows, cost);
                p.MinY = float.MaxValue;
                p.MaxY = float.MinValue;
                foreach (int k in cells)
                {
                    t.Spans[k].Poly = p.Id;
                    p.MinY = MathF.Min(p.MinY, t.Spans[k].Y);
                    p.MaxY = MathF.Max(p.MaxY, t.Spans[k].Y);
                }
                t.Polys.Add(p.Id);
            }
        }
    }

    /// <summary>The span of column (cx, cz) that belongs to polygon <paramref name="poly"/>.</summary>
    ref Span SpanOf(int cx, int cz, int poly, out bool found)
    {
        var (t, first, end) = Column(cx, cz);
        for (int k = first; k < end; k++)
            if (t.Spans[k].Poly == poly)
            {
                found = true;
                return ref t.Spans[k];
            }
        found = false;
        return ref _nowhere;
    }

    Span _nowhere;

    /// <summary>Walks the polygon's four sides and makes a portal for each run of cells that steps onto the same neighbor.</summary>
    void MakePortals(Poly p)
    {
        p.Edges.Clear();
        for (int dir = 0; dir < 4; dir++)
        {
            bool alongZ = dir < 2;
            int count = alongZ ? p.Z1 - p.Z0 : p.X1 - p.X0;
            int runTo = -1, runStart = 0;
            float yStart = 0, yLast = 0;
            for (int i = 0; i <= count; i++)
            {
                int to = -1;
                float y = 0;
                if (i < count)
                {
                    int cx = alongZ ? (dir == 0 ? p.X1 - 1 : p.X0) : p.X0 + i;
                    int cz = alongZ ? p.Z0 + i : (dir == 2 ? p.Z1 - 1 : p.Z0);
                    ref var s = ref SpanOf(cx, cz, p.Id, out bool found);
                    if (found && Neighbor(cx, cz, s.Y, dir, out var nt, out int nk) && nt.Spans[nk].Poly >= 0 && nt.Spans[nk].Poly != p.Id)
                    {
                        to = nt.Spans[nk].Poly;
                        y = (s.Y + nt.Spans[nk].Y) * 0.5f;
                    }
                }
                if (to != runTo)
                {
                    if (runTo >= 0) p.Edges.Add(Portal(p, dir, runStart, i, yStart, yLast, runTo));
                    (runTo, runStart, yStart) = (to, i, y);
                }
                yLast = y;
            }
        }
    }

    /// <summary>The shared side of cells <paramref name="from"/> .. <paramref name="to"/> (exclusive) on side <paramref name="dir"/>.</summary>
    Edge Portal(Poly p, int dir, int from, int to, float y0, float y1, int neighbor)
    {
        float line = dir switch { 0 => p.X1, 1 => p.X0, 2 => p.Z1, _ => p.Z0 };
        Vector3 At(float along, float y) => dir < 2
            ? new Vector3(_origin.X + line * _cell, y, _origin.Z + (p.Z0 + along) * _cell)
            : new Vector3(_origin.X + (p.X0 + along) * _cell, y, _origin.Z + line * _cell);
        return new Edge { To = neighbor, A = At(from, y0), B = At(to, y1) };
    }

    // ---------------------------------------------------------------- links

    int _linksHash;

    int LinksHash()
    {
        var h = new HashCode();
        foreach (var l in Scene.ComponentsOf<NavLink>()) h.Add(l.Hash);
        return h.ToHashCode();
    }

    /// <summary>Hooks every off-mesh link onto the polygons under its ends, then numbers the connected parts.</summary>
    void ConnectLinks()
    {
        _linksHash = LinksHash();
        foreach (var p in _polys) p?.Links.Clear();
        foreach (var l in Scene.ComponentsOf<NavLink>())
        {
            l.IsConnected = false;
            if (!l.IsActive || l.IsRemoved) continue;
            Vector3 a = l.WorldFrom, b = l.WorldTo;
            if (!Locate(a, l.SnapDistance, out var from) || !Locate(b, l.SnapDistance, out var to)) continue;
            l.IsConnected = true;
            a.Y = from.Y;
            b.Y = to.Y;
            float cost = Vector3.Distance(a, b) * Math.Clamp(l.CostScale, 0.01f, 1000f);
            _polys[from.Poly]!.Links.Add(new Edge { To = to.Poly, A = a, B = b, Link = l, Cost = cost });
            if (l.Bidirectional) _polys[to.Poly]!.Links.Add(new Edge { To = from.Poly, A = b, B = a, Link = l, Cost = cost });
        }
        NumberComponents();
    }

    /// <summary>Connected parts of the mesh (links count both ways here), so unreachable goals are cheap to spot.</summary>
    void NumberComponents()
    {
        foreach (var p in _polys) if (p is not null) p.Component = -1;
        var parent = new int[_polys.Count];
        for (int i = 0; i < parent.Length; i++) parent[i] = i;
        int Find(int i)
        {
            while (parent[i] != i) i = parent[i] = parent[parent[i]];
            return i;
        }
        foreach (var p in _polys)
        {
            if (p is null) continue;
            foreach (var e in p.Edges) parent[Find(p.Id)] = Find(e.To);
            foreach (var e in p.Links) parent[Find(p.Id)] = Find(e.To);
        }
        foreach (var p in _polys) if (p is not null) p.Component = Find(p.Id);
    }

    // ---------------------------------------------------------------- change tracking

    /// <summary>Rescans the tiles around colliders and areas that were added, removed or changed since the last look.</summary>
    void ScanChanges()
    {
        if (SettingsHash() != _builtSettings)
        {
            Build();
            return;
        }
        NavSources.Collect(Scene, _sources, skipObstacles: true);
        if (!_sources.SetEquals(_builtFrom))
        {
            var scan = new HashSet<int>();
            float reach = AgentRadius + _cell;
            var corner = new Vector2(_origin.X, _origin.Z);
            void Mark(NavSource s)
            {
                Vector2 min = (s.Min - corner - new Vector2(reach)) / _cell, max = (s.Max - corner + new Vector2(reach)) / _cell;
                int x0 = Math.Max(0, (int)MathF.Floor(min.X)), x1 = Math.Min(_cellsX - 1, (int)MathF.Floor(max.X));
                int z0 = Math.Max(0, (int)MathF.Floor(min.Y)), z1 = Math.Min(_cellsZ - 1, (int)MathF.Floor(max.Y));
                if (x0 > x1 || z0 > z1) return;
                for (int tz = z0 / _tileCells; tz <= z1 / _tileCells; tz++)
                for (int tx = x0 / _tileCells; tx <= x1 / _tileCells; tx++)
                    scan.Add(tz * _tilesX + tx);
            }
            foreach (var s in _sources) if (!_builtFrom.Contains(s)) Mark(s);
            foreach (var s in _builtFrom) if (!_sources.Contains(s)) Mark(s);
            (_builtFrom, _sources) = (_sources, _builtFrom);
            if (scan.Count > 0) Rebuild(scan, []);
        }
    }
}
