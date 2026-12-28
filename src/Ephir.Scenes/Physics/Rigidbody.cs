using System.Numerics;
using Ephir.Scenes;

namespace Ephir.Physics;

public enum RigidbodyType
{
    /// <summary>Moved by physics: gravity, collisions, forces.</summary>
    Dynamic,
    /// <summary>Moved only by your code (set its position); pushes dynamic bodies but nothing pushes it. Moving platforms, doors.</summary>
    Kinematic,
}

/// <summary>
/// Makes the entity move with physics. Its shape comes from the colliders on the entity and its children.
/// Physics runs in fixed steps in play mode; collisions are reported to the entity's components through
/// <see cref="Component.OnCollisionEnter"/> and friends.
/// </summary>
[ComponentMenu("Physics/Rigidbody")]
public sealed class Rigidbody : Component
{
    public RigidbodyType Type = RigidbodyType.Dynamic;

    [Range(0.01f, 1000f), Tooltip("Kilograms. Heavier bodies push lighter ones.")]
    public float Mass = 1f;

    [Range(-4f, 4f), Tooltip("1 = normal gravity, 0 = floats.")]
    public float GravityScale = 1f;

    [Range(0f, 1f), Tooltip("Share of the speed lost per second (air drag).")]
    public float LinearDamping = 0.02f;

    [Range(0f, 1f), Tooltip("Share of the spin lost per second.")]
    public float AngularDamping = 0.05f;

    [Tooltip("Never tips over or spins. Characters usually want this.")]
    public bool FreezeRotation;

    [Tooltip("Smooths movement between physics steps. Turn off for bodies you teleport every frame.")]
    public bool Interpolate = true;

    [Tooltip("For fast small bodies (bullets): checks the path between steps so they don't pass through thin walls.")]
    public bool ContinuousCollision;

    internal PhysicsWorld? World;
    internal Vector3 PendingVelocity, PendingAngularVelocity, PendingForce, PendingImpulse, PendingTorque;
    internal bool WakeRequested;

    public bool IsKinematic => Type == RigidbodyType.Kinematic;

    /// <summary>Meters per second. Setting it wakes the body.</summary>
    [NotSerialized]
    public Vector3 Velocity
    {
        get => World?.GetVelocity(this) ?? PendingVelocity;
        set
        {
            if (World?.SetVelocity(this, value) != true) PendingVelocity = value;
        }
    }

    /// <summary>Radians per second around each world axis.</summary>
    [NotSerialized]
    public Vector3 AngularVelocity
    {
        get => World?.GetAngularVelocity(this) ?? PendingAngularVelocity;
        set
        {
            if (World?.SetAngularVelocity(this, value) != true) PendingAngularVelocity = value;
        }
    }

    /// <summary>Pushes the body during the next physics step (newtons). Call it every FixedUpdate for a steady push.</summary>
    public void AddForce(Vector3 force) => PendingForce += force;

    /// <summary>An instant kick (newton-seconds = mass × change of velocity): jumps, explosions, hits.</summary>
    public void AddImpulse(Vector3 impulse)
    {
        if (World?.ApplyImpulse(this, impulse) != true) PendingImpulse += impulse;
    }

    /// <summary>Spins the body during the next physics step.</summary>
    public void AddTorque(Vector3 torque) => PendingTorque += torque;

    /// <summary>Moves the body to <paramref name="position"/>. Kinematic bodies travel there during the next step and push what's in the way.</summary>
    public void MovePosition(Vector3 position) => Transform.Position = position;

    public void MoveRotation(Quaternion rotation) => Transform.Rotation = rotation;

    /// <summary>True when the body has come to rest and physics stopped simulating it. Touching or moving it wakes it.</summary>
    public bool IsSleeping => World?.IsSleeping(this) ?? false;

    public void WakeUp()
    {
        WakeRequested = true;
        World?.Wake(this);
    }
}
