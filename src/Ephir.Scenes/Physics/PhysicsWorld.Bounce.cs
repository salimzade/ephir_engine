using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuUtilities;

namespace Ephir.Physics;

public sealed partial class PhysicsWorld
{
    /// <summary>Slower impacts than this (m/s) don't bounce, so things come to rest.</summary>
    const float BounceThreshold = 0.5f;

    struct Bounce
    {
        public CollidablePair Pair;
        public Collider A, B;
        public Vector3 Point, Normal; // normal points from B to A
        public float Speed, Bounciness;
    }

    readonly List<Bounce> _bounces = [];

    /// <summary>
    /// Bepu's contacts only stop bodies. For bouncy pairs, remember how fast they approach before the solver stops them.
    /// This includes contacts found just before touching, because those already take the speed away.
    /// </summary>
    void RecordBounce<TManifold>(CollidablePair pair, Collider ca, Collider cb, ref TManifold manifold, Vector3 childOffset)
        where TManifold : unmanaged, IContactManifold<TManifold>
    {
        float bounciness = Math.Clamp(MathF.Max(ca.Bounciness, cb.Bounciness), 0f, 1f);
        int count = manifold.Count;
        if (bounciness <= 0 || count == 0) return;
        // The middle of the contact area: a box landing flat bounces straight up instead of off one corner.
        var offset = Vector3.Zero;
        manifold.GetContact(0, out _, out var normal, out _, out _);
        for (int i = 0; i < count; i++)
        {
            manifold.GetContact(i, out var o, out _, out _, out _);
            offset += o / count;
        }
        var point = PoseOf(pair.A).Position + childOffset + offset;
        float speed = -Vector3.Dot(PointVelocity(pair.A, point) - PointVelocity(pair.B, point), normal);
        if (speed < BounceThreshold) return;
        _bounces.Add(new Bounce { Pair = pair, A = ca, B = cb, Point = point, Normal = normal, Speed = speed, Bounciness = bounciness });
    }

    void ApplyBounces()
    {
        foreach (var b in _bounces)
        {
            float now = Vector3.Dot(PointVelocity(b.Pair.A, b.Point) - PointVelocity(b.Pair.B, b.Point), b.Normal);
            // Still approaching nearly as fast: the solver has not stopped them, so they have not met yet.
            if (-now > b.Speed * 0.9f) continue;
            float change = b.Speed * b.Bounciness - now;
            if (change <= 0) continue;
            float mass = InverseMassAt(b.Pair.A, b.Point, b.Normal) + InverseMassAt(b.Pair.B, b.Point, b.Normal);
            if (mass <= 0) continue;
            var impulse = b.Normal * (change / mass);
            Push(b.Pair.A, impulse, b.Point);
            Push(b.Pair.B, -impulse, b.Point);

            // They separate before the next step, which might never see them touch: report the contact now.
            bool ordered = b.A.PhysicsId < b.B.PhysicsId;
            var key = ordered ? new PairKey(b.A, b.B) : new PairKey(b.B, b.A);
            var normal = ordered ? b.Normal : -b.Normal;
            _contacts.TryAdd(key, new Contact { Point = b.Point, Normal = normal, RelativeVelocity = -normal * b.Speed });
        }
    }

    Vector3 PointVelocity(CollidableReference r, Vector3 point)
    {
        if (r.Mobility == CollidableMobility.Static) return Vector3.Zero;
        var body = _sim!.Bodies[r.BodyHandle];
        return body.Velocity.Linear + Vector3.Cross(body.Velocity.Angular, point - body.Pose.Position);
    }

    float InverseMassAt(CollidableReference r, Vector3 point, Vector3 normal)
    {
        if (r.Mobility != CollidableMobility.Dynamic) return 0;
        var body = _sim!.Bodies[r.BodyHandle];
        body.ComputeInverseInertia(out var inverseInertia);
        var angular = Vector3.Cross(point - body.Pose.Position, normal);
        Symmetric3x3.TransformWithoutOverlap(angular, inverseInertia, out var spin);
        return body.LocalInertia.InverseMass + Vector3.Dot(angular, spin);
    }

    void Push(CollidableReference r, Vector3 impulse, Vector3 point)
    {
        if (r.Mobility != CollidableMobility.Dynamic) return;
        var body = _sim!.Bodies[r.BodyHandle];
        body.ApplyImpulse(impulse, point - body.Pose.Position);
    }
}
