using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;
using BepuPhysics.Trees;
using BepuUtilities;
using BepuUtilities.Memory;
using Ephir.Scenes;

namespace Ephir.Physics;

/// <summary>
/// A copy of some standing colliders in a physics world of its own, taken on the main thread and then asked about rays
/// and boxes from one other thread while the scene goes on (building a nav mesh in the background). It never moves.
/// </summary>
internal sealed class StaticSnapshot : IDisposable
{
    readonly record struct Item(ShapeSpec Spec, Vector3 Position, Quaternion Rotation);

    readonly List<Item> _items = [];
    BufferPool? _pool;
    Simulation? _sim;

    /// <summary>Colliders copied.</summary>
    public int Count => _items.Count;

    /// <summary>Copies the colliders' shapes and places. Main thread only; cheap: the physics world is made on first use.</summary>
    public static StaticSnapshot Capture(IEnumerable<Collider> colliders)
    {
        var snapshot = new StaticSnapshot();
        foreach (var c in colliders)
            snapshot._items.Add(new Item(c.WorldShape(Vector3.Abs(c.Transform.LossyScale)), c.WorldCenter, c.Transform.Rotation));
        return snapshot;
    }

    Simulation Sim
    {
        get
        {
            if (_sim is not null) return _sim;
            _pool = new BufferPool();
            _sim = Simulation.Create(_pool, new NoContacts(), new NoMotion(), new SolveDescription(1, 1));
            foreach (var item in _items)
            {
                var spec = item.Spec;
                var offset = Vector3.Zero;
                TypedIndex shape = spec.Type switch
                {
                    ShapeType.Box => _sim.Shapes.Add(new Box(spec.Size.X, spec.Size.Y, spec.Size.Z)),
                    ShapeType.Sphere => _sim.Shapes.Add(new Sphere(spec.Size.X)),
                    ShapeType.Hull => _sim.Shapes.Add(PhysicsWorld.MakeHull(spec, _pool, out offset)),
                    ShapeType.Mesh => _sim.Shapes.Add(PhysicsWorld.MakeMesh(spec, _pool)),
                    _ => _sim.Shapes.Add(new Capsule(spec.Size.X, spec.Size.Y)),
                };
                _sim.Statics.Add(new StaticDescription(item.Position + Vector3.Transform(offset, item.Rotation), item.Rotation, shape));
            }
            return _sim;
        }
    }

    /// <summary>Every hit along the ray, nearest first: distance and surface normal.</summary>
    public void RaycastAll(Vector3 origin, Vector3 direction, float maxDistance, List<(float Distance, Vector3 Normal)> hits)
    {
        hits.Clear();
        var handler = new RayHits(hits);
        Sim.RayCast(origin, Vector3.Normalize(direction), maxDistance, ref handler);
        hits.Sort((a, b) => a.Distance.CompareTo(b.Distance));
    }

    /// <summary>True when a box of full <paramref name="size"/> touches any of the colliders.</summary>
    public bool Overlaps(Vector3 center, Vector3 size)
    {
        var sim = Sim;
        var handler = new AnyHit();
        sim.Sweep(new Box(MathF.Max(1e-4f, size.X), MathF.Max(1e-4f, size.Y), MathF.Max(1e-4f, size.Z)), new RigidPose(center),
            new BodyVelocity(new Vector3(0, 1, 0), Vector3.Zero), 1e-5f, _pool!, ref handler);
        return handler.Found;
    }

    public void Dispose()
    {
        _sim?.Dispose();
        _pool?.Clear();
        (_sim, _pool) = (null, null);
    }

    struct RayHits(List<(float, Vector3)> hits) : IRayHitHandler
    {
        public bool AllowTest(CollidableReference collidable) => true;
        public bool AllowTest(CollidableReference collidable, int childIndex) => true;

        public void OnRayHit(in RayData ray, ref float maximumT, float t, in Vector3 normal, CollidableReference collidable, int childIndex) =>
            hits.Add((t, normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : Vector3.UnitY));
    }

    struct AnyHit : ISweepHitHandler
    {
        public bool Found;
        public bool AllowTest(CollidableReference collidable) => !Found;
        public bool AllowTest(CollidableReference collidable, int child) => !Found;
        public void OnHit(ref float maximumT, float t, in Vector3 hitLocation, in Vector3 hitNormal, CollidableReference collidable) => Found = true;
        public void OnHitAtZeroT(ref float maximumT, CollidableReference collidable) => Found = true;
    }

    struct NoContacts : INarrowPhaseCallbacks
    {
        public void Initialize(Simulation simulation) { }
        public bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float speculativeMargin) => false;
        public bool AllowContactGeneration(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB) => false;

        public bool ConfigureContactManifold<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold, out PairMaterialProperties pairMaterial)
            where TManifold : unmanaged, IContactManifold<TManifold>
        {
            pairMaterial = default;
            return false;
        }

        public bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB, ref ConvexContactManifold manifold) => false;
        public void Dispose() { }
    }

    struct NoMotion : IPoseIntegratorCallbacks
    {
        public readonly AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;
        public readonly bool AllowSubstepsForUnconstrainedBodies => false;
        public readonly bool IntegrateVelocityForKinematics => false;
        public void Initialize(Simulation simulation) { }
        public void PrepareForIntegration(float dt) { }

        public void IntegrateVelocity(Vector<int> bodyIndices, Vector3Wide position, QuaternionWide orientation, BodyInertiaWide localInertia,
            Vector<int> integrationMask, int workerIndex, Vector<float> dt, ref BodyVelocityWide velocity) { }
    }
}
