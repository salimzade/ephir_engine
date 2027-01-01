using System.Numerics;
using System.Runtime.CompilerServices;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Baking;

/// <summary>How a surface sends light on.</summary>
sealed class BakeMaterial
{
    public Vector3 Color = Vector3.One;
    public Vector3 Emissive;
    public bool DoubleSided;
    /// <summary>Pixels with less alpha are holes; 0 = none.</summary>
    public float Cutoff;
    public float Alpha = 1;
    /// <summary>Small and linear, RGBA, or null.</summary>
    public Vector4[]? Image;
    public int Width, Height;
    public Matrix3x2 Uv = Matrix3x2.Identity;

    public Vector4 At(Vector2 uv)
    {
        var color = new Vector4(Color, Alpha);
        if (Image is null) return color;
        uv = Vector2.Transform(uv, Uv);
        int x = Math.Clamp((int)((uv.X - MathF.Floor(uv.X)) * Width), 0, Width - 1), y = Math.Clamp((int)((uv.Y - MathF.Floor(uv.Y)) * Height), 0, Height - 1);
        return color * Image[y * Width + x];
    }
}

/// <summary>Everything that light meets: triangles in the world, what they are made of, lamps and sky.</summary>
sealed class BakeWorld
{
    /// <summary>Three for each triangle, in the world.</summary>
    public required Vector3[] Corners { get; init; }
    public required Vector2[] Uvs { get; init; }
    public required int[] Materials { get; init; }
    public required BakeMaterial[] Palette { get; init; }
    public required (GpuLight Light, bool Baked)[] Lights { get; init; }
    /// <summary>The light from a direction where nothing is.</summary>
    public required Func<Vector3, Vector3> Sky { get; init; }
    public TriangleBvh Bvh { get; private set; } = null!;

    public void Build()
    {
        bool[]? holes = null;
        if (Palette.Any(m => m.Cutoff > 0))
        {
            holes = new bool[Materials.Length];
            for (int i = 0; i < holes.Length; i++) holes[i] = Palette[Materials[i]].Cutoff > 0;
        }
        Bvh = new TriangleBvh(Corners, holes, (t, u, v) => Palette[Materials[t]] is var m && m.At(UvAt(t, u, v)).W >= m.Cutoff);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Vector2 UvAt(int triangle, float u, float v) =>
        Uvs[triangle * 3] * (1 - u - v) + Uvs[triangle * 3 + 1] * u + Uvs[triangle * 3 + 2] * v;
}

/// <summary>Random numbers, the same each time for the same start.</summary>
struct Dice(uint seed)
{
    uint _state = seed * 747796405u + 2891336453u | 1;

    public float Next()
    {
        _state ^= _state << 13;
        _state ^= _state >> 17;
        _state ^= _state << 5;
        return (_state >> 8) * (1f / (1 << 24));
    }
}

/// <summary>
/// Follows light through a <see cref="BakeWorld"/>. Light is measured as in the mesh shader: lamps have no 1/π, a white
/// surface that faces a light of 1 is white, and one under an even sky has the sky's color.
/// </summary>
sealed class PathTracer(BakeWorld world, int bounces)
{
    /// <summary>White walls would send light around forever.</summary>
    const float MostReflected = 0.9f;
    /// <summary>A small bright sun in a panorama would leave bright dots.</summary>
    const float Brightest = 40;

    static float Step(Vector3 p) => 2e-4f * (1 + MathF.Max(MathF.Abs(p.X), MathF.Max(MathF.Abs(p.Y), MathF.Abs(p.Z))) * 0.1f);

    /// <summary>A direction around a normal, more often near it: as much as a matte surface takes light from there.</summary>
    static Vector3 Around(Vector3 n, float a, float b)
    {
        float r = MathF.Sqrt(a), up = MathF.Sqrt(MathF.Max(1 - a, 0));
        var (sin, cos) = MathF.SinCos(b * MathF.Tau);
        float sign = MathF.CopySign(1, n.Z), k = -1 / (sign + n.Z), m = n.X * n.Y * k;
        var t = new Vector3(1 + sign * n.X * n.X * k, sign * m, -sign * n.X);
        var s = new Vector3(m, sign + n.Y * n.Y * k, -n.Y);
        return Vector3.Normalize(t * (r * cos) + s * (r * sin) + n * up);
    }

    /// <summary>How much of a lamp reaches a point, and the way to it: <c>ephir_reach</c> of the mesh shader.</summary>
    static (Vector3 Way, float Reach, float Distance) Reach(in GpuLight light, Vector3 p)
    {
        var shines = new Vector3(light.Direction.X, light.Direction.Y, light.Direction.Z);
        if (light.Direction.W < 0.5f) return (-shines, 1, float.MaxValue);
        var to = new Vector3(light.Position.X, light.Position.Y, light.Position.Z) - p;
        float q = to.LengthSquared() / (light.Position.W * light.Position.W);
        if (q >= 1) return default;
        float distance = MathF.Max(to.Length(), 1e-4f);
        var way = to / distance;
        float reach = (1 - q) * (1 - q) / (1 + 8 * q);
        if (light.Direction.W > 1.5f)
        {
            float cone = Math.Clamp(Vector3.Dot(-way, shines) * light.Cone.X + light.Cone.Y, 0, 1);
            reach *= cone * cone;
        }
        return (way, reach, distance);
    }

    /// <summary>Nothing stands on a surface between a point and one next to it.</summary>
    public bool IsFree(Vector3 p, Vector3 n, Vector3 aside)
    {
        float length = aside.Length();
        return length < 1e-6f || !world.Bvh.Trace(p + n * Step(p), aside / length, length + Step(p), out _, any: true);
    }

    /// <summary>The light that lamps throw straight onto a surface.</summary>
    /// <param name="onlyBaked">Without the lamps that the game itself lights with.</param>
    public Vector3 Direct(Vector3 p, Vector3 n, bool onlyBaked)
    {
        Vector3 sum = default;
        var from = p + n * Step(p);
        foreach (ref readonly var l in world.Lights.AsSpan())
        {
            if (onlyBaked && !l.Baked) continue;
            var (way, reach, distance) = Reach(l.Light, p);
            float share = reach * Vector3.Dot(n, way);
            if (share <= 0.0005f || world.Bvh.Trace(from, way, distance == float.MaxValue ? distance : distance * 0.999f, out _, any: true)) continue;
            sum += new Vector3(l.Light.Color.X, l.Light.Color.Y, l.Light.Color.Z) * share;
        }
        return sum;
    }

    /// <summary>The light that comes to a point from one direction: from the sky, or sent on by what is there.</summary>
    /// <param name="inside">What is there shows its back: the point is inside of something.</param>
    Vector3 From(Vector3 p, Vector3 way, ref Dice dice, out bool inside)
    {
        inside = false;
        Vector3 sum = default, rest = Vector3.One;
        for (int bounce = 0; ; bounce++)
        {
            if (!world.Bvh.Trace(p, way, float.MaxValue, out var hit))
                return sum + rest * Vector3.Min(world.Sky(way), new Vector3(Brightest));
            int t = hit.Triangle;
            var n = Vector3.Normalize(Vector3.Cross(world.Corners[t * 3 + 1] - world.Corners[t * 3], world.Corners[t * 3 + 2] - world.Corners[t * 3]));
            var material = world.Palette[world.Materials[t]];
            if (Vector3.Dot(n, way) > 0)
            {
                if (!material.DoubleSided)
                {
                    inside = bounce == 0;
                    return sum;
                }
                n = -n;
            }
            sum += rest * material.Emissive;
            if (bounce >= bounces) return sum;
            var color = material.At(world.UvAt(t, hit.U, hit.V));
            rest *= Vector3.Clamp(new Vector3(color.X, color.Y, color.Z), Vector3.Zero, new Vector3(MostReflected));
            var at = p + way * hit.Distance;
            sum += rest * Direct(at, n, onlyBaked: false);
            float strongest = MathF.Max(rest.X, MathF.Max(rest.Y, rest.Z));
            // Weak light is followed less often, and counts for more when it is: the same on average, in far less time.
            float chance = Math.Clamp(strongest * 1.5f, 0.05f, 1);
            if (dice.Next() >= chance) return sum;
            rest /= chance;
            p = at + n * Step(at);
            way = Around(n, dice.Next(), dice.Next());
        }
    }

    static float Spread(int i, int count) => (i + 0.5f) / count;

    static float Mirror(uint bits)
    {
        bits = (bits >> 16) | (bits << 16);
        bits = ((bits & 0x00ff00ff) << 8) | ((bits & 0xff00ff00) >> 8);
        bits = ((bits & 0x0f0f0f0f) << 4) | ((bits & 0xf0f0f0f0) >> 4);
        bits = ((bits & 0x33333333) << 2) | ((bits & 0xcccccccc) >> 2);
        bits = ((bits & 0x55555555) << 1) | ((bits & 0xaaaaaaaa) >> 1);
        return bits * 2.3283064e-10f;
    }

    static float Fraction(float x) => x - MathF.Floor(x);

    /// <summary>The soft light on a surface: all but what lamps throw straight onto it. Null when the point is inside of something.</summary>
    public Vector3? Soft(Vector3 p, Vector3 n, int samples, uint seed)
    {
        var dice = new Dice(seed);
        float a = dice.Next(), b = dice.Next();
        var from = p + n * Step(p);
        Vector3 sum = default;
        int inside = 0;
        for (int i = 0; i < samples; i++)
        {
            sum += From(from, Around(n, Fraction(Spread(i, samples) + a), Fraction(Mirror((uint)i) + b)), ref dice, out bool stuck);
            if (stuck) inside++;
        }
        return inside * 2 > samples ? null : sum / Math.Max(samples - inside, 1);
    }

    /// <summary>The light around a point: even light and where it comes from (spherical harmonics, two bands), for each color.</summary>
    /// <returns>x, y, z: how much more light a surface gets that faces this way; w: light on all. Null inside of something.</returns>
    public (Vector4 R, Vector4 G, Vector4 B)? Around(Vector3 p, int samples, uint seed)
    {
        var dice = new Dice(seed);
        float a = dice.Next(), b = dice.Next();
        Vector3 even = default, x = default, y = default, z = default;
        int inside = 0;
        for (int i = 0; i < samples; i++)
        {
            float up = 1 - 2 * Fraction(Spread(i, samples) + a), r = MathF.Sqrt(MathF.Max(1 - up * up, 0));
            var (sin, cos) = MathF.SinCos(Fraction(Mirror((uint)i) + b) * MathF.Tau);
            var way = new Vector3(r * cos, up, r * sin);
            var light = From(p, way, ref dice, out bool stuck);
            if (stuck) inside++;
            (even, x, y, z) = (even + light, x + light * way.X, y + light * way.Y, z + light * way.Z);
        }
        if (inside * 4 > samples) return null;
        float share = 1f / Math.Max(samples - inside, 1);
        (even, x, y, z) = (even * share, x * (2 * share), y * (2 * share), z * (2 * share));
        foreach (ref readonly var l in world.Lights.AsSpan())
        {
            if (!l.Baked) continue;
            var (way, reach, distance) = Reach(l.Light, p);
            if (reach <= 0.0005f || world.Bvh.Trace(p, way, distance == float.MaxValue ? distance : distance * 0.999f, out _, any: true)) continue;
            var light = new Vector3(l.Light.Color.X, l.Light.Color.Y, l.Light.Color.Z) * reach;
            (even, x, y, z) = (even + light * 0.25f, x + light * (0.5f * way.X), y + light * (0.5f * way.Y), z + light * (0.5f * way.Z));
        }
        return (new(x.X, y.X, z.X, even.X), new(x.Y, y.Y, z.Y, even.Y), new(x.Z, y.Z, z.Z, even.Z));
    }
}
