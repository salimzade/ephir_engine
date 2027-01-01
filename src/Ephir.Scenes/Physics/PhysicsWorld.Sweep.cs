using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;

namespace Ephir.Physics;

public sealed partial class PhysicsWorld
{
    /// <summary>
    /// Bepu 2.4 misses the triangles of a mesh when a sweep ends just behind them. Sweeps go this much further than
    /// asked, and hits beyond the asked length are dropped.
    /// </summary>
    const float SweepReserve = 1f;

    /// <summary>
    /// Moves an upright capsule along <paramref name="motion"/> and reports the first thing it touches. Colliders it
    /// already overlaps are skipped. <paramref name="ignore"/>: the moving body itself.
    /// </summary>
    internal bool SweepCapsule(Vector3 center, float radius, float height, Vector3 motion, out RaycastHit hit, int layer, Rigidbody? ignore)
    {
        hit = default;
        float length = motion.Length();
        if (length < 1e-6f) return false;
        SyncForQuery();
        var handler = new SweepHandler(this, layer, ignore, length);
        var direction = motion / length;
        _sim!.Sweep(new Capsule(radius, MathF.Max(1e-4f, height - 2 * radius)), new RigidPose(center, Quaternion.Identity),
            new BodyVelocity(direction, Vector3.Zero), length + SweepReserve, _pool!, ref handler);
        if (handler.Best is null) return false;
        var normal = SafeNormalize(handler.Normal);
        if (Vector3.Dot(normal, direction) > 0) normal = -normal; // always against the motion
        hit = new RaycastHit(handler.Best, handler.Point, normal, handler.BestT);
        return true;
    }

    struct SweepHandler(PhysicsWorld world, int layer, Rigidbody? ignore, float length) : ISweepHitHandler
    {
        public Collider? Best;
        public float BestT = float.MaxValue;
        public Vector3 Point, Normal;

        bool Blocks(Collider? c) =>
            c is { IsTrigger: false } && world.LayersCollide(layer, c.Layer) && (ignore is null || c.AttachedRigidbody != ignore);

        public bool AllowTest(CollidableReference collidable) => !world.IsSingle(collidable) || Blocks(world.ColliderOf(collidable, 0));

        public bool AllowTest(CollidableReference collidable, int child) => Blocks(world.ColliderOf(collidable, child));

        public void OnHit(ref float maximumT, float t, in Vector3 hitLocation, in Vector3 hitNormal, CollidableReference collidable)
        {
            if (t >= BestT || t > length) return;
            Best = world.ColliderOf(collidable, 0);
            (BestT, Point, Normal) = (t, hitLocation, hitNormal);
            maximumT = t + SweepReserve;
        }

        public void OnHitAtZeroT(ref float maximumT, CollidableReference collidable) { }
    }
}
