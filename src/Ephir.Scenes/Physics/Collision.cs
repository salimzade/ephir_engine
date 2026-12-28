using System.Numerics;
using Ephir.Scenes;

namespace Ephir.Physics;

/// <summary>Details of a contact, from the point of view of the component receiving it.</summary>
public sealed class Collision
{
    internal Collision(Collider collider, Collider other, Vector3 point, Vector3 normal, Vector3 relativeVelocity)
    {
        Collider = collider;
        Other = other;
        Point = point;
        Normal = normal;
        RelativeVelocity = relativeVelocity;
    }

    /// <summary>Our collider that was touched.</summary>
    public Collider Collider { get; }
    /// <summary>The collider we touched.</summary>
    public Collider Other { get; }
    public Entity OtherEntity => Other.Owner;
    public Rigidbody? OtherRigidbody => Other.AttachedRigidbody;
    /// <summary>A contact point in world space.</summary>
    public Vector3 Point { get; }
    /// <summary>Points away from <see cref="Other"/>, towards us.</summary>
    public Vector3 Normal { get; }
    /// <summary>Our velocity minus theirs when the contact was found.</summary>
    public Vector3 RelativeVelocity { get; }
}

/// <summary>What a ray hit.</summary>
public readonly record struct RaycastHit(Collider Collider, Vector3 Point, Vector3 Normal, float Distance)
{
    public Entity Entity => Collider.Owner;
    public Rigidbody? Rigidbody => Collider.AttachedRigidbody;
}

/// <summary>Helpers for layer masks: <c>Layers.Mask(0, 3)</c> means "layers 0 and 3".</summary>
public static class Layers
{
    public const int All = ~0;
    public static int Mask(params int[] layers) => layers.Aggregate(0, (mask, l) => mask | (1 << l));
}
