using System.Numerics;
using Ephir.Scenes;

namespace Ephir.Physics;

/// <summary>
/// The shape an entity has for physics. Without a <see cref="Rigidbody"/> on the entity (or a parent) the collider is
/// static: walls, ground, rocks. With one, it moves with the body. Several colliders under one body form one shape.
/// </summary>
public abstract class Collider : Component
{
    static int _nextId;
    internal readonly int PhysicsId = Interlocked.Increment(ref _nextId);

    [Tooltip("Offset of the shape from the entity's position, in the entity's local space.")]
    public Vector3 Center;

    [Tooltip("Triggers block nothing; they report OnTriggerEnter / OnTriggerExit when something passes through.")]
    public bool IsTrigger;

    [Range(0f, 2f), Tooltip("0 = ice, 0.6 = wood, 1+ = rubber.")]
    public float Friction = 0.6f;

    [Range(0f, 1f), Tooltip("0 = lands dead, 1 = keeps all its speed. The bouncier of the two colliders counts.")]
    public float Bounciness;

    [Range(0, 31), Layer, Tooltip("Collision layer. Which layers collide is set in the editor's Physics settings (Assets/Physics.json); queries can filter by layer.")]
    public int Layer;

    /// <summary>The enabled rigidbody this collider moves with (on this entity or a parent), or null when it is static.</summary>
    public Rigidbody? AttachedRigidbody
    {
        get
        {
            for (var e = Entity; e is not null; e = e.Parent)
                if (e.GetComponent<Rigidbody>() is { Enabled: true } rb) return rb;
            return null;
        }
    }

    /// <summary>The entity that receives this collider's collision and trigger callbacks: the rigidbody's, or this one.</summary>
    public Entity Owner => AttachedRigidbody?.Entity ?? Entity;

    /// <summary>Resizes the collider to the entity's visible bounds (sprites, blocks...). Does nothing without bounds.</summary>
    public void FitToBounds()
    {
        Bounds? total = null;
        foreach (var c in Entity.Components)
            if (c is IHasBounds b && c != this && b.GetBounds() is { } box)
                total = total is { } t ? t.Encapsulate(box) : box;
        if (total is not { } bounds || !Matrix4x4.Invert(Transform.WorldMatrix, out var inverse)) return;
        // Bounds are world-space; fit in the entity's local space (exact for unrotated entities).
        var min = Vector3.Transform(bounds.Min, inverse);
        var max = Vector3.Transform(bounds.Max, inverse);
        var lo = Vector3.Min(min, max);
        var hi = Vector3.Max(min, max);
        Fit(lo, hi);
    }

    /// <summary>Sets the shape to cover the local-space box <paramref name="min"/>..<paramref name="max"/>.</summary>
    protected abstract void Fit(Vector3 min, Vector3 max);

    /// <summary>False while there is nothing to collide with (a mesh collider without a mesh): physics skips it.</summary>
    internal virtual bool HasShape => true;

    /// <summary>The shape in world units for an entity of the given world <paramref name="scale"/>.</summary>
    internal abstract ShapeSpec WorldShape(Vector3 scale);

    /// <summary>Where the shape's center is in the world.</summary>
    internal Vector3 WorldCenter => Vector3.Transform(Center, Transform.WorldMatrix);

    /// <summary>Calls <paramref name="line"/> for each segment of a wireframe of the shape (editor drawing).</summary>
    public void DrawOutline(Action<Vector3, Vector3> line)
    {
        if (!HasShape) return;
        var shape = WorldShape(Vector3.Abs(Transform.LossyScale));
        var center = WorldCenter;
        var rotation = Transform.Rotation;
        Vector3 W(Vector3 local) => center + Vector3.Transform(local, rotation);
        switch (shape.Type)
        {
            case ShapeType.Box:
            {
                var h = shape.Size / 2;
                Span<Vector3> c =
                [
                    W(new(-h.X, -h.Y, -h.Z)), W(new(h.X, -h.Y, -h.Z)), W(new(h.X, -h.Y, h.Z)), W(new(-h.X, -h.Y, h.Z)),
                    W(new(-h.X, h.Y, -h.Z)), W(new(h.X, h.Y, -h.Z)), W(new(h.X, h.Y, h.Z)), W(new(-h.X, h.Y, h.Z)),
                ];
                for (int i = 0; i < 4; i++)
                {
                    line(c[i], c[(i + 1) % 4]);
                    line(c[i + 4], c[(i + 1) % 4 + 4]);
                    line(c[i], c[i + 4]);
                }
                break;
            }
            case ShapeType.Sphere:
                Circle(line, W, Vector3.Zero, shape.Size.X, Vector3.UnitX, Vector3.UnitZ);
                Circle(line, W, Vector3.Zero, shape.Size.X, Vector3.UnitX, Vector3.UnitY);
                Circle(line, W, Vector3.Zero, shape.Size.X, Vector3.UnitZ, Vector3.UnitY);
                break;
            case ShapeType.Capsule:
            {
                float r = shape.Size.X, half = shape.Size.Y / 2;
                var top = new Vector3(0, half, 0);
                Circle(line, W, top, r, Vector3.UnitX, Vector3.UnitZ);
                Circle(line, W, -top, r, Vector3.UnitX, Vector3.UnitZ);
                foreach (var side in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
                    line(W(top + side * r), W(-top + side * r));
                Arc(line, W, top, r, Vector3.UnitX, Vector3.UnitY);
                Arc(line, W, top, r, Vector3.UnitZ, Vector3.UnitY);
                Arc(line, W, -top, r, Vector3.UnitX, -Vector3.UnitY);
                Arc(line, W, -top, r, Vector3.UnitZ, -Vector3.UnitY);
                break;
            }
            case ShapeType.Mesh or ShapeType.Hull:
                foreach (var (a, b) in shape.Mesh!.Edges(shape.Type == ShapeType.Hull)) line(W(a * shape.Size), W(b * shape.Size));
                break;
        }
    }

    static void Circle(Action<Vector3, Vector3> line, Func<Vector3, Vector3> w, Vector3 c, float r, Vector3 a, Vector3 b)
    {
        const int n = 32;
        for (int i = 0; i < n; i++)
        {
            float t0 = i * MathF.Tau / n, t1 = (i + 1) * MathF.Tau / n;
            line(w(c + (a * MathF.Cos(t0) + b * MathF.Sin(t0)) * r), w(c + (a * MathF.Cos(t1) + b * MathF.Sin(t1)) * r));
        }
    }

    /// <summary>A half circle from -a to +a through +b.</summary>
    static void Arc(Action<Vector3, Vector3> line, Func<Vector3, Vector3> w, Vector3 c, float r, Vector3 a, Vector3 b)
    {
        const int n = 16;
        for (int i = 0; i < n; i++)
        {
            float t0 = i * MathF.PI / n, t1 = (i + 1) * MathF.PI / n;
            line(w(c + (a * MathF.Cos(t0) + b * MathF.Sin(t0)) * r), w(c + (a * MathF.Cos(t1) + b * MathF.Sin(t1)) * r));
        }
    }
}

/// <summary>Mesh: a surface of triangles, only for things that don't move. Hull: the solid convex shape around a mesh.</summary>
internal enum ShapeType { Box, Sphere, Capsule, Mesh, Hull }

/// <summary>
/// Box: full size. Sphere: (radius). Capsule: (radius, length of the straight part). Mesh and hull: the scale of
/// <paramref name="Mesh"/>, negative where it is mirrored.
/// </summary>
internal readonly record struct ShapeSpec(ShapeType Type, Vector3 Size, CollisionMesh? Mesh = null)
{
    /// <summary>The box around a mesh or hull, relative to the collider's center.</summary>
    public (Vector3 Center, Vector3 Size) MeshBox => ((Mesh!.Min + Mesh.Max) / 2 * Size, (Mesh.Max - Mesh.Min) * Vector3.Abs(Size));

    public float Volume => Type switch
    {
        ShapeType.Box => Size.X * Size.Y * Size.Z,
        ShapeType.Sphere => 4f / 3f * MathF.PI * Size.X * Size.X * Size.X,
        ShapeType.Mesh or ShapeType.Hull => MeshBox.Size.X * MeshBox.Size.Y * MeshBox.Size.Z, // only to share out a body's mass
        _ => MathF.PI * Size.X * Size.X * (Size.Y + 4f / 3f * Size.X),
    };
}

[ComponentMenu("Physics/Box Collider")]
public sealed class BoxCollider : Collider
{
    public Vector3 Size = Vector3.One;

    protected override void Fit(Vector3 min, Vector3 max)
    {
        Center = (min + max) / 2;
        Size = Vector3.Max(max - min, new Vector3(0.01f));
    }

    internal override ShapeSpec WorldShape(Vector3 scale) =>
        new(ShapeType.Box, Vector3.Max(Vector3.Abs(Size) * scale, new Vector3(0.001f)));
}

[ComponentMenu("Physics/Sphere Collider")]
public sealed class SphereCollider : Collider
{
    [Range(0.01f, 50f)] public float Radius = 0.5f;

    protected override void Fit(Vector3 min, Vector3 max)
    {
        Center = (min + max) / 2;
        var s = max - min;
        Radius = MathF.Max(0.01f, MathF.Max(s.X, MathF.Max(s.Y, s.Z)) / 2);
    }

    internal override ShapeSpec WorldShape(Vector3 scale) =>
        new(ShapeType.Sphere, new Vector3(MathF.Max(0.001f, MathF.Abs(Radius) * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z))), 0, 0));
}

/// <summary>A pill standing along the entity's Y axis: good for characters, since it slides over edges.</summary>
[ComponentMenu("Physics/Capsule Collider")]
public sealed class CapsuleCollider : Collider
{
    [Range(0.01f, 50f)] public float Radius = 0.25f;
    [Range(0.02f, 100f), Tooltip("Total height, round ends included. Never less than twice the radius: below that the shape is a ball.")] public float Height = 1f;

    protected override void Fit(Vector3 min, Vector3 max)
    {
        Center = (min + max) / 2;
        var s = max - min;
        Radius = MathF.Max(0.01f, MathF.Max(s.X, s.Z) / 2);
        Height = MathF.Max(Radius * 2, s.Y);
    }

    internal override ShapeSpec WorldShape(Vector3 scale)
    {
        float r = MathF.Max(0.001f, MathF.Abs(Radius) * MathF.Max(scale.X, scale.Z));
        float h = MathF.Abs(Height) * scale.Y;
        return new(ShapeType.Capsule, new Vector3(r, MathF.Max(0f, h - 2 * r), 0));
    }
}
