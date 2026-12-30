using System.Numerics;
using Ephir.Scenes;

namespace Ephir.Physics;

/// <summary>
/// The shape an entity has for 2D physics (Box2D). 2D physics works in the XY plane: X right, Y up, turning around Z.
/// Depth (Z) is ignored and never changed. Without a <see cref="Rigidbody2D"/> on the entity or a parent it is static.
/// 2D and 3D physics are separate worlds; their colliders don't meet.
/// </summary>
public abstract class Collider2D : Component
{
    [Tooltip("Offset of the shape from the entity's position, in the entity's local space.")]
    public Vector2 Offset;

    [Tooltip("Triggers block nothing; they report OnTriggerEnter2D / OnTriggerExit2D when something passes through.")]
    public bool IsTrigger;

    [Range(0f, 2f), Tooltip("0 = ice, 0.6 = wood, 1+ = rubber.")]
    public float Friction = 0.6f;

    [Range(0f, 1f), Tooltip("0 = lands dead, 1 = keeps all its speed. The bouncier of the two colliders counts.")]
    public float Bounciness;

    [Range(0, 31), Layer, Tooltip("Collision layer, shared with 3D physics. Which layers collide is set in the editor's Physics settings.")]
    public int Layer;

    /// <summary>The enabled rigidbody this collider moves with (on this entity or a parent), or null when it is static.</summary>
    public Rigidbody2D? AttachedRigidbody
    {
        get
        {
            for (var e = Entity; e is not null; e = e.Parent)
                if (e.GetComponent<Rigidbody2D>() is { Enabled: true } rb) return rb;
            return null;
        }
    }

    /// <summary>The entity that receives this collider's callbacks: the rigidbody's, or this one.</summary>
    public Entity Owner => AttachedRigidbody?.Entity ?? Entity;

    /// <summary>Resizes the collider to the entity's visible bounds. Does nothing without bounds.</summary>
    public void FitToBounds()
    {
        Bounds? total = null;
        foreach (var c in Entity.Components)
            if (c is IHasBounds b && c.Enabled && b.GetBounds() is { } box)
                total = total is { } t ? t.Encapsulate(box) : box;
        if (total is not { } bounds || !Matrix4x4.Invert(Transform.WorldMatrix, out var inverse)) return;
        var min = Vector3.Transform(bounds.Min, inverse);
        var max = Vector3.Transform(bounds.Max, inverse);
        var lo = new Vector2(MathF.Min(min.X, max.X), MathF.Min(min.Y, max.Y));
        var hi = new Vector2(MathF.Max(min.X, max.X), MathF.Max(min.Y, max.Y));
        Offset = (lo + hi) / 2;
        Fit(hi - lo);
    }

    protected abstract void Fit(Vector2 size);

    /// <summary>The shape in world units for an entity of the given world <paramref name="scale"/>.</summary>
    internal abstract ShapeSpec2D WorldShape(Vector2 scale);

    /// <summary>Calls <paramref name="line"/> for each segment of the shape's outline (editor drawing).</summary>
    public void DrawOutline(Action<Vector3, Vector3> line)
    {
        var scale = Transform.LossyScale;
        var shape = WorldShape(new Vector2(MathF.Abs(scale.X), MathF.Abs(scale.Y)));
        var center = Vector3.Transform(new Vector3(Offset, 0), Transform.WorldMatrix);
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, PhysicsWorld2D.AngleOf(Transform.Rotation));
        Vector3 W(float x, float y) => center + Vector3.Transform(new Vector3(x, y, 0), rotation);
        float w = shape.Half.X, h = shape.Half.Y, r = shape.Radius;
        if (r <= 0)
        {
            line(W(-w, -h), W(w, -h));
            line(W(w, -h), W(w, h));
            line(W(w, h), W(-w, h));
            line(W(-w, h), W(-w, -h));
            return;
        }
        // Circles and capsules: two half circles around the ends of a vertical line.
        const int n = 16;
        for (int i = 0; i < n; i++)
        {
            float a = i * MathF.PI / n, b = (i + 1) * MathF.PI / n;
            line(W(MathF.Cos(a) * r, h + MathF.Sin(a) * r), W(MathF.Cos(b) * r, h + MathF.Sin(b) * r));
            line(W(MathF.Cos(a) * r, -h - MathF.Sin(a) * r), W(MathF.Cos(b) * r, -h - MathF.Sin(b) * r));
        }
        if (h <= 0) return;
        line(W(r, -h), W(r, h));
        line(W(-r, -h), W(-r, h));
    }
}

/// <summary>A box of half size <paramref name="Half"/>, or with a radius: a circle, stretched along Y by Half.Y each way.</summary>
internal readonly record struct ShapeSpec2D(Vector2 Half, float Radius)
{
    public float Area => Radius > 0 ? MathF.PI * Radius * Radius + 4 * Radius * Half.Y : 4 * Half.X * Half.Y;
}

[ComponentMenu("Physics 2D/Box Collider 2D")]
public sealed class BoxCollider2D : Collider2D
{
    public Vector2 Size = Vector2.One;

    protected override void Fit(Vector2 size) => Size = Vector2.Max(size, new Vector2(0.01f));

    internal override ShapeSpec2D WorldShape(Vector2 scale) => new(Vector2.Max(Vector2.Abs(Size) * scale / 2, new Vector2(0.005f)), 0);
}

[ComponentMenu("Physics 2D/Circle Collider 2D")]
public sealed class CircleCollider2D : Collider2D
{
    [Range(0.01f, 50f)] public float Radius = 0.5f;

    protected override void Fit(Vector2 size) => Radius = MathF.Max(0.01f, MathF.Max(size.X, size.Y) / 2);

    internal override ShapeSpec2D WorldShape(Vector2 scale) =>
        new(Vector2.Zero, MathF.Max(0.005f, MathF.Abs(Radius) * MathF.Max(scale.X, scale.Y)));
}

/// <summary>An upright pill: good for characters, since it slides over edges.</summary>
[ComponentMenu("Physics 2D/Capsule Collider 2D")]
public sealed class CapsuleCollider2D : Collider2D
{
    [Range(0.01f, 50f)] public float Radius = 0.25f;
    [Range(0.02f, 100f), Tooltip("Total height, round ends included.")] public float Height = 1f;

    protected override void Fit(Vector2 size)
    {
        Radius = MathF.Max(0.01f, size.X / 2);
        Height = MathF.Max(Radius * 2, size.Y);
    }

    internal override ShapeSpec2D WorldShape(Vector2 scale)
    {
        float r = MathF.Max(0.005f, MathF.Abs(Radius) * scale.X);
        float half = MathF.Max(0, MathF.Abs(Height) * scale.Y / 2 - r);
        return new(new Vector2(0, half < 0.005f ? 0 : half), r); // Box2D rejects capsules without length
    }
}

/// <summary>Makes the entity move with 2D physics, in the XY plane. Its shape comes from the 2D colliders on it and its children.</summary>
[ComponentMenu("Physics 2D/Rigidbody 2D")]
public sealed class Rigidbody2D : Component
{
    public RigidbodyType Type = RigidbodyType.Dynamic;

    [Range(0.01f, 1000f), Tooltip("Kilograms. Heavier bodies push lighter ones.")]
    public float Mass = 1f;

    [Range(-4f, 4f), Tooltip("1 = normal gravity, 0 = floats (top-down games).")]
    public float GravityScale = 1f;

    [Range(0f, 10f), Tooltip("Slows movement down over time (air drag).")]
    public float LinearDamping;

    [Range(0f, 10f), Tooltip("Slows spinning down over time.")]
    public float AngularDamping = 0.05f;

    [Tooltip("Never tips over or spins. Characters usually want this.")]
    public bool FreezeRotation;

    [Tooltip("Smooths movement between physics steps. Turn off for bodies you teleport every frame.")]
    public bool Interpolate = true;

    [Tooltip("For fast small bodies (bullets), so they don't pass through other moving bodies.")]
    public bool ContinuousCollision;

    internal PhysicsWorld2D? World;
    internal Vector2 PendingVelocity, PendingForce, PendingImpulse;
    internal float PendingSpin, PendingTorque;

    public bool IsKinematic => Type == RigidbodyType.Kinematic;

    /// <summary>Meters per second.</summary>
    [NotSerialized]
    public Vector2 Velocity
    {
        get => World?.GetVelocity(this) ?? PendingVelocity;
        set
        {
            if (World?.SetVelocity(this, value) != true) PendingVelocity = value;
        }
    }

    /// <summary>Radians per second, counter-clockwise.</summary>
    [NotSerialized]
    public float AngularVelocity
    {
        get => World?.GetSpin(this) ?? PendingSpin;
        set
        {
            if (World?.SetSpin(this, value) != true) PendingSpin = value;
        }
    }

    /// <summary>Pushes the body during the next physics step (newtons).</summary>
    public void AddForce(Vector2 force) => PendingForce += force;

    /// <summary>An instant kick (mass × change of velocity): jumps, explosions, hits.</summary>
    public void AddImpulse(Vector2 impulse) => PendingImpulse += impulse;

    /// <summary>Spins the body during the next physics step.</summary>
    public void AddTorque(float torque) => PendingTorque += torque;

    /// <summary>True when the body has come to rest and physics stopped simulating it.</summary>
    public bool IsSleeping => World?.IsSleeping(this) ?? false;
}

/// <summary>Details of a 2D contact, from the point of view of the component receiving it.</summary>
public sealed class Collision2D
{
    internal Collision2D(Collider2D collider, Collider2D other, Vector2 point, Vector2 normal, Vector2 relativeVelocity) =>
        (Collider, Other, Point, Normal, RelativeVelocity) = (collider, other, point, normal, relativeVelocity);

    /// <summary>Our collider that was touched.</summary>
    public Collider2D Collider { get; }
    /// <summary>The collider we touched.</summary>
    public Collider2D Other { get; }
    public Entity OtherEntity => Other.Owner;
    public Rigidbody2D? OtherRigidbody => Other.AttachedRigidbody;
    public Vector2 Point { get; }
    /// <summary>Points away from <see cref="Other"/>, towards us.</summary>
    public Vector2 Normal { get; }
    /// <summary>Our velocity minus theirs before the hit.</summary>
    public Vector2 RelativeVelocity { get; }
}

/// <summary>What a 2D ray hit.</summary>
public readonly record struct RaycastHit2D(Collider2D Collider, Vector2 Point, Vector2 Normal, float Distance)
{
    public Entity Entity => Collider.Owner;
    public Rigidbody2D? Rigidbody => Collider.AttachedRigidbody;
}
