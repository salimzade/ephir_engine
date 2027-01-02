using System.Numerics;

namespace Ephir.Scenes.Navigation;

public sealed partial class NavMesh
{
    /// <summary>A floor found for a point: its polygon, column and height.</summary>
    readonly record struct Spot(int Poly, int X, int Z, float Y, float Cost);

    /// <summary>
    /// The floor nearest <paramref name="p"/> within <paramref name="maxDistance"/>: the column under it first, the one
    /// closest to its height on many-storey levels (a floor a little below is preferred to one above).
    /// </summary>
    bool Locate(Vector3 p, float maxDistance, out Spot spot)
    {
        spot = default;
        if (_tiles.Length == 0 || !_built) return false;
        float lx = (p.X - _origin.X) / _cell, lz = (p.Z - _origin.Z) / _cell;
        int cx = (int)MathF.Floor(lx), cz = (int)MathF.Floor(lz);
        int rings = Math.Max(0, (int)MathF.Ceiling(maxDistance / _cell));
        float best = float.MaxValue;
        for (int ring = 0; ring <= rings; ring++)
        {
            // Nothing further out can beat what we have.
            if (best < float.MaxValue && (ring - 1) * _cell > best) break;
            for (int z = cz - ring; z <= cz + ring; z++)
            for (int x = cx - ring; x <= cx + ring; x++)
            {
                if (Math.Max(Math.Abs(x - cx), Math.Abs(z - cz)) != ring || !InBounds(x, z)) continue;
                var (t, first, end) = Column(x, z);
                if (first == end) continue;
                float dx = MathF.Max(0, MathF.Abs(lx - (x + 0.5f)) - 0.5f) * _cell, dz = MathF.Max(0, MathF.Abs(lz - (z + 0.5f)) - 0.5f) * _cell;
                float flat = MathF.Sqrt(dx * dx + dz * dz);
                if (flat > maxDistance) continue;
                for (int k = first; k < end; k++)
                {
                    ref var s = ref t.Spans[k];
                    if (s.Poly < 0) continue;
                    float up = s.Y - p.Y;
                    float score = flat + (up > StepHeight ? up * 2 : MathF.Abs(up));
                    if (score < best) (best, spot) = (score, new Spot(s.Poly, x, z, s.Y, s.Cost));
                }
            }
        }
        return best < float.MaxValue;
    }

    /// <summary>The polygon nearest <paramref name="p"/> anywhere on the mesh (for goals far off it).</summary>
    bool Closest(Vector3 p, int component, out Spot spot)
    {
        spot = default;
        float best = float.MaxValue;
        foreach (var poly in _polys)
        {
            if (poly is null || (component >= 0 && poly.Component != component)) continue;
            int x = Math.Clamp((int)MathF.Floor((p.X - _origin.X) / _cell), poly.X0, poly.X1 - 1);
            int z = Math.Clamp((int)MathF.Floor((p.Z - _origin.Z) / _cell), poly.Z0, poly.Z1 - 1);
            ref var s = ref SpanOf(x, z, poly.Id, out bool found);
            if (!found) continue;
            var c = CellCenter(x, z, s.Y);
            float d = Vector2.Distance(new Vector2(c.X, c.Z), new Vector2(p.X, p.Z)) + MathF.Abs(c.Y - p.Y) * 0.5f;
            if (d < best) (best, spot) = (d, new Spot(poly.Id, x, z, s.Y, s.Cost));
        }
        return best < float.MaxValue;
    }

    /// <summary>The point of polygon <paramref name="poly"/> nearest <paramref name="p"/>, on its floor.</summary>
    Vector3 ClosestIn(Poly poly, Vector3 p)
    {
        float x = Math.Clamp(p.X, _origin.X + poly.X0 * _cell + 0.01f, _origin.X + poly.X1 * _cell - 0.01f);
        float z = Math.Clamp(p.Z, _origin.Z + poly.Z0 * _cell + 0.01f, _origin.Z + poly.Z1 * _cell - 0.01f);
        int cx = Math.Clamp((int)MathF.Floor((x - _origin.X) / _cell), poly.X0, poly.X1 - 1);
        int cz = Math.Clamp((int)MathF.Floor((z - _origin.Z) / _cell), poly.Z0, poly.Z1 - 1);
        ref var s = ref SpanOf(cx, cz, poly.Id, out bool found);
        return new Vector3(x, found ? s.Y : (poly.MinY + poly.MaxY) * 0.5f, z);
    }

    Vector3 PolyCenter(Poly p) => new(_origin.X + (p.X0 + p.X1) * 0.5f * _cell, (p.MinY + p.MaxY) * 0.5f, _origin.Z + (p.Z0 + p.Z1) * 0.5f * _cell);

    // ---------------------------------------------------------------- public queries

    /// <summary>The nearest walkable point to <paramref name="world"/> within <paramref name="maxDistance"/>, on the floor.</summary>
    public bool NearestWalkable(Vector3 world, out Vector3 point, float maxDistance = 4f)
    {
        EnsureUpToDate();
        point = world;
        if (!Locate(world, maxDistance, out var s)) return false;
        point = ClosestIn(_polys[s.Poly]!, world);
        return true;
    }

    /// <summary>True when there's a walkable floor right under <paramref name="world"/> (near its height).</summary>
    public bool IsWalkable(Vector3 world)
    {
        EnsureUpToDate();
        return Locate(world, 0, out var s) && MathF.Abs(s.Y - world.Y) <= AgentHeight;
    }

    /// <summary>The floor height under a position (the storey nearest its height); its own height off the mesh.</summary>
    public float HeightAt(Vector3 world)
    {
        EnsureUpToDate();
        return Locate(world, _cell, out var s) ? s.Y : world.Y;
    }

    /// <summary>Both points are near the mesh and in parts joined by walking or by links (a one-way link counts as joining both ways here).</summary>
    public bool IsReachable(Vector3 from, Vector3 to)
    {
        EnsureUpToDate();
        return Locate(from, NearDistance, out var a) && Locate(to, NearDistance, out var b) &&
               _polys[a.Poly]!.Component == _polys[b.Poly]!.Component;
    }

    float NearDistance => MathF.Max(2f, _cell * 12);

    /// <summary>A random walkable point within <paramref name="radius"/> of <paramref name="center"/> that is joined to it.</summary>
    public bool RandomPoint(Vector3 center, float radius, Random random, out Vector3 point)
    {
        EnsureUpToDate();
        point = center;
        if (!Locate(center, NearDistance, out var from)) return false;
        int component = _polys[from.Poly]!.Component;
        for (int attempt = 0; attempt < 30; attempt++)
        {
            float a = random.NextSingle() * MathF.Tau, r = radius * MathF.Sqrt(random.NextSingle());
            var p = center + new Vector3(MathF.Cos(a) * r, 0, MathF.Sin(a) * r);
            p.Y = from.Y;
            if (!Locate(p, 0, out var s) || _polys[s.Poly]!.Component != component) continue;
            point = p with { Y = s.Y };
            return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- paths

    /// <summary>
    /// Finds a path and fills <paramref name="path"/> with the corners to walk through: the first is the start, the last
    /// the goal. When the goal can't be reached the path leads as close as it can and the result is false; with no
    /// walkable start it's empty.
    /// </summary>
    public bool FindPath(Vector3 from, Vector3 to, List<Vector3> path)
    {
        var points = new List<NavPathPoint>();
        bool complete = FindPath(from, to, points);
        path.Clear();
        foreach (var p in points) path.Add(p.Position);
        return complete;
    }

    /// <summary>
    /// Like <see cref="FindPath(Vector3, Vector3, List{Vector3})"/>, and tells where the path takes an off-mesh link: a
    /// point with <see cref="NavPathPoint.Link"/> set is where it starts, the next point where it lands.
    /// </summary>
    public bool FindPath(Vector3 from, Vector3 to, List<NavPathPoint> path)
    {
        EnsureUpToDate();
        path.Clear();
        if (!Locate(from, NearDistance, out var start)) return false;
        var startPoint = ClosestIn(_polys[start.Poly]!, from);
        int component = _polys[start.Poly]!.Component;
        bool located = Locate(to, NearDistance, out var goal) || Closest(to, component, out goal);
        if (!located) return false;

        int reached = Search(start.Poly, startPoint, goal.Poly, to);
        bool complete = reached == goal.Poly;
        var endPoint = ClosestIn(_polys[reached]!, to);

        // Back from the polygon reached to the start: which edge led into each.
        _corridor.Clear();
        for (int p = reached; p != start.Poly; p = _parent[p]) _corridor.Add((_parent[p], _parentEdge[p]));
        _corridor.Reverse();

        _portals.Clear();
        var segmentStart = startPoint;
        path.Add(new NavPathPoint(startPoint));
        foreach (var (polyId, edgeIndex) in _corridor)
        {
            var poly = _polys[polyId]!;
            if (edgeIndex < poly.Edges.Count)
            {
                var e = poly.Edges[edgeIndex];
                _portals.Add(Oriented(poly, e));
                continue;
            }
            var link = poly.Links[edgeIndex - poly.Edges.Count];
            Funnel(segmentStart, link.A, path);
            path[^1] = new NavPathPoint(link.A, link.Link);
            path.Add(new NavPathPoint(link.B));
            segmentStart = link.B;
            _portals.Clear();
        }
        Funnel(segmentStart, endPoint, path);
        return complete;
    }

    readonly List<(int Poly, int Edge)> _corridor = [];
    readonly List<(Vector3 Left, Vector3 Right)> _portals = [];

    // A* per polygon. An entry counts only when its stamp is this search's, so nothing has to be cleared.
    float[] _g = [];
    int[] _parent = [], _parentEdge = [], _seen = [], _closed = [];
    Vector3[] _entry = [];
    int _search;
    readonly PriorityQueue<int, float> _open = new();

    /// <summary>A* over polygons. Returns the goal, or when it can't be reached the polygon that got closest to it.</summary>
    int Search(int start, Vector3 startPoint, int goal, Vector3 goalPoint)
    {
        int n = _polys.Count;
        if (_g.Length < n)
        {
            int size = Math.Max(n, _g.Length * 2);
            Array.Resize(ref _g, size);
            Array.Resize(ref _parent, size);
            Array.Resize(ref _parentEdge, size);
            Array.Resize(ref _seen, size);
            Array.Resize(ref _closed, size);
            Array.Resize(ref _entry, size);
        }
        _search++;
        _open.Clear();
        _seen[start] = _search;
        _g[start] = 0;
        _entry[start] = startPoint;
        _parent[start] = start;
        _open.Enqueue(start, Vector3.Distance(startPoint, goalPoint) * _minCost);
        int best = start;
        float bestDistance = float.MaxValue;
        while (_open.TryDequeue(out int current, out _))
        {
            if (_closed[current] == _search) continue;
            _closed[current] = _search;
            if (current == goal) return goal;
            var poly = _polys[current]!;
            var entry = _entry[current];
            float left = Vector3.Distance(ClosestIn(poly, goalPoint), goalPoint);
            if (left < bestDistance) (best, bestDistance) = (current, left);
            float g = _g[current];
            int edges = poly.Edges.Count, total = edges + poly.Links.Count;
            for (int k = 0; k < total; k++)
            {
                var e = k < edges ? poly.Edges[k] : poly.Links[k - edges];
                int to = e.To;
                if (_closed[to] == _search) continue;
                Vector3 next;
                float cost;
                if (e.Link is null)
                {
                    var (a, b) = Shrunk(e.A, e.B);
                    next = CrossingPoint(a, b, entry, goalPoint);
                    cost = g + Vector3.Distance(entry, next) * poly.Cost;
                }
                else
                {
                    next = e.B;
                    cost = g + Vector3.Distance(entry, e.A) * poly.Cost + e.Cost;
                }
                if (_seen[to] == _search && cost >= _g[to]) continue;
                _seen[to] = _search;
                _g[to] = cost;
                _entry[to] = next;
                _parent[to] = current;
                _parentEdge[to] = k;
                _open.Enqueue(to, cost + Vector3.Distance(next, goalPoint) * _minCost);
            }
        }
        return best;
    }

    /// <summary>A portal pulled in half a cell at both ends, so corners are passed where an agent fits (as on cell centers).</summary>
    (Vector3 A, Vector3 B) Shrunk(Vector3 a, Vector3 b)
    {
        float length = Vector3.Distance(a, b);
        if (length < 1e-5f) return (a, b);
        float t = MathF.Min(_cell * 0.5f, length * 0.5f) / length;
        return (Vector3.Lerp(a, b, t), Vector3.Lerp(a, b, 1 - t));
    }

    /// <summary>Where on portal a–b the way from <paramref name="p"/> to <paramref name="goal"/> is shortest (in XZ).</summary>
    static Vector3 CrossingPoint(Vector3 a, Vector3 b, Vector3 p, Vector3 goal)
    {
        var ab = new Vector2(b.X - a.X, b.Z - a.Z);
        var pg = new Vector2(goal.X - p.X, goal.Z - p.Z);
        float denominator = Cross(ab, pg);
        if (MathF.Abs(denominator) > 1e-8f)
        {
            var ap = new Vector2(p.X - a.X, p.Z - a.Z);
            float t = Cross(ap, pg) / denominator;
            float u = Cross(ap, ab) / denominator;
            if (t >= 0 && t <= 1 && u >= 0 && u <= 1) return Vector3.Lerp(a, b, t);
        }
        float viaA = Vector3.Distance(p, a) + Vector3.Distance(a, goal), viaB = Vector3.Distance(p, b) + Vector3.Distance(b, goal);
        return viaA <= viaB ? a : b;
    }

    static float Cross(Vector2 u, Vector2 v) => u.X * v.Y - u.Y * v.X;

    /// <summary>Twice the signed area of triangle a, b, c in XZ (the funnel's side test).</summary>
    static float Area2(Vector3 a, Vector3 b, Vector3 c) => (c.X - a.X) * (b.Z - a.Z) - (b.X - a.X) * (c.Z - a.Z);

    /// <summary>A portal as (left, right) seen from inside <paramref name="from"/>, pulled in from the corners.</summary>
    (Vector3, Vector3) Oriented(Poly from, in Edge e)
    {
        var (a, b) = Shrunk(e.A, e.B);
        return Area2(PolyCenter(from), a, b) > 0 ? (a, b) : (b, a);
    }

    /// <summary>
    /// The shortest way through the portals collected since <paramref name="start"/> (the simple stupid funnel
    /// algorithm): adds the corners and <paramref name="end"/> to <paramref name="path"/>.
    /// </summary>
    void Funnel(Vector3 start, Vector3 end, List<NavPathPoint> path)
    {
        _portals.Insert(0, (start, start));
        _portals.Add((end, end));
        var apex = start;
        Vector3 left = start, right = start;
        int apexIndex = 0, leftIndex = 0, rightIndex = 0;
        static bool Same(Vector3 a, Vector3 b) => (a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z) < 1e-8f;
        void Add(Vector3 p)
        {
            if (path.Count > 0 && Vector3.DistanceSquared(path[^1].Position, p) < 1e-8f) return;
            path.Add(new NavPathPoint(p));
        }
        for (int i = 1; i < _portals.Count; i++)
        {
            var (l, r) = _portals[i];
            if (Area2(apex, right, r) <= 0)
            {
                if (Same(apex, right) || Area2(apex, left, r) > 0)
                    (right, rightIndex) = (r, i);
                else
                {
                    Add(left);
                    (apex, apexIndex) = (left, leftIndex);
                    (right, rightIndex) = (apex, apexIndex);
                    i = apexIndex;
                    continue;
                }
            }
            if (Area2(apex, left, l) >= 0)
            {
                if (Same(apex, left) || Area2(apex, right, l) < 0)
                    (left, leftIndex) = (l, i);
                else
                {
                    Add(right);
                    (apex, apexIndex) = (right, rightIndex);
                    (left, leftIndex) = (apex, apexIndex);
                    i = apexIndex;
                    continue;
                }
            }
        }
        Add(end);
    }

    // ---------------------------------------------------------------- straight walks

    /// <summary>True when a straight walk between two points stays on walkable floors no dearer than its ends, with no big steps.</summary>
    public bool Raycast(Vector3 from, Vector3 to)
    {
        EnsureUpToDate();
        if (!Locate(from, _cell, out var a) || !Locate(to, _cell, out var b)) return false;
        // The center line is enough: the agent's room is in which cells are walkable, and paths keep half a cell off corners.
        return Walk(new Vector2(from.X, from.Z), new Vector2(to.X, to.Z), a.Y, MathF.Min(a.Cost, b.Cost));
    }

    /// <summary>Follows a segment (world XZ) cell by cell from the floor near height <paramref name="y"/>.</summary>
    bool Walk(Vector2 p0, Vector2 p1, float y, float maxCost)
    {
        int cx = (int)MathF.Floor((p0.X - _origin.X) / _cell), cz = (int)MathF.Floor((p0.Y - _origin.Z) / _cell);
        if (!InBounds(cx, cz)) return false;
        // Start on this column's floor nearest the start height.
        var (t, first, end) = Column(cx, cz);
        int span = -1;
        float best = StepHeight + 1e-4f;
        for (int k = first; k < end; k++)
        {
            float d = MathF.Abs(t.Spans[k].Y - y);
            if (t.Spans[k].Poly >= 0 && d <= best) (best, span) = (d, k);
        }
        if (span < 0 || t.Spans[span].Cost > maxCost + 1e-4f) return false;
        y = t.Spans[span].Y;
        float length = Vector2.Distance(p0, p1);
        int steps = Math.Max(1, (int)MathF.Ceiling(length / _cell * 8));
        for (int s = 1; s <= steps; s++)
        {
            var p = Vector2.Lerp(p0, p1, s / (float)steps);
            int x = (int)MathF.Floor((p.X - _origin.X) / _cell), z = (int)MathF.Floor((p.Y - _origin.Z) / _cell);
            // Cross into the next column one axis at a time (either way round, for a diagonal step).
            while (x != cx || z != cz)
            {
                int dirX = x > cx ? 0 : 1, dirZ = z > cz ? 2 : 3;
                if (x != cx && Step(ref cx, ref cz, ref y, dirX, maxCost)) continue;
                if (z != cz && Step(ref cx, ref cz, ref y, dirZ, maxCost)) continue;
                return false;
            }
        }
        return true;
    }

    bool Step(ref int cx, ref int cz, ref float y, int dir, float maxCost)
    {
        if (!Neighbor(cx, cz, y, dir, out var t, out int k)) return false;
        ref var s = ref t.Spans[k];
        if (s.Poly < 0 || s.Cost > maxCost + 1e-4f) return false;
        cx += DX[dir];
        cz += DZ[dir];
        y = s.Y;
        return true;
    }
}
