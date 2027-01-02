using System.Numerics;
using Ephir.Physics;

namespace Ephir.Scenes.Navigation;

/// <summary>A standing collider or an area as a nav grid or mesh sees it: where it is (X and Z) and a hash of everything about it.</summary>
readonly record struct NavSource(int Hash, Vector2 Min, Vector2 Max);

/// <summary>What navigation is scanned from, to notice walls being built, moved or broken.</summary>
static class NavSources
{
    /// <summary>Colliders that make floors and walls: standing, solid, not on a rigidbody (and, for the nav mesh, not an obstacle).</summary>
    public static bool Counts(Collider c, bool skipObstacles) =>
        !c.IsTrigger && c.IsActive && c.HasShape && c.AttachedRigidbody is null &&
        !(skipObstacles && c.Entity.GetComponent<NavObstacle>() is { Enabled: true });

    public static void Collect(Scene scene, HashSet<NavSource> sources, bool skipObstacles)
    {
        sources.Clear();
        foreach (var c in scene.ComponentsOf<Collider>())
        {
            if (!Counts(c, skipObstacles)) continue;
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
            sources.Add(new NavSource(hash,
                new Vector2(center.X - half.X, center.Z - half.Z), new Vector2(center.X + half.X, center.Z + half.Z)));
        }
        foreach (var a in scene.ComponentsOf<NavArea>())
        {
            if (!a.IsActive) continue;
            var box = a.WorldBounds;
            sources.Add(new NavSource(HashCode.Combine(box, a.Blocked, a.Cost), new Vector2(box.Min.X, box.Min.Z), new Vector2(box.Max.X, box.Max.Z)));
        }
    }
}
