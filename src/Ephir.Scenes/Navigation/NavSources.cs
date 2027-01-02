using System.Numerics;
using Ephir.Physics;

namespace Ephir.Scenes.Navigation;

/// <summary>A standing collider or an area as a nav grid or mesh sees it: where it is (X and Z) and a hash of everything about it.</summary>
readonly record struct NavSource(int Hash, Vector2 Min, Vector2 Max);

/// <summary>A hash that is the same in every run (unlike <see cref="HashCode"/>), for what is kept in baked files.</summary>
struct StableHash()
{
    ulong _h = 14695981039346656037UL;

    public void Add(int v)
    {
        for (int i = 0; i < 4; i++, v >>= 8)
        {
            _h ^= (byte)v;
            _h *= 1099511628211UL;
        }
    }

    public void Add(float v) => Add(BitConverter.SingleToInt32Bits(v));
    public void Add(bool v) => Add(v ? 1 : 0);
    public void Add(Vector3 v) { Add(v.X); Add(v.Y); Add(v.Z); }
    public void Add(Quaternion q) { Add(q.X); Add(q.Y); Add(q.Z); Add(q.W); }

    public void Add(Guid g)
    {
        Span<byte> bytes = stackalloc byte[16];
        g.TryWriteBytes(bytes);
        foreach (var b in bytes) Add(b);
    }

    public readonly int Result => (int)(_h ^ (_h >> 32));
}

/// <summary>What navigation is scanned from, to notice walls being built, moved or broken.</summary>
static class NavSources
{
    /// <summary>Colliders that make floors and walls: standing, solid, not on a rigidbody (and, for the nav mesh, not an obstacle).</summary>
    public static bool Counts(Collider c, bool skipObstacles) =>
        !c.IsTrigger && c.IsActive && c.HasShape && c.AttachedRigidbody is null &&
        !(skipObstacles && c.Entity.GetComponent<NavObstacle>() is { Enabled: true });

    /// <summary>The rectangle (X and Z) a collider covers.</summary>
    public static (Vector2 Min, Vector2 Max) Area(Collider c)
    {
        var shape = c.WorldShape(Vector3.Abs(c.Transform.LossyScale));
        var (center, rotation) = (c.WorldCenter, c.Transform.Rotation);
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
        return (new Vector2(center.X - half.X, center.Z - half.Z), new Vector2(center.X + half.X, center.Z + half.Z));
    }

    public static void Collect(Scene scene, HashSet<NavSource> sources, bool skipObstacles)
    {
        sources.Clear();
        foreach (var c in scene.ComponentsOf<Collider>())
        {
            if (!Counts(c, skipObstacles)) continue;
            var (min, max) = Area(c);
            var shape = c.WorldShape(Vector3.Abs(c.Transform.LossyScale));
            var h = new StableHash();
            h.Add(c.Entity.Id);
            h.Add(c.Layer);
            h.Add((int)shape.Type);
            h.Add(shape.Size);
            if (shape.Mesh is { } m) { h.Add(m.Triangles.Length); h.Add(m.Min); h.Add(m.Max); }
            h.Add(c.WorldCenter);
            h.Add(c.Transform.Rotation);
            sources.Add(new NavSource(h.Result, min, max));
        }
        foreach (var a in scene.ComponentsOf<NavArea>())
        {
            if (!a.IsActive) continue;
            var box = a.WorldBounds;
            var h = new StableHash();
            h.Add(box.Min);
            h.Add(box.Max);
            h.Add(a.Blocked);
            h.Add(a.Cost);
            sources.Add(new NavSource(h.Result, new Vector2(box.Min.X, box.Min.Z), new Vector2(box.Max.X, box.Max.Z)));
        }
    }
}
