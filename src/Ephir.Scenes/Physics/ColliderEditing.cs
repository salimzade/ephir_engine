using System.Numerics;
using Ephir.Scenes;

namespace Ephir.Physics;

/// <summary>A point on a collider's surface that can be dragged along <paramref name="Direction"/> to resize it.</summary>
public readonly record struct ColliderHandle(Component Collider, int Axis, int Sign, Vector3 Position, Vector3 Direction);

/// <summary>Resizing 3D and 2D colliders by their faces, for the editor's scene view.</summary>
public static class ColliderEditing
{
    /// <summary>Position and size of a collider when a drag begins.</summary>
    public readonly record struct Shape(Vector3 Center, Vector3 Size);

    static Vector3 Unit(int axis) => axis switch { 0 => Vector3.UnitX, 1 => Vector3.UnitY, _ => Vector3.UnitZ };

    /// <summary>The handles of an entity's enabled colliders: one on each side.</summary>
    public static List<ColliderHandle> Handles(Entity entity)
    {
        var handles = new List<ColliderHandle>();
        foreach (var c in entity.Components)
        {
            if (!c.Enabled || HalfExtents(c) is not { } half) continue;
            var center = Vector3.Transform(Read(c).Center, c.Transform.WorldMatrix);
            for (int axis = 0; axis < (c is Collider2D ? 2 : 3); axis++)
            for (int sign = -1; sign <= 1; sign += 2)
            {
                var direction = Vector3.Transform(Unit(axis) * sign, c.Transform.Rotation);
                handles.Add(new ColliderHandle(c, axis, sign, center + direction * half[axis], direction));
            }
        }
        return handles;
    }

    static Vector3? HalfExtents(Component c)
    {
        var scale = Vector3.Abs(c.Transform.LossyScale);
        switch (c)
        {
            case Collider collider:
            {
                var s = collider.WorldShape(scale);
                return s.Type switch
                {
                    ShapeType.Mesh or ShapeType.Hull => null, // resized with the entity
                    ShapeType.Box => s.Size / 2,
                    ShapeType.Sphere => new Vector3(s.Size.X),
                    _ => new Vector3(s.Size.X, s.Size.Y / 2 + s.Size.X, s.Size.X),
                };
            }
            case Collider2D collider:
            {
                var s = collider.WorldShape(new Vector2(scale.X, scale.Y));
                return s.Radius > 0 ? new Vector3(s.Radius, s.Half.Y + s.Radius, 0) : new Vector3(s.Half, 0);
            }
            default: return null;
        }
    }

    /// <summary>Boxes: center and size. Round shapes: center, radius in X and height in Y.</summary>
    public static Shape Read(Component c) => c switch
    {
        BoxCollider b => new(b.Center, b.Size),
        SphereCollider s => new(s.Center, new Vector3(s.Radius, 0, 0)),
        CapsuleCollider p => new(p.Center, new Vector3(p.Radius, p.Height, 0)),
        BoxCollider2D b => new(new Vector3(b.Offset, 0), new Vector3(b.Size, 0)),
        CircleCollider2D s => new(new Vector3(s.Offset, 0), new Vector3(s.Radius, 0, 0)),
        CapsuleCollider2D p => new(new Vector3(p.Offset, 0), new Vector3(p.Radius, p.Height, 0)),
        _ => default,
    };

    /// <summary>
    /// Moves a side out by <paramref name="distance"/> world units from where the drag began (<paramref name="start"/>).
    /// The opposite side stays, or moves the other way too when <paramref name="symmetric"/>. Radii always grow evenly.
    /// </summary>
    public static void Drag(ColliderHandle handle, Shape start, float distance, bool symmetric)
    {
        const float min = 0.01f;
        var (c, axis, sign) = (handle.Collider, handle.Axis, handle.Sign);
        var scale = c.Transform.LossyScale;
        bool box = c is BoxCollider or BoxCollider2D;
        bool height = c is CapsuleCollider or CapsuleCollider2D && axis == 1;
        if (box || height)
        {
            float along = MathF.Abs(scale[axis]) < 1e-5f ? 1 : scale[axis];
            float before = MathF.Abs(start.Size[axis]);
            float least = height ? MathF.Max(min, start.Size.X * 2) : min;
            float after = MathF.Max(least, before + distance / MathF.Abs(along) * (symmetric ? 2 : 1));
            var size = start.Size;
            size[axis] = after;
            var center = start.Center;
            if (!symmetric) center[axis] += (after - before) / 2 * sign * MathF.Sign(along);
            Write(c, new Shape(center, size));
            return;
        }
        float widest = c switch
        {
            SphereCollider => MathF.Max(MathF.Abs(scale.X), MathF.Max(MathF.Abs(scale.Y), MathF.Abs(scale.Z))),
            CapsuleCollider => MathF.Max(MathF.Abs(scale.X), MathF.Abs(scale.Z)),
            CircleCollider2D => MathF.Max(MathF.Abs(scale.X), MathF.Abs(scale.Y)),
            _ => MathF.Abs(scale.X),
        };
        float radius = MathF.Max(min, start.Size.X + distance / MathF.Max(1e-5f, widest));
        Write(c, start with { Size = new Vector3(radius, MathF.Max(start.Size.Y, c is CapsuleCollider or CapsuleCollider2D ? radius * 2 : 0), 0) });
    }

    static void Write(Component c, Shape s)
    {
        switch (c)
        {
            case BoxCollider b: (b.Center, b.Size) = (s.Center, s.Size); break;
            case SphereCollider p: p.Radius = s.Size.X; break;
            case CapsuleCollider p: (p.Center, p.Radius, p.Height) = (s.Center, s.Size.X, s.Size.Y); break;
            case BoxCollider2D b: (b.Offset, b.Size) = (new Vector2(s.Center.X, s.Center.Y), new Vector2(s.Size.X, s.Size.Y)); break;
            case CircleCollider2D p: p.Radius = s.Size.X; break;
            case CapsuleCollider2D p: (p.Offset, p.Radius, p.Height) = (new Vector2(s.Center.X, s.Center.Y), s.Size.X, s.Size.Y); break;
        }
    }
}
