using System.Numerics;
using Ephir.Scenes;

namespace Ephir.Physics;

/// <summary>
/// Ties this entity's <see cref="Rigidbody"/> to another body, or to a fixed point in the world when
/// <see cref="ConnectedTo"/> is empty. The bodies keep the arrangement they have when play starts (or when the joint is
/// added). Remove or disable the joint to break it.
/// </summary>
public abstract class Joint : Component
{
    static int _nextId;
    internal readonly int JointId = Interlocked.Increment(ref _nextId);

    [Tooltip("The entity to attach to; it (or a parent) needs a Rigidbody. Empty: a fixed point in the world.")]
    public Entity? ConnectedTo;

    [Tooltip("Where the joint sits, in this entity's local space.")]
    public Vector3 Anchor;

    [Tooltip("Let the two connected bodies collide with each other.")]
    public bool CollideConnected;

    /// <summary>The body this joint moves: on this entity or a parent.</summary>
    public Rigidbody? Body => Of(Entity);

    /// <summary>The body at the other end, or null for the world.</summary>
    public Rigidbody? ConnectedBody => ConnectedTo is { IsDestroyed: false } e ? Of(e) : null;

    /// <summary>Where the joint is in the world.</summary>
    public Vector3 WorldAnchor => Vector3.Transform(Anchor, Transform.WorldMatrix);

    static Rigidbody? Of(Entity entity)
    {
        for (var e = entity; e is not null; e = e.Parent)
            if (e.GetComponent<Rigidbody>() is { Enabled: true } rb) return rb;
        return null;
    }

    /// <summary>Changes when a setting does, so the joint is rebuilt.</summary>
    internal abstract int SettingsHash { get; }
}

/// <summary>Glues two bodies together.</summary>
[ComponentMenu("Physics/Fixed Joint")]
public sealed class FixedJoint : Joint
{
    internal override int SettingsHash => 0;
}

/// <summary>Holds two bodies together at a point they can turn around freely: chains, ragdolls, lamps.</summary>
[ComponentMenu("Physics/Ball Joint")]
public sealed class BallJoint : Joint
{
    internal override int SettingsHash => 0;
}

/// <summary>Turns around one axis: doors, wheels, levers.</summary>
[ComponentMenu("Physics/Hinge Joint")]
public sealed class HingeJoint : Joint
{
    [Tooltip("The axis to turn around, in this entity's local space.")]
    public Vector3 Axis = Vector3.UnitY;

    [Tooltip("Stop turning at Min Angle and Max Angle.")]
    public bool UseLimits;
    [Range(-180f, 0f), Tooltip("Degrees from the starting angle.")] public float MinAngle = -90f;
    [Range(0f, 180f), Tooltip("Degrees from the starting angle.")] public float MaxAngle = 90f;

    [Tooltip("Degrees per second the motor turns at. Needs Motor Torque.")] public float MotorSpeed;
    [Range(0f, 10000f), Tooltip("How strongly the motor turns. 0 = no motor.")] public float MotorTorque;

    internal override int SettingsHash => HashCode.Combine(Axis, UseLimits, MinAngle, MaxAngle, MotorSpeed, MotorTorque);
}

/// <summary>Slides along one axis without turning: drawers, pistons, lifts.</summary>
[ComponentMenu("Physics/Slider Joint")]
public sealed class SliderJoint : Joint
{
    [Tooltip("The direction to slide in, in this entity's local space.")]
    public Vector3 Axis = Vector3.UnitX;

    [Tooltip("Stop sliding at Min Distance and Max Distance.")]
    public bool UseLimits;
    [Tooltip("Meters from the starting position.")] public float MinDistance = -1f;
    [Tooltip("Meters from the starting position.")] public float MaxDistance = 1f;

    [Tooltip("Meters per second the motor moves at. Needs Motor Force.")] public float MotorSpeed;
    [Range(0f, 100000f), Tooltip("How strongly the motor pushes. 0 = no motor.")] public float MotorForce;

    internal override int SettingsHash => HashCode.Combine(Axis, UseLimits, MinDistance, MaxDistance, MotorSpeed, MotorForce);
}

/// <summary>Keeps two points a distance apart: a stiff rod, a spring, or a rope that only pulls.</summary>
[ComponentMenu("Physics/Distance Joint")]
public sealed class DistanceJoint : Joint
{
    [Tooltip("The other end, in the connected entity's local space (world space without one).")]
    public Vector3 ConnectedAnchor;

    [Range(0f, 100f), Tooltip("Meters. 0 = the distance when play starts.")]
    public float Distance;

    [Tooltip("Only stops the ends from moving further apart, like a rope.")]
    public bool Rope;

    [Range(0.1f, 30f), Tooltip("Swings per second: 1 is a soft spring, 30 a stiff rod.")]
    public float Stiffness = 30f;

    [Range(0f, 2f), Tooltip("0 = swings for long, 1 = settles at once.")]
    public float Damping = 1f;

    internal override int SettingsHash => HashCode.Combine(ConnectedAnchor, Distance, Rope, Stiffness, Damping);
}
