using System.Numerics;
using Ephir;
using Ephir.Physics;
using Ephir.Scenes;

namespace Ephir.TinySwords;

/// <summary>
/// Shows any number of goblins the way. For each goal (the hero, the castle) it spreads out from the goal once and notes
/// every cell's distance; a goblin then only looks which neighbor is closer. Sits on the <see cref="TileMap"/>'s entity.
/// </summary>
[ComponentMenu("Tiny Swords/Paths")]
public sealed class Paths : Component
{
    const float Cell = 0.5f;

    [Range(0.1f, 0.5f), Tooltip("Room a goblin needs around it.")] public float Clearance = 0.24f;

    int _width, _height;
    bool[] _free = [];
    float[] _toHero = [], _toCastle = [];
    readonly PriorityQueue<int, float> _open = new();
    int _heroCell = -1;
    float _nextLook;
    int _steps;

    static readonly (int X, int Y)[] Steps = [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1)];

    protected override void FixedUpdate(float dt) => _steps++;

    protected override void Update(GameTime time)
    {
        if (_steps < 2) return; // the map's colliders join the physics world with its next step
        if (_free.Length == 0) Scan();
        _nextLook -= time.DeltaTime;
        if (_nextLook > 0 || Scene.FindComponent<Hero>() is not { } hero) return;
        _nextLook = 0.2f;
        int cell = NearestFree(hero.Transform.Position.Xy());
        if (cell < 0 || cell == _heroCell) return;
        _heroCell = cell;
        Spread(_toHero, [cell]);
    }

    /// <summary>The direction to walk from <paramref name="from"/>; zero when there's no way.</summary>
    public Vector2 Direction(Vector2 from, bool toHero)
    {
        var field = toHero ? _toHero : _toCastle;
        int here = NearestFree(from);
        if (here < 0 || field.Length == 0) return Vector2.Zero;
        if (!Contains(here, from)) return Towards(from, here); // pushed against a wall: first back to open ground
        int best = here;
        for (int s = 0; s < Steps.Length; s++)
            if (Neighbor(here, s) is >= 0 and var n && field[n] < field[best]) best = n;
        return best == here ? Vector2.Zero : Towards(from, best);
    }

    void Scan()
    {
        if (GetComponent<TileMap>() is not { } map) return;
        (_width, _height) = ((int)(map.Width / Cell), (int)(map.Height / Cell));
        _free = new bool[_width * _height];
        (_toHero, _toCastle) = (new float[_free.Length], new float[_free.Length]);
        Array.Fill(_toHero, float.PositiveInfinity);
        for (int i = 0; i < _free.Length; i++)
        {
            var p = Center(i);
            _free[i] = map[(int)MathF.Floor(p.X), (int)MathF.Floor(p.Y)] != '.' &&
                       Physics2D.OverlapCircle(p, Clearance, Layers.Mask(GameLayers.World)).Count == 0;
        }
        var castle = Scene.FindComponent<Castle>();
        Spread(_toCastle, castle is null ? [] : Enumerable.Range(0, _free.Length).Where(i => _free[i] && castle.DistanceTo(Center(i)) < 0.7f));
    }

    void Spread(float[] field, IEnumerable<int> goals)
    {
        Array.Fill(field, float.PositiveInfinity);
        _open.Clear();
        foreach (var g in goals)
        {
            field[g] = 0;
            _open.Enqueue(g, 0);
        }
        while (_open.TryDequeue(out int i, out float d))
        {
            if (d > field[i]) continue;
            for (int s = 0; s < Steps.Length; s++)
            {
                int n = Neighbor(i, s);
                float next = d + (s < 4 ? 1f : 1.414f);
                if (n < 0 || next >= field[n]) continue;
                field[n] = next;
                _open.Enqueue(n, next);
            }
        }
    }

    /// <summary>The free cell one step away, or -1. Diagonal steps don't cut corners.</summary>
    int Neighbor(int i, int step)
    {
        var (dx, dy) = Steps[step];
        int x = i % _width, y = i / _width;
        if (!Free(x + dx, y + dy) || !Free(x + dx, y) || !Free(x, y + dy)) return -1;
        return (y + dy) * _width + x + dx;
    }

    bool Free(int x, int y) => x >= 0 && y >= 0 && x < _width && y < _height && _free[y * _width + x];

    int NearestFree(Vector2 p)
    {
        p -= Transform.Position.Xy();
        int cx = (int)MathF.Floor(p.X / Cell), cy = (int)MathF.Floor(p.Y / Cell), best = -1;
        if (Free(cx, cy)) return cy * _width + cx;
        float bestDistance = float.MaxValue;
        for (int y = cy - 2; y <= cy + 2; y++)
        for (int x = cx - 2; x <= cx + 2; x++)
            if (Free(x, y) && Vector2.DistanceSquared(new Vector2(x + 0.5f, y + 0.5f) * Cell, p) is var d && d < bestDistance)
                (best, bestDistance) = (y * _width + x, d);
        return best;
    }

    Vector2 Center(int i) => Transform.Position.Xy() + new Vector2(i % _width + 0.5f, i / _width + 0.5f) * Cell;

    bool Contains(int i, Vector2 p) => Vector2.Abs(p - Center(i)) is var d && MathF.Max(d.X, d.Y) <= Cell / 2 + 0.001f;

    Vector2 Towards(Vector2 from, int cell)
    {
        var d = Center(cell) - from;
        return d.LengthSquared() < 1e-6f ? Vector2.Zero : Vector2.Normalize(d);
    }
}

/// <summary>Collision layers (named in Assets/Physics.json).</summary>
public static class GameLayers
{
    public const int World = 0, Goblins = 1, Hero = 2;
}
