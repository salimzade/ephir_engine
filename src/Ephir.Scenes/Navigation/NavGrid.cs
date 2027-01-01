using System.Numerics;
using Ephir.Graphics;
using Ephir.Render2D;
using Ephir.Physics;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Navigation;

/// <summary>
/// A walkable grid over the ground for characters that find their way around (<see cref="NavAgent"/>). Built from the
/// scene's colliders: each cell is a ray down to the floor plus a check that an agent fits there. Moving objects
/// (rigidbodies) and triggers don't block it. <see cref="NavArea"/> boxes block cells or make them cheaper or dearer.
/// The grid starts at the entity's position and spreads over +X and +Z. Select it in the editor to see its cells.
/// </summary>
[ComponentMenu("Navigation/Nav Grid")]
public sealed class NavGrid : Component, IRenderer, IEditorPreview
{
    [Tooltip("Width (X) and depth (Z) of the area in world units.")]
    public Vector2 Size = new(20, 20);

    [Range(0.1f, 4f), Tooltip("Cell size in world units. Smaller finds narrower gaps but costs more.")]
    public float CellSize = 0.5f;

    [Range(0.05f, 2f), Tooltip("How much room an agent needs around its center.")]
    public float AgentRadius = 0.25f;

    [Range(0.2f, 5f), Tooltip("How much headroom an agent needs.")]
    public float AgentHeight = 1.4f;

    [Range(0f, 2f), Tooltip("Highest step an agent walks up or down between neighboring cells.")]
    public float StepHeight = 0.4f;

    [Range(0f, 89f), Tooltip("Steepest floor that counts as walkable, in degrees.")]
    public float MaxSlope = 45f;

    [Tooltip("Rays start this high above the grid's origin to find the floor.")]
    public float ScanHeight = 20f;

    [Tooltip("Only colliders on these layers make floors and walls (a bit mask; -1: all).")]
    public int LayerMask = Layers.All;

    [Tooltip("Seconds between looks at the colliders while playing: when walls were built, moved or broken, the grid is rebuilt and paths change. 0: only on MarkDirty() or Build().")]
    public float RebuildInterval = 0.5f;

    [Tooltip("Show the cells in the editor's Scene view all the time, not only while the grid is selected: walkable green, blocked red, cheaper blue, dearer yellow.")]
    public bool AlwaysShow;

    bool _selected;

    void IEditorPreview.Preview(float dt) => _selected = true;
    void IEditorPreview.StopPreview() => _selected = false;

    const float Diagonal = 1.41421356f;

    int _width, _depth;
    float[] _height = [];
    float[] _cost = []; // 0: blocked
    int[] _region = [];
    float _rebuildTimer;
    bool _dirty = true, _lookForChanges;
    int _builtSettings;
    HashSet<Source> _builtFrom = [], _sources = []; // what the cells were scanned from, and room for the next look

    // The path search, per cell. An entry counts only when its stamp is this search's, so nothing has to be cleared.
    float[] _gScore = [];
    int[] _cameFrom = [], _seen = [], _closed = [];
    int _search;
    readonly PriorityQueue<int, float> _open = new();
    readonly List<int> _cells = [], _corners = [];

    /// <summary>Cells along X and Z.</summary>
    public int Width => _width;
    public int Depth => _depth;

    /// <summary>World position of cell (0, 0)'s corner.</summary>
    public Vector3 Origin => Transform.Position;

    /// <summary>Times the grid has been built or brought up to date (tests and tools).</summary>
    public int BuildCount { get; private set; }

    /// <summary>Asks for a rebuild before the next query (walls were built or knocked down).</summary>
    public void MarkDirty() => _dirty = true;

    /// <summary>The first grid in the scene that covers <paramref name="position"/>, or any grid if none does.</summary>
    public static NavGrid? For(Scene scene, Vector3 position)
    {
        NavGrid? any = null;
        foreach (var g in scene.ComponentsOf<NavGrid>())
        {
            if (!g.IsActive || g.IsRemoved) continue;
            any ??= g;
            var local = position - g.Transform.Position;
            if (local.X >= 0 && local.Z >= 0 && local.X <= g.Size.X && local.Z <= g.Size.Y) return g;
        }
        return any;
    }

    protected internal override void OnValidate() => _dirty = true;

    protected internal override void Update(GameTime time)
    {
        if (RebuildInterval <= 0) return;
        _rebuildTimer -= time.DeltaTime;
        if (_rebuildTimer <= 0)
        {
            _rebuildTimer = RebuildInterval;
            _lookForChanges = true;
        }
    }

    void EnsureBuilt()
    {
        if (_dirty || _width == 0) Build();
        else if (_lookForChanges)
        {
            _lookForChanges = false;
            ScanChanges();
        }
    }

    /// <summary>A standing collider or an area as the grid sees it: where it is (X and Z) and a hash of everything about it.</summary>
    readonly record struct Source(int Hash, Vector2 Min, Vector2 Max);

    int SettingsHash() => HashCode.Combine(Origin, Size, CellSize, HashCode.Combine(AgentRadius, AgentHeight, StepHeight, MaxSlope, ScanHeight, LayerMask));

    void CollectSources(HashSet<Source> sources)
    {
        sources.Clear();
        foreach (var c in Scene.ComponentsOf<Collider>())
        {
            if (c.IsTrigger || !c.IsActive || !c.HasShape || c.AttachedRigidbody is not null) continue;
            var shape = c.WorldShape(Vector3.Abs(c.Transform.LossyScale));
            var (center, rotation) = (c.WorldCenter, c.Transform.Rotation);
            var hash = HashCode.Combine(c.PhysicsId, c.Layer, shape, center, rotation);
            var box = shape.Size;
            if (shape.Mesh is not null)
            {
                (var offset, box) = shape.MeshBox;
                center += Vector3.Transform(offset, rotation);
            }
            var half = shape.Type switch
            {
                ShapeType.Box or ShapeType.Mesh or ShapeType.Hull =>
                    Vector3.Abs(Vector3.Transform(new Vector3(box.X / 2, 0, 0), rotation)) +
                    Vector3.Abs(Vector3.Transform(new Vector3(0, box.Y / 2, 0), rotation)) +
                    Vector3.Abs(Vector3.Transform(new Vector3(0, 0, box.Z / 2), rotation)),
                ShapeType.Sphere => new Vector3(shape.Size.X),
                _ => Vector3.Abs(Vector3.Transform(new Vector3(0, shape.Size.Y / 2, 0), rotation)) + new Vector3(shape.Size.X),
            };
            sources.Add(new Source(hash,
                new Vector2(center.X - half.X, center.Z - half.Z), new Vector2(center.X + half.X, center.Z + half.Z)));
        }
        foreach (var a in Scene.ComponentsOf<NavArea>())
        {
            if (!a.IsActive) continue;
            var box = a.WorldBounds;
            sources.Add(new Source(HashCode.Combine(box, a.Blocked, a.Cost), new Vector2(box.Min.X, box.Min.Z), new Vector2(box.Max.X, box.Max.Z)));
        }
    }

    /// <summary>Scans the cells around whatever was added, removed or changed since they were scanned last.</summary>
    void ScanChanges()
    {
        if (SettingsHash() != _builtSettings)
        {
            Build();
            return;
        }
        CollectSources(_sources);
        if (_sources.SetEquals(_builtFrom)) return;
        var stale = new bool[_cost.Length];
        float cell = MathF.Max(0.05f, CellSize);
        // An agent's body reaches this far from the middle of its cell.
        var reach = new Vector2(AgentRadius + 0.1f) / cell;
        var corner = new Vector2(Origin.X, Origin.Z);
        void Mark(Source s)
        {
            Vector2 min = (s.Min - corner) / cell - reach, max = (s.Max - corner) / cell + reach;
            int x1 = (int)MathF.Min(_width - 1, max.X), z1 = (int)MathF.Min(_depth - 1, max.Y);
            for (int z = (int)MathF.Max(0, min.Y); z <= z1; z++)
            for (int x = (int)MathF.Max(0, min.X); x <= x1; x++)
                stale[Index(x, z)] = true;
        }
        foreach (var s in _sources) if (!_builtFrom.Contains(s)) Mark(s);
        foreach (var s in _builtFrom) if (!_sources.Contains(s)) Mark(s);
        (_builtFrom, _sources) = (_sources, _builtFrom);
        Scan(stale);
    }

    // ---------------------------------------------------------------- building

    /// <summary>Scans the colliders now. Queries build the grid on demand; call this after big changes.</summary>
    public void Build()
    {
        _dirty = _lookForChanges = false;
        _builtSettings = SettingsHash();
        CollectSources(_builtFrom);
        float cell = MathF.Max(0.05f, CellSize);
        _width = Math.Clamp((int)MathF.Ceiling(Size.X / cell), 1, 1024);
        _depth = Math.Clamp((int)MathF.Ceiling(Size.Y / cell), 1, 1024);
        int n = _width * _depth;
        if (_height.Length != n)
        {
            _height = new float[n];
            _cost = new float[n];
            _region = new int[n];
            _gScore = new float[n];
            _cameFrom = new int[n];
            _seen = new int[n];
            _closed = new int[n];
            _search = 0;
        }
        Scan(null);
    }

    /// <summary>Looks at the ground of the cells marked in <paramref name="stale"/>, or of all of them.</summary>
    void Scan(bool[]? stale)
    {
        BuildCount++;
        float cell = MathF.Max(0.05f, CellSize);
        var areas = Scene.ComponentsOf<NavArea>().Where(a => a.IsActive).ToList();
        var origin = Origin;
        float minUp = MathF.Cos(MaxSlope * MathF.PI / 180f);
        // The clearance box starts above step height (anything lower can be stepped over) and is a hair narrower than
        // the agent, so a wall that only touches the cell's edge doesn't block it.
        float lift = MathF.Max(0.05f, StepHeight) + 0.02f;
        float width = MathF.Max(0.02f, AgentRadius * 2 - 0.04f);
        var boxSize = new Vector3(width, MathF.Max(0.05f, AgentHeight - lift), width);
        var physics = Scene.Physics;
        using var batch = physics.BeginQueries();
        for (int z = 0; z < _depth; z++)
        for (int x = 0; x < _width; x++)
        {
            int i = z * _width + x;
            if (stale is not null && !stale[i]) continue;
            var top = origin + new Vector3((x + 0.5f) * cell, ScanHeight, (z + 0.5f) * cell);
            _cost[i] = 0;
            _height[i] = origin.Y;
            RaycastHit? floor = null;
            foreach (var hit in physics.RaycastAll(top, -Vector3.UnitY, ScanHeight + 50, LayerMask))
                if (hit.Rigidbody is null) { floor = hit; break; }
            if (floor is not { } f) continue;
            _height[i] = f.Point.Y;
            if (f.Normal.Y < minUp) continue;

            var center = new Vector3(top.X, f.Point.Y + lift + boxSize.Y * 0.5f, top.Z);
            bool blocked = false;
            foreach (var c in physics.OverlapBox(center, boxSize, null, LayerMask, includeTriggers: false))
                if (c.AttachedRigidbody is null) { blocked = true; break; }
            if (blocked) continue;

            float cost = 1f;
            bool inArea = false;
            var p = new Vector3(top.X, f.Point.Y, top.Z);
            foreach (var area in areas)
            {
                if (!area.Contains(p)) continue;
                if (area.Blocked) { cost = 0; break; }
                cost = inArea ? MathF.Max(cost, area.ClampedCost) : area.ClampedCost; // overlapping areas: the dearest wins
                inArea = true;
            }
            _cost[i] = MathF.Max(0, cost);
        }
        _minCost = 1f;
        foreach (var c in _cost) if (c > 0 && c < _minCost) _minCost = c;
        FloodRegions();
    }

    /// <summary>Numbers the connected walkable areas, so unreachable goals are known without a search.</summary>
    void FloodRegions()
    {
        Array.Fill(_region, -1);
        int next = 0;
        var stack = new Stack<int>();
        Span<int> neighbors = stackalloc int[8];
        for (int start = 0; start < _region.Length; start++)
        {
            if (_cost[start] <= 0 || _region[start] >= 0) continue;
            _region[start] = next;
            stack.Push(start);
            while (stack.Count > 0)
            {
                int c = stack.Pop();
                int count = Neighbors(c, neighbors, out _);
                for (int k = 0; k < count; k++)
                {
                    int nb = neighbors[k];
                    if (_region[nb] >= 0) continue;
                    _region[nb] = next;
                    stack.Push(nb);
                }
            }
            next++;
        }
    }

    // ---------------------------------------------------------------- cells

    /// <summary>The cell under a world position, or null outside the grid.</summary>
    public (int X, int Z)? CellAt(Vector3 world)
    {
        var local = (world - Origin) / MathF.Max(0.05f, CellSize);
        int x = (int)MathF.Floor(local.X), z = (int)MathF.Floor(local.Z);
        if (_width == 0) EnsureBuilt();
        return x >= 0 && z >= 0 && x < _width && z < _depth ? (x, z) : null;
    }

    /// <summary>World position of a cell's center, on its floor.</summary>
    public Vector3 CellCenter(int x, int z)
    {
        EnsureBuilt();
        float cell = MathF.Max(0.05f, CellSize);
        return Origin + new Vector3((x + 0.5f) * cell, 0, (z + 0.5f) * cell) with { Y = _height[z * _width + x] };
    }

    /// <summary>The cell's travel cost (1 normal, higher avoided, 0 blocked).</summary>
    public float CostAt(int x, int z)
    {
        EnsureBuilt();
        return x >= 0 && z >= 0 && x < _width && z < _depth ? _cost[z * _width + x] : 0;
    }

    public bool IsWalkable(Vector3 world) => CellAt(world) is { } c && CostAt(c.X, c.Z) > 0;

    /// <summary>The floor height under a position (the grid's origin height off the grid).</summary>
    public float HeightAt(Vector3 world)
    {
        EnsureBuilt();
        return CellAt(world) is { } c ? _height[c.Z * _width + c.X] : Origin.Y;
    }

    /// <summary>True when both points are on walkable cells that are connected.</summary>
    public bool IsReachable(Vector3 from, Vector3 to)
    {
        EnsureBuilt();
        return Nearest(from) is { } a && Nearest(to) is { } b && _region[a] == _region[b];
    }

    int Index(int x, int z) => z * _width + x;

    /// <summary>Walkable neighbors of cell <paramref name="i"/> (no cutting corners, no climbing above StepHeight).</summary>
    int Neighbors(int i, Span<int> result, out int diagonalMask)
    {
        int x = i % _width, z = i / _width, count = 0;
        diagonalMask = 0;
        float h = _height[i];
        bool Open(int nx, int nz) =>
            nx >= 0 && nz >= 0 && nx < _width && nz < _depth && _cost[Index(nx, nz)] > 0 && MathF.Abs(_height[Index(nx, nz)] - h) <= StepHeight;
        bool e = Open(x + 1, z), w = Open(x - 1, z), n = Open(x, z + 1), s = Open(x, z - 1);
        if (e) result[count++] = Index(x + 1, z);
        if (w) result[count++] = Index(x - 1, z);
        if (n) result[count++] = Index(x, z + 1);
        if (s) result[count++] = Index(x, z - 1);
        if (e && n && Open(x + 1, z + 1)) { diagonalMask |= 1 << count; result[count++] = Index(x + 1, z + 1); }
        if (w && n && Open(x - 1, z + 1)) { diagonalMask |= 1 << count; result[count++] = Index(x - 1, z + 1); }
        if (e && s && Open(x + 1, z - 1)) { diagonalMask |= 1 << count; result[count++] = Index(x + 1, z - 1); }
        if (w && s && Open(x - 1, z - 1)) { diagonalMask |= 1 << count; result[count++] = Index(x - 1, z - 1); }
        return count;
    }

    /// <summary>The walkable cell nearest a world position (searching outward a few cells), as an index.</summary>
    int? Nearest(Vector3 world, int region = -1, int maxRings = 12)
    {
        float cell = MathF.Max(0.05f, CellSize);
        var local = (world - Origin) / cell;
        int cx = Math.Clamp((int)MathF.Floor(local.X), 0, _width - 1), cz = Math.Clamp((int)MathF.Floor(local.Z), 0, _depth - 1);
        int? best = null;
        float bestD = float.MaxValue;
        for (int ring = 0; ring <= maxRings; ring++)
        {
            for (int z = cz - ring; z <= cz + ring; z++)
            for (int x = cx - ring; x <= cx + ring; x++)
            {
                if (Math.Max(Math.Abs(x - cx), Math.Abs(z - cz)) != ring) continue;
                if (x < 0 || z < 0 || x >= _width || z >= _depth) continue;
                int i = Index(x, z);
                if (_cost[i] <= 0 || (region >= 0 && _region[i] != region)) continue;
                var c = CellCenter(x, z);
                float d = Vector2.DistanceSquared(new Vector2(c.X, c.Z), new Vector2(world.X, world.Z)) +
                          MathF.Abs(c.Y - world.Y) * 0.25f; // prefer the floor at the same level
                if (d < bestD) (best, bestD) = (i, d);
            }
            if (best is not null) return best;
        }
        return null;
    }

    /// <summary>The nearest walkable point to <paramref name="world"/>, on the floor.</summary>
    public bool NearestWalkable(Vector3 world, out Vector3 point)
    {
        EnsureBuilt();
        point = world;
        if (Nearest(world) is not { } i) return false;
        point = CellCenter(i % _width, i / _width);
        return true;
    }

    /// <summary>A random walkable point within <paramref name="radius"/> of <paramref name="center"/> that can be walked to from it.</summary>
    public bool RandomPoint(Vector3 center, float radius, Random random, out Vector3 point)
    {
        EnsureBuilt();
        point = center;
        if (Nearest(center) is not { } from) return false;
        int region = _region[from];
        for (int attempt = 0; attempt < 30; attempt++)
        {
            float a = random.NextSingle() * MathF.Tau, r = radius * MathF.Sqrt(random.NextSingle());
            var p = center + new Vector3(MathF.Cos(a) * r, 0, MathF.Sin(a) * r);
            if (CellAt(p) is not { } c) continue;
            int i = Index(c.X, c.Z);
            if (_cost[i] <= 0 || _region[i] != region) continue;
            point = CellCenter(c.X, c.Z);
            return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- paths

    /// <summary>
    /// Finds a path from <paramref name="from"/> to <paramref name="to"/> and fills <paramref name="path"/> with the
    /// points to walk through (the first is the start's cell, the last the goal). When the goal can't be reached the
    /// path leads as close to it as possible and the result is false; with no walkable start it's empty.
    /// </summary>
    public bool FindPath(Vector3 from, Vector3 to, List<Vector3> path, bool smooth = true)
    {
        EnsureBuilt();
        path.Clear();
        if (Nearest(from) is not { } start) return false;
        int region = _region[start];
        bool reachable = true;
        int goal;
        if (Nearest(to, region, maxRings: 2) is { } g) goal = g;
        else
        {
            reachable = false;
            goal = ClosestInRegion(to, region);
        }

        if (!AStar(start, goal)) return false; // can't happen inside one region, but stay safe
        var cells = _cells;
        cells.Clear();
        for (int c = goal; ; c = _cameFrom[c])
        {
            cells.Add(c);
            if (c == start) break;
        }
        cells.Reverse();
        if (smooth) cells = Smooth(cells);
        foreach (var c in cells) path.Add(CellCenter(c % _width, c / _width));
        if (reachable && path.Count > 0 && IsWalkable(to) && CellAt(to) is { } end && Index(end.X, end.Z) == goal)
            path[^1] = to with { Y = path[^1].Y }; // finish on the exact point, not the cell center
        return reachable;
    }

    int ClosestInRegion(Vector3 target, int region)
    {
        int best = -1;
        float bestD = float.MaxValue;
        for (int i = 0; i < _region.Length; i++)
        {
            if (_region[i] != region) continue;
            var c = CellCenter(i % _width, i / _width);
            float d = Vector2.DistanceSquared(new Vector2(c.X, c.Z), new Vector2(target.X, target.Z));
            if (d < bestD) (best, bestD) = (i, d);
        }
        return best;
    }

    float Heuristic(int a, int b)
    {
        int dx = Math.Abs(a % _width - b % _width), dz = Math.Abs(a / _width - b / _width);
        // Octile distance times the cheapest cell, so it never overestimates (cheap roads keep A* exact).
        return (Math.Max(dx, dz) + (Diagonal - 1) * Math.Min(dx, dz)) * _minCost;
    }

    float _minCost = 1f;

    bool AStar(int start, int goal)
    {
        _open.Clear();
        _search++;

        _seen[start] = _search;
        _gScore[start] = 0;
        _cameFrom[start] = start;
        _open.Enqueue(start, Heuristic(start, goal));
        Span<int> neighbors = stackalloc int[8];
        while (_open.TryDequeue(out int current, out _))
        {
            if (current == goal) return true;
            if (_closed[current] == _search) continue;
            _closed[current] = _search;
            float g = _gScore[current];
            int count = Neighbors(current, neighbors, out int diagonals);
            for (int k = 0; k < count; k++)
            {
                int nb = neighbors[k];
                if (_closed[nb] == _search) continue;
                float step = ((diagonals >> k) & 1) != 0 ? Diagonal : 1f;
                float tentative = g + step * (_cost[current] + _cost[nb]) * 0.5f;
                if (_seen[nb] == _search && tentative >= _gScore[nb]) continue;
                _seen[nb] = _search;
                _gScore[nb] = tentative;
                _cameFrom[nb] = current;
                _open.Enqueue(nb, tentative + Heuristic(nb, goal));
            }
        }
        return false;
    }

    /// <summary>Drops the points a straight walk can skip (string pulling with grid line of sight).</summary>
    List<int> Smooth(List<int> cells)
    {
        if (cells.Count <= 2) return cells;
        var result = _corners;
        result.Clear();
        result.Add(cells[0]);
        int anchor = 0;
        for (int i = 2; i < cells.Count; i++)
        {
            if (LineOfSight(cells[anchor], cells[i])) continue;
            result.Add(cells[i - 1]);
            anchor = i - 1;
        }
        result.Add(cells[^1]);
        return result;
    }

    /// <summary>True when a straight walk between two points stays on walkable cells no dearer than its ends, with no big steps.</summary>
    public bool Raycast(Vector3 from, Vector3 to)
    {
        EnsureBuilt();
        return CellAt(from) is { } a && CellAt(to) is { } b && LineOfSight(Index(a.X, a.Z), Index(b.X, b.Z));
    }

    bool LineOfSight(int a, int b)
    {
        int x0 = a % _width, z0 = a / _width, x1 = b % _width, z1 = b / _width;
        // No shortcut over dearer ground than either end: smoothing must not undo a detour along a cheap road.
        float maxCost = MathF.Min(_cost[a], _cost[b]);
        // Walk the segment with a corridor as wide as the agent: test the line and the lines offset by ±0.45 cell.
        var dir = new Vector2(x1 - x0, z1 - z0);
        var side = dir.LengthSquared() > 0 ? Vector2.Normalize(new Vector2(-dir.Y, dir.X)) * 0.45f : Vector2.Zero;
        Vector2 from = new(x0 + 0.5f, z0 + 0.5f), to = new(x1 + 0.5f, z1 + 0.5f);
        return Supercover(from, to, maxCost) && Supercover(from + side, to + side, maxCost) && Supercover(from - side, to - side, maxCost);
    }

    /// <summary>Visits every cell a segment (in cell units) touches; false if one is blocked, costlier or a step too high.</summary>
    bool Supercover(Vector2 p0, Vector2 p1, float maxCost)
    {
        float length = Vector2.Distance(p0, p1);
        int steps = Math.Max(1, (int)MathF.Ceiling(length * 4));
        int prev = -1;
        for (int s = 0; s <= steps; s++)
        {
            var p = Vector2.Lerp(p0, p1, s / (float)steps);
            int x = (int)MathF.Floor(p.X), z = (int)MathF.Floor(p.Y);
            if (x < 0 || z < 0 || x >= _width || z >= _depth) return false;
            int i = Index(x, z);
            if (i == prev) continue;
            if (_cost[i] <= 0 || _cost[i] > maxCost + 1e-4f) return false;
            if (prev >= 0 && MathF.Abs(_height[i] - _height[prev]) > StepHeight) return false;
            prev = i;
        }
        return true;
    }

    // ---------------------------------------------------------------- drawing

    public void Render(RenderContext ctx)
    {
        if (!ctx.IsEditorView || !(AlwaysShow || (_selected && !Scene.IsPlaying))) return;
        if (!Scene.IsPlaying && _width == 0) _dirty = true;
        if (!Scene.IsPlaying && ++_editRefresh % 60 == 0) _lookForChanges = true; // pick up edits about once a second
        if (!Scene.IsPlaying) EnsureBuilt();
        float cell = MathF.Max(0.05f, CellSize);
        var size = new Vector2(cell * 0.86f);
        var white = ctx.Textures.White;
        for (int z = 0; z < _depth; z++)
        for (int x = 0; x < _width; x++)
        {
            int i = Index(x, z);
            float cost = _cost[i];
            var color = cost <= 0 ? new Color(0.9f, 0.15f, 0.1f, 0.22f)
                : cost > 1.01f ? new Color(0.95f, 0.75f, 0.1f, 0.3f)
                : cost < 0.99f ? new Color(0.2f, 0.6f, 1f, 0.3f)
                : new Color(0.15f, 0.9f, 0.3f, 0.22f);
            var p = CellCenter(x, z) + new Vector3(0, 0.03f, 0);
            ctx.DrawTransparentSprite(white, p, size, SpriteFacing.Ground, color, origin: new Vector2(0.5f, 0.5f));
        }
        var o = Origin;
        ctx.DrawBox(new Bounds(o, o + new Vector3(Size.X, 0.05f, Size.Y)), new Color(0.2f, 0.9f, 0.4f, 0.8f));
    }

    int _editRefresh;
}
