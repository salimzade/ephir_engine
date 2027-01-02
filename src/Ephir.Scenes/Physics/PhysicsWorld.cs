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
/// A scene's 3D physics (BepuPhysics). It mirrors the scene's <see cref="Rigidbody"/> and <see cref="Collider"/>
/// components: each fixed step it picks up added, removed, moved and resized ones, simulates, writes the bodies'
/// new positions back to their transforms and reports collisions. Scripts reach it as <c>Physics</c>.
/// </summary>
public sealed partial class PhysicsWorld : IDisposable
{
    /// <summary>Contacts closer than this count as touching (speculative contacts further apart don't).</summary>
    const float TouchSlop = 0.01f;
    const float QueryDistance = 10000f;

    readonly Scene _scene;
    BufferPool? _pool;
    Simulation? _sim;
    readonly uint[] _layerMasks = Enumerable.Repeat(uint.MaxValue, 32).ToArray();
    int _generation;
    long _syncedFrame = -1;

    internal PhysicsWorld(Scene scene)
    {
        _scene = scene;
        PhysicsSettings.Current.ApplyTo(this);
    }

    /// <summary>Meters per second squared. Default: earth gravity, down.</summary>
    public Vector3 Gravity { get; set; } = new(0, -9.81f, 0);

    /// <summary>Number of simulated bodies and static colliders (for stats).</summary>
    public int BodyCount => _bodies.Count;
    public int StaticCount => _statics.Count;

    // ---------------------------------------------------------------- layers

    /// <summary>Stops (or restores) collisions between colliders on layers <paramref name="a"/> and <paramref name="b"/>.</summary>
    public void IgnoreLayerCollision(int a, int b, bool ignore = true)
    {
        if ((uint)a > 31 || (uint)b > 31) throw new ArgumentOutOfRangeException(nameof(a), "Layers are 0 to 31.");
        if (ignore)
        {
            _layerMasks[a] &= ~(1u << b);
            _layerMasks[b] &= ~(1u << a);
        }
        else
        {
            _layerMasks[a] |= 1u << b;
            _layerMasks[b] |= 1u << a;
        }
    }

    public bool LayersCollide(int a, int b) => (_layerMasks[a & 31] & (1u << (b & 31))) != 0;

    // ---------------------------------------------------------------- mirrored state

    sealed class BodyState
    {
        public required Rigidbody Rigidbody;
        public BodyHandle Handle;
        public TypedIndex Shape;
        public bool IsCompound, Kinematic;
        /// <summary>From the entity's origin to the body's center of mass, in the body's frame.</summary>
        public Vector3 Center;
        public readonly List<Collider> Colliders = [];
        /// <summary>Each collider's center relative to the center of mass, in the body's frame.</summary>
        public readonly List<Vector3> ChildOffsets = [];
        public int Key, Seen;
        public Vector3 LastPosition;
        public Quaternion LastRotation;
        public RigidPose Previous, Current;
        public float GravityScale, LinearDamping, AngularDamping;
    }

    sealed class StaticState
    {
        public required Collider Collider;
        public StaticHandle Handle;
        public TypedIndex Shape;
        public ShapeSpec Spec;
        /// <summary>From the collider's center to the middle of its shape, in the collider's frame (hulls only).</summary>
        public Vector3 Offset;
        public Vector3 Position;
        public Quaternion Rotation;
        public int Seen;
    }

    readonly Dictionary<Rigidbody, BodyState> _bodies = [];
    readonly Dictionary<Collider, StaticState> _statics = [];
    BodyState?[] _bodyByHandle = new BodyState?[64];
    StaticState?[] _staticByHandle = new StaticState?[64];

    readonly Dictionary<Rigidbody, List<Collider>> _gatheredBodies = [];
    readonly List<Collider> _gatheredStatics = [];
    readonly Stack<List<Collider>> _listPool = new();
    readonly List<(ShapeSpec Spec, Vector3 Position, Quaternion Rotation)> _children = [];

    readonly record struct PairKey(Collider A, Collider B);

    struct Contact
    {
        public Vector3 Point, Normal; // normal points from B to A
        public Vector3 RelativeVelocity; // A's velocity minus B's, before the contact was solved
        public bool Trigger;
    }

    Dictionary<PairKey, Contact> _contacts = [], _previousContacts = [];

    BodyState? BodyOf(BodyHandle h) => (uint)h.Value < (uint)_bodyByHandle.Length ? _bodyByHandle[h.Value] : null;
    StaticState? StaticOf(StaticHandle h) => (uint)h.Value < (uint)_staticByHandle.Length ? _staticByHandle[h.Value] : null;

    void EnsureSimulation()
    {
        if (_sim is not null) return;
        _pool = new BufferPool();
        _sim = Simulation.Create(_pool, new NarrowPhaseCallbacks(this), new IntegratorCallbacks(this), new SolveDescription(8, 1));
    }

    // ---------------------------------------------------------------- stepping

    /// <summary>Picks up scene changes, simulates <paramref name="dt"/> seconds, writes positions back and sends collision events.</summary>
    internal void Step(float dt)
    {
        Gather();
        if (_sim is null && _gatheredBodies.Count == 0 && _gatheredStatics.Count == 0 && _contacts.Count == 0) return;
        Sync(dt);
        SyncJoints();
        _bounces.Clear();
        (_previousContacts, _contacts) = (_contacts, _previousContacts);
        _contacts.Clear();
        _sim!.Timestep(dt);
        ApplyBounces();
        KeepSleepingContacts();
        foreach (var st in _bodies.Values)
        {
            var pose = _sim.Bodies[st.Handle].Pose;
            st.Previous = st.Current;
            st.Current = pose;
            if (!st.Kinematic) WriteTransform(st, pose);
        }
        _syncedFrame = Frame;
        DispatchEvents();
    }

    /// <summary>Places interpolated bodies between their last two physics poses (<paramref name="alpha"/> 0..1).</summary>
    internal void Interpolate(float alpha)
    {
        if (_sim is null) return;
        foreach (var st in _bodies.Values)
        {
            if (st.Kinematic || !st.Rigidbody.Interpolate || st.Rigidbody.Entity.IsDestroyed) continue;
            // A script moved it since physics last wrote it (a teleport): keep that; the next step moves the body there.
            var t = st.Rigidbody.Transform;
            if (t.Position != st.LastPosition || t.Rotation != st.LastRotation) continue;
            var pose = new RigidPose(
                Vector3.Lerp(st.Previous.Position, st.Current.Position, alpha),
                Quaternion.Slerp(st.Previous.Orientation, st.Current.Orientation, alpha));
            WriteTransform(st, pose);
        }
    }

    long Frame => _scene.Game?.Time.FrameCount ?? -2;

    int _batchDepth;
    bool _batchSynced;

    /// <summary>
    /// Runs many queries against one snapshot of the scene (building a navigation grid, say): the scene is mirrored
    /// once instead of before every query in edit mode. Dispose to end it.
    /// </summary>
    public QueryBatch BeginQueries()
    {
        if (_batchDepth++ == 0) _batchSynced = false; // a batch always starts from a fresh snapshot
        return new QueryBatch(this);
    }

    public readonly struct QueryBatch(PhysicsWorld world) : IDisposable
    {
        public void Dispose()
        {
            if (world._batchDepth > 0) world._batchDepth--;
        }
    }

    /// <summary>Makes queries see the scene as it is now (in edit mode, or after scripts moved things this frame).</summary>
    void SyncForQuery()
    {
        if (_batchDepth > 0)
        {
            if (_sim is not null && _batchSynced) return;
        }
        else if (_scene.IsPlaying && _sim is not null && _syncedFrame == Frame) return;
        _batchSynced = _batchDepth > 0;
        Gather();
        Sync(0);
        _syncedFrame = Frame;
    }

    void WriteTransform(BodyState st, RigidPose pose)
    {
        var t = st.Rigidbody.Transform;
        var rotation = pose.Orientation;
        t.Position = pose.Position - Vector3.Transform(st.Center, rotation);
        if (!st.Rigidbody.FreezeRotation && MathF.Abs(Quaternion.Dot(t.Rotation, rotation)) < 0.9999999f) t.Rotation = rotation;
        st.LastPosition = t.Position;
        st.LastRotation = t.Rotation;
    }

    // ---------------------------------------------------------------- mirroring the scene

    void Gather()
    {
        foreach (var list in _gatheredBodies.Values)
        {
            list.Clear();
            _listPool.Push(list);
        }
        _gatheredBodies.Clear();
        _gatheredStatics.Clear();
        foreach (var collider in _scene.ComponentsOf<Collider>())
        {
            if (!collider.IsActive || !collider.HasShape) continue;
            if (collider.AttachedRigidbody is { } rb)
            {
                if (!_gatheredBodies.TryGetValue(rb, out var list))
                    _gatheredBodies[rb] = list = _listPool.Count > 0 ? _listPool.Pop() : [];
                list.Add(collider);
            }
            else _gatheredStatics.Add(collider);
        }
    }

    void Sync(float dt)
    {
        EnsureSimulation();
        _generation++;
        foreach (var (rb, colliders) in _gatheredBodies) SyncBody(rb, colliders, dt);
        foreach (var collider in _gatheredStatics) SyncStatic(collider);

        List<Rigidbody>? goneBodies = null;
        foreach (var (rb, st) in _bodies)
            if (st.Seen != _generation) (goneBodies ??= []).Add(rb);
        if (goneBodies is not null)
            foreach (var rb in goneBodies) RemoveBody(rb);

        List<Collider>? goneStatics = null;
        foreach (var (c, st) in _statics)
            if (st.Seen != _generation) (goneStatics ??= []).Add(c);
        if (goneStatics is not null)
            foreach (var c in goneStatics) RemoveStatic(c);
    }

    void SyncBody(Rigidbody rb, List<Collider> colliders, float dt)
    {
        var sim = _sim!;
        var t = rb.Transform;
        var position = t.Position;
        var rotation = t.Rotation;

        // Collider poses relative to the body, from local transforms only so they stay exactly the same while it moves.
        _children.Clear();
        var bodyScale = Matrix4x4.CreateScale(rb.Transform.LossyScale);
        var key = new HashCode();
        key.Add(rb.Type);
        key.Add(rb.Mass);
        key.Add(rb.FreezeRotation);
        key.Add(rb.ContinuousCollision);
        foreach (var c in colliders)
        {
            var relative = Matrix4x4.Identity;
            var relativeRotation = Quaternion.Identity;
            for (var e = c.Entity; e != rb.Entity && e is not null; e = e.Parent)
            {
                relative *= e.Transform.LocalMatrix;
                relativeRotation = e.Transform.LocalRotation * relativeRotation;
            }
            var spec = c.WorldShape(Vector3.Abs(c.Transform.LossyScale));
            var local = Vector3.Transform(c.Center, relative * bodyScale);
            _children.Add((spec, local, relativeRotation));
            key.Add(spec);
            key.Add(local);
            key.Add(relativeRotation);
        }
        int hash = key.ToHashCode();

        if (!_bodies.TryGetValue(rb, out var st) || st.Key != hash || st.Colliders.Count != colliders.Count)
        {
            st = CreateBody(rb, colliders, position, rotation, st);
            st.Key = hash;
        }
        st.Seen = _generation;
        st.GravityScale = rb.GravityScale;
        st.LinearDamping = rb.LinearDamping;
        st.AngularDamping = rb.AngularDamping;
        st.Colliders.Clear();
        st.Colliders.AddRange(colliders);

        var body = sim.Bodies[st.Handle];
        var target = new RigidPose(position + Vector3.Transform(st.Center, rotation), rotation);
        if (st.Kinematic)
        {
            // Kinematic bodies follow their transform; moving by velocity lets them push dynamic bodies properly.
            var delta = target.Position - body.Pose.Position;
            if (dt > 0 && delta.LengthSquared() < 25f)
            {
                body.Velocity.Linear = delta / dt;
                body.Velocity.Angular = AngularVelocityBetween(body.Pose.Orientation, rotation, dt);
                if (body.Velocity.Linear != Vector3.Zero || body.Velocity.Angular != Vector3.Zero) body.Awake = true;
            }
            else if (delta != Vector3.Zero || body.Pose.Orientation != rotation)
            {
                body.Pose = target;
                body.Velocity = default;
                sim.Bodies.UpdateBounds(st.Handle);
            }
        }
        else
        {
            // Something other than physics moved the entity (a script or the editor): teleport the body there.
            if (position != st.LastPosition || rotation != st.LastRotation)
            {
                body.Pose = target;
                body.Awake = true;
                sim.Bodies.UpdateBounds(st.Handle);
                st.Previous = st.Current = target;
                st.LastPosition = position;
                st.LastRotation = rotation;
            }
            if (dt > 0)
            {
                var impulse = rb.PendingForce * dt + rb.PendingImpulse;
                var angular = rb.PendingTorque * dt;
                rb.PendingForce = rb.PendingImpulse = rb.PendingTorque = Vector3.Zero;
                if (impulse != Vector3.Zero)
                {
                    body.ApplyLinearImpulse(impulse);
                    body.Awake = true;
                }
                if (angular != Vector3.Zero && !rb.FreezeRotation)
                {
                    body.ApplyAngularImpulse(angular);
                    body.Awake = true;
                }
            }
        }
        if (rb.WakeRequested)
        {
            body.Awake = true;
            rb.WakeRequested = false;
        }
    }

    static Vector3 AngularVelocityBetween(Quaternion from, Quaternion to, float dt)
    {
        var delta = Quaternion.Normalize(to * Quaternion.Conjugate(from));
        if (delta.W < 0) delta = -delta;
        float sinHalf = new Vector3(delta.X, delta.Y, delta.Z).Length();
        if (sinHalf < 1e-6f) return Vector3.Zero;
        float angle = 2f * MathF.Atan2(sinHalf, delta.W);
        return new Vector3(delta.X, delta.Y, delta.Z) / sinHalf * (angle / dt);
    }

    BodyState CreateBody(Rigidbody rb, List<Collider> colliders, Vector3 position, Quaternion rotation, BodyState? old)
    {
        var sim = _sim!;
        var velocity = new BodyVelocity(rb.PendingVelocity, rb.PendingAngularVelocity);
        rb.PendingVelocity = rb.PendingAngularVelocity = Vector3.Zero;
        if (old is not null)
        {
            velocity = sim.Bodies[old.Handle].Velocity;
            RemoveBody(rb);
        }

        bool kinematic = rb.IsKinematic;
        float mass = MathF.Max(0.001f, rb.Mass);
        var st = new BodyState { Rigidbody = rb, Kinematic = kinematic };
        BodyInertia inertia = default;
        var first = _children[0];
        if (_children.Count == 1 && first.Position == Vector3.Zero && first.Rotation == Quaternion.Identity)
        {
            (st.Shape, inertia, st.Center) = AddShape(first.Spec, mass);
            st.ChildOffsets.Add(Vector3.Zero);
        }
        else
        {
            // CompoundBuilder is a struct: keep it in one variable and pass it by reference.
            var builder = new CompoundBuilder(_pool!, sim.Shapes, _children.Count);
            float totalVolume = MathF.Max(1e-9f, _children.Sum(c => c.Spec.Volume));
            var middles = new List<Vector3>();
            foreach (var (spec, origin, localRotation) in _children)
            {
                var local = origin;
                ConvexHull hull = default;
                if (spec.Type == ShapeType.Hull)
                {
                    hull = MakeHull(spec, out var offset);
                    local += Vector3.Transform(offset, localRotation);
                }
                middles.Add(local);
                var pose = new RigidPose(local, localRotation);
                float weight = mass * MathF.Max(1e-9f, spec.Volume) / totalVolume;
                switch (spec.Type)
                {
                    case ShapeType.Box: AddChild(ref builder, new Box(spec.Size.X, spec.Size.Y, spec.Size.Z), pose, weight, kinematic); break;
                    case ShapeType.Sphere: AddChild(ref builder, new Sphere(spec.Size.X), pose, weight, kinematic); break;
                    case ShapeType.Hull: AddChild(ref builder, hull, pose, weight, kinematic); break;
                    default: AddChild(ref builder, new Capsule(spec.Size.X, spec.Size.Y), pose, weight, kinematic); break;
                }
            }
            Buffer<CompoundChild> children;
            Vector3 center;
            if (kinematic) builder.BuildKinematicCompound(out children, out center);
            else builder.BuildDynamicCompound(out children, out inertia, out center);
            builder.Dispose();
            st.Shape = sim.Shapes.Add(new Compound(children));
            st.IsCompound = true;
            st.Center = center;
            foreach (var middle in middles) st.ChildOffsets.Add(middle - center);
        }
        if (rb.FreezeRotation) inertia.InverseInertiaTensor = default;

        var bodyPose = new RigidPose(position + Vector3.Transform(st.Center, rotation), rotation);
        var collidable = rb.ContinuousCollision
            ? new CollidableDescription(st.Shape, ContinuousDetection.Continuous(1e-3f, 1e-3f))
            : new CollidableDescription(st.Shape);
        var activity = new BodyActivityDescription(0.01f, 32);
        var description = kinematic
            ? BodyDescription.CreateKinematic(bodyPose, velocity, collidable, activity)
            : BodyDescription.CreateDynamic(bodyPose, velocity, inertia, collidable, activity);
        st.Handle = sim.Bodies.Add(description);
        st.Previous = st.Current = bodyPose;
        st.LastPosition = position;
        st.LastRotation = rotation;
        Register(ref _bodyByHandle, st.Handle.Value, st);
        _bodies[rb] = st;
        rb.World = this;
        return st;
    }

    static void AddChild<TShape>(ref CompoundBuilder builder, TShape shape, RigidPose pose, float weight, bool kinematic)
        where TShape : unmanaged, IConvexShape
    {
        if (kinematic) builder.AddForKinematic(shape, pose, weight);
        else builder.Add(shape, pose, weight);
    }

    ConvexHull MakeHull(ShapeSpec spec, out Vector3 middle) => MakeHull(spec, _pool!, out middle);

    Mesh MakeMesh(ShapeSpec spec) => MakeMesh(spec, _pool!);

    internal static ConvexHull MakeHull(ShapeSpec spec, BufferPool pool, out Vector3 middle) =>
        new(spec.Mesh!.HullPoints.Select(p => p * spec.Size).ToArray(), pool, out middle);

    internal static Mesh MakeMesh(ShapeSpec spec, BufferPool pool)
    {
        var _pool = pool;
        var corners = spec.Mesh!.Triangles;
        _pool.Take<Triangle>(corners.Length / 3, out var triangles);
        // Bepu's fronts are clockwise, ours counter-clockwise; mirroring turns them around once more.
        bool mirrored = spec.Size.X * spec.Size.Y * spec.Size.Z < 0;
        for (int i = 0; i < triangles.Length; i++)
        {
            Vector3 a = corners[i * 3] * spec.Size, b = corners[i * 3 + 1] * spec.Size, c = corners[i * 3 + 2] * spec.Size;
            triangles[i] = mirrored ? new Triangle(a, b, c) : new Triangle(a, c, b);
        }
        return new Mesh(triangles, Vector3.One, _pool);
    }

    /// <summary>Adds a shape. Offset: where its middle is, seen from the collider's center (Bepu moves hulls to their center of mass).</summary>
    (TypedIndex Shape, BodyInertia Inertia, Vector3 Offset) AddShape(ShapeSpec spec, float mass)
    {
        var shapes = _sim!.Shapes;
        switch (spec.Type)
        {
            case ShapeType.Box:
            {
                var box = new Box(spec.Size.X, spec.Size.Y, spec.Size.Z);
                return (shapes.Add(box), box.ComputeInertia(mass), Vector3.Zero);
            }
            case ShapeType.Sphere:
            {
                var sphere = new Sphere(spec.Size.X);
                return (shapes.Add(sphere), sphere.ComputeInertia(mass), Vector3.Zero);
            }
            case ShapeType.Hull:
            {
                var hull = MakeHull(spec, out var offset);
                return (shapes.Add(hull), hull.ComputeInertia(mass), offset);
            }
            case ShapeType.Mesh: return (shapes.Add(MakeMesh(spec)), default, Vector3.Zero);
            default:
            {
                var capsule = new Capsule(spec.Size.X, spec.Size.Y);
                return (shapes.Add(capsule), capsule.ComputeInertia(mass), Vector3.Zero);
            }
        }
    }

    void RemoveBody(Rigidbody rb)
    {
        if (!_bodies.Remove(rb, out var st)) return;
        RemoveJointsOf(st);
        _sim!.Bodies.Remove(st.Handle);
        if (st.IsCompound) _sim.Shapes.RecursivelyRemoveAndDispose(st.Shape, _pool!);
        else _sim.Shapes.RemoveAndDispose(st.Shape, _pool!);
        _bodyByHandle[st.Handle.Value] = null;
        if (rb.World == this) rb.World = null;
    }

    void SyncStatic(Collider collider)
    {
        var sim = _sim!;
        var spec = collider.WorldShape(Vector3.Abs(collider.Transform.LossyScale));
        var position = collider.WorldCenter;
        var rotation = collider.Transform.Rotation;
        StaticDescription Describe(StaticState s) => new(position + Vector3.Transform(s.Offset, rotation), rotation, s.Shape);
        if (!_statics.TryGetValue(collider, out var st))
        {
            st = new StaticState { Collider = collider, Spec = spec, Position = position, Rotation = rotation };
            (st.Shape, _, st.Offset) = AddShape(spec, 1);
            st.Handle = sim.Statics.Add(Describe(st));
            Register(ref _staticByHandle, st.Handle.Value, st);
            _statics[collider] = st;
        }
        else if (st.Spec != spec)
        {
            sim.Shapes.RemoveAndDispose(st.Shape, _pool!);
            (st.Shape, _, st.Offset) = AddShape(spec, 1);
            st.Spec = spec;
            (st.Position, st.Rotation) = (position, rotation);
            sim.Statics.ApplyDescription(st.Handle, Describe(st));
        }
        else if (st.Position != position || st.Rotation != rotation)
        {
            (st.Position, st.Rotation) = (position, rotation);
            sim.Statics.ApplyDescription(st.Handle, Describe(st));
        }
        st.Seen = _generation;
    }

    void RemoveStatic(Collider collider)
    {
        if (!_statics.Remove(collider, out var st)) return;
        _sim!.Statics.Remove(st.Handle);
        _sim.Shapes.RemoveAndDispose(st.Shape, _pool!);
        _staticByHandle[st.Handle.Value] = null;
    }

    static void Register<T>(ref T?[] table, int index, T value) where T : class
    {
        if (index >= table.Length) Array.Resize(ref table, Math.Max(index + 1, table.Length * 2));
        table[index] = value;
    }

    // ---------------------------------------------------------------- rigidbody access

    internal Vector3? GetVelocity(Rigidbody rb) => _bodies.TryGetValue(rb, out var st) ? _sim!.Bodies[st.Handle].Velocity.Linear : null;
    internal Vector3? GetAngularVelocity(Rigidbody rb) => _bodies.TryGetValue(rb, out var st) ? _sim!.Bodies[st.Handle].Velocity.Angular : null;

    internal bool SetVelocity(Rigidbody rb, Vector3 v)
    {
        if (!_bodies.TryGetValue(rb, out var st)) return false;
        var body = _sim!.Bodies[st.Handle];
        body.Velocity.Linear = v;
        if (v != Vector3.Zero) body.Awake = true;
        return true;
    }

    internal bool SetAngularVelocity(Rigidbody rb, Vector3 v)
    {
        if (!_bodies.TryGetValue(rb, out var st)) return false;
        var body = _sim!.Bodies[st.Handle];
        body.Velocity.Angular = rb.FreezeRotation ? Vector3.Zero : v;
        if (v != Vector3.Zero) body.Awake = true;
        return true;
    }

    internal bool ApplyImpulse(Rigidbody rb, Vector3 impulse)
    {
        if (!_bodies.TryGetValue(rb, out var st) || st.Kinematic) return false;
        var body = _sim!.Bodies[st.Handle];
        body.ApplyLinearImpulse(impulse);
        body.Awake = true;
        return true;
    }

    internal bool IsSleeping(Rigidbody rb) => _bodies.TryGetValue(rb, out var st) && !_sim!.Bodies[st.Handle].Awake;

    internal void Wake(Rigidbody rb)
    {
        if (!_bodies.TryGetValue(rb, out var st)) return;
        var body = _sim!.Bodies[st.Handle];
        body.Awake = true;
    }

    // ---------------------------------------------------------------- contacts

    Collider? ColliderOf(CollidableReference r, int child)
    {
        if (r.Mobility == CollidableMobility.Static) return StaticOf(r.StaticHandle)?.Collider;
        var st = BodyOf(r.BodyHandle);
        if (st is null || st.Colliders.Count == 0) return null;
        return (uint)child < (uint)st.Colliders.Count ? st.Colliders[child] : st.Colliders[0];
    }

    /// <summary>All of it belongs to one collider. A static mesh counts: its children are triangles, not colliders.</summary>
    bool IsSingle(CollidableReference r) => r.Mobility == CollidableMobility.Static || BodyOf(r.BodyHandle) is { IsCompound: false };

    bool HasTrigger(CollidableReference r)
    {
        if (r.Mobility == CollidableMobility.Static) return StaticOf(r.StaticHandle)?.Collider.IsTrigger ?? false;
        if (BodyOf(r.BodyHandle) is not { } st) return false;
        foreach (var c in st.Colliders)
            if (c.IsTrigger) return true;
        return false;
    }

    Vector3 LinearVelocityOf(CollidableReference r) =>
        r.Mobility == CollidableMobility.Static ? Vector3.Zero : _sim!.Bodies[r.BodyHandle].Velocity.Linear;

    RigidPose PoseOf(CollidableReference r) => r.Mobility == CollidableMobility.Static
        ? _sim!.Statics.GetDirectReference(r.StaticHandle).Pose
        : _sim!.Bodies[r.BodyHandle].Pose;

    bool AllowPair(CollidableReference a, CollidableReference b)
    {
        if (JointsForbid(a, b)) return false;
        // Static and kinematic things don't push each other; they only meet through triggers.
        if (a.Mobility != CollidableMobility.Dynamic && b.Mobility != CollidableMobility.Dynamic && !HasTrigger(a) && !HasTrigger(b))
            return false;
        if (IsSingle(a) && IsSingle(b))
        {
            var ca = ColliderOf(a, 0);
            var cb = ColliderOf(b, 0);
            return ca is not null && cb is not null && LayersCollide(ca.Layer, cb.Layer) && (ca.Owner != cb.Owner);
        }
        return true;
    }

    bool AllowChildPair(CollidablePair pair, int childA, int childB)
    {
        var ca = ColliderOf(pair.A, childA);
        var cb = ColliderOf(pair.B, childB);
        return ca is not null && cb is not null && LayersCollide(ca.Layer, cb.Layer);
    }

    bool Configure<TManifold>(CollidablePair pair, ref TManifold manifold, out PairMaterialProperties material)
        where TManifold : unmanaged, IContactManifold<TManifold>
    {
        var ca = ColliderOf(pair.A, 0);
        var cb = ColliderOf(pair.B, 0);
        float friction = ca is not null && cb is not null ? MathF.Sqrt(ca.Friction * cb.Friction) : 0.6f;
        material = new PairMaterialProperties(friction, 2f, new SpringSettings(30, 1));
        // Pairs involving a body with several colliders are reported per child in ConfigureChild.
        if (ca is null || cb is null || !IsSingle(pair.A) || !IsSingle(pair.B)) return true;
        bool trigger = ca.IsTrigger || cb.IsTrigger;
        if (!trigger) RecordBounce(pair, ca, cb, ref manifold, Vector3.Zero);
        Record(pair, ca, cb, ref manifold, Vector3.Zero, trigger);
        return !trigger;
    }

    bool ConfigureChild(CollidablePair pair, int childA, int childB, ref ConvexContactManifold manifold)
    {
        var ca = ColliderOf(pair.A, childA);
        var cb = ColliderOf(pair.B, childB);
        if (ca is null || cb is null) return true;
        // One collider on a mesh: these are its single triangles; Configure reports the pair as a whole.
        if (IsSingle(pair.A) && IsSingle(pair.B)) return true;
        var offset = Vector3.Zero;
        if (pair.A.Mobility != CollidableMobility.Static && BodyOf(pair.A.BodyHandle) is { } st && (uint)childA < (uint)st.ChildOffsets.Count)
            offset = Vector3.Transform(st.ChildOffsets[childA], PoseOf(pair.A).Orientation);
        bool trigger = ca.IsTrigger || cb.IsTrigger;
        if (!trigger) RecordBounce(pair, ca, cb, ref manifold, offset);
        Record(pair, ca, cb, ref manifold, offset, trigger);
        return !trigger;
    }

    void Record<TManifold>(CollidablePair pair, Collider ca, Collider cb, ref TManifold manifold, Vector3 childOffset, bool trigger)
        where TManifold : unmanaged, IContactManifold<TManifold>
    {
        int count = manifold.Count;
        if (count == 0) return;
        int best = 0;
        float deepest = float.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            manifold.GetContact(i, out _, out _, out var depth, out _);
            if (depth > deepest)
            {
                deepest = depth;
                best = i;
            }
        }
        if (deepest < -TouchSlop) return;
        manifold.GetContact(best, out var offset, out var normal, out _, out _);
        var relative = LinearVelocityOf(pair.A) - LinearVelocityOf(pair.B);
        var contact = new Contact { Point = PoseOf(pair.A).Position + childOffset + offset, Normal = normal, Trigger = trigger, RelativeVelocity = relative };
        if (ca.PhysicsId < cb.PhysicsId) _contacts[new PairKey(ca, cb)] = contact;
        else
        {
            contact.Normal = -normal;
            contact.RelativeVelocity = -relative;
            _contacts[new PairKey(cb, ca)] = contact;
        }
    }

    /// <summary>
    /// Bodies at rest go to sleep and skip collision detection, so their contacts would vanish and fire a false exit.
    /// Pairs where nothing is awake keep their last contact.
    /// </summary>
    void KeepSleepingContacts()
    {
        foreach (var (key, c) in _previousContacts)
            if (!_contacts.ContainsKey(key) && IsResting(key.A) && IsResting(key.B)) _contacts[key] = c;
    }

    /// <summary>Still in the world and not simulated right now (static, or a sleeping body).</summary>
    bool IsResting(Collider c)
    {
        if (c.Entity.IsDestroyed || !c.Enabled) return false;
        if (_statics.TryGetValue(c, out var s)) return s.Seen == _generation;
        if (c.AttachedRigidbody is not { } rb || !_bodies.TryGetValue(rb, out var st) || !st.Colliders.Contains(c)) return false;
        return !_sim!.Bodies[st.Handle].Awake;
    }

    void DispatchEvents()
    {
        List<(PairKey, Contact, bool Enter)>? events = null;
        foreach (var (key, c) in _contacts)
            if (!_previousContacts.ContainsKey(key)) (events ??= []).Add((key, c, true));
        foreach (var (key, c) in _previousContacts)
            if (!_contacts.ContainsKey(key)) (events ??= []).Add((key, c, false));
        if (events is null) return;

        foreach (var (key, c, enter) in events)
        {
            var (a, b) = (key.A, key.B);
            if (c.Trigger)
            {
                Send(a, enter ? x => x.OnTriggerEnter(b) : x => x.OnTriggerExit(b), enter ? "OnTriggerEnter" : "OnTriggerExit");
                Send(b, enter ? x => x.OnTriggerEnter(a) : x => x.OnTriggerExit(a), enter ? "OnTriggerEnter" : "OnTriggerExit");
                continue;
            }
            var forA = new Collision(a, b, c.Point, c.Normal, c.RelativeVelocity);
            var forB = new Collision(b, a, c.Point, -c.Normal, -c.RelativeVelocity);
            Send(a, enter ? x => x.OnCollisionEnter(forA) : x => x.OnCollisionExit(forA), enter ? "OnCollisionEnter" : "OnCollisionExit");
            Send(b, enter ? x => x.OnCollisionEnter(forB) : x => x.OnCollisionExit(forB), enter ? "OnCollisionEnter" : "OnCollisionExit");
        }
    }

    void Send(Collider receiver, Action<Component> call, string what)
    {
        if (receiver.Entity.IsDestroyed) return;
        var owner = receiver.Owner;
        foreach (var component in owner.Components.ToArray())
            if (component.Enabled && component is not Transform) _scene.SafeCall(component, () => call(component), what);
    }

    // ---------------------------------------------------------------- queries

    bool Accepts(Collider? c, int layerMask, bool triggers) =>
        c is not null && (layerMask & (1 << c.Layer)) != 0 && (triggers || !c.IsTrigger);

    /// <summary>The nearest collider along the ray. <paramref name="direction"/> needn't be normalized.</summary>
    public bool Raycast(Vector3 origin, Vector3 direction, out RaycastHit hit, float maxDistance = QueryDistance,
        int layerMask = Layers.All, bool hitTriggers = false)
    {
        hit = default;
        if (direction.LengthSquared() < 1e-12f) return false;
        SyncForQuery();
        var dir = Vector3.Normalize(direction);
        var handler = new RayHandler(this, layerMask, hitTriggers, null);
        _sim!.RayCast(origin, dir, MathF.Min(maxDistance, QueryDistance), ref handler);
        if (handler.Best is null) return false;
        hit = new RaycastHit(handler.Best, origin + dir * handler.BestT, SafeNormalize(handler.BestNormal), handler.BestT);
        return true;
    }

    public bool Raycast(Ray ray, out RaycastHit hit, float maxDistance = QueryDistance, int layerMask = Layers.All, bool hitTriggers = false) =>
        Raycast(ray.Origin, ray.Direction, out hit, maxDistance, layerMask, hitTriggers);

    /// <summary>Everything along the ray, nearest first.</summary>
    public List<RaycastHit> RaycastAll(Vector3 origin, Vector3 direction, float maxDistance = QueryDistance,
        int layerMask = Layers.All, bool hitTriggers = false)
    {
        var results = new List<RaycastHit>();
        if (direction.LengthSquared() < 1e-12f) return results;
        SyncForQuery();
        var dir = Vector3.Normalize(direction);
        var handler = new RayHandler(this, layerMask, hitTriggers, results) { Origin = origin, Direction = dir };
        _sim!.RayCast(origin, dir, MathF.Min(maxDistance, QueryDistance), ref handler);
        results.Sort((x, y) => x.Distance.CompareTo(y.Distance));
        return results;
    }

    /// <summary>Colliders touching a sphere. A body with several colliders is listed once.</summary>
    public List<Collider> OverlapSphere(Vector3 center, float radius, int layerMask = Layers.All, bool includeTriggers = true) =>
        Overlap(new Sphere(MathF.Max(1e-4f, radius)), new RigidPose(center), layerMask, includeTriggers);

    /// <summary>Colliders touching a box of full <paramref name="size"/>.</summary>
    public List<Collider> OverlapBox(Vector3 center, Vector3 size, Quaternion? rotation = null, int layerMask = Layers.All, bool includeTriggers = true) =>
        Overlap(new Box(MathF.Max(1e-4f, size.X), MathF.Max(1e-4f, size.Y), MathF.Max(1e-4f, size.Z)),
            new RigidPose(center, rotation ?? Quaternion.Identity), layerMask, includeTriggers);

    List<Collider> Overlap<TShape>(TShape shape, RigidPose pose, int layerMask, bool triggers) where TShape : unmanaged, IConvexShape
    {
        var results = new List<Collider>();
        SyncForQuery();
        var handler = new OverlapHandler(this, layerMask, triggers, results);
        var velocity = new BodyVelocity(new Vector3(0, 1, 0), Vector3.Zero);
        _sim!.Sweep(shape, pose, velocity, 1e-5f, _pool!, ref handler);
        return results;
    }

    static Vector3 SafeNormalize(Vector3 v) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.UnitY;

    struct RayHandler(PhysicsWorld world, int layerMask, bool triggers, List<RaycastHit>? all) : IRayHitHandler
    {
        public Collider? Best;
        public float BestT = float.MaxValue;
        public Vector3 BestNormal;
        public Vector3 Origin, Direction;

        public bool AllowTest(CollidableReference collidable) =>
            !world.IsSingle(collidable) || world.Accepts(world.ColliderOf(collidable, 0), layerMask, triggers);

        public bool AllowTest(CollidableReference collidable, int childIndex) =>
            world.Accepts(world.ColliderOf(collidable, childIndex), layerMask, triggers);

        public void OnRayHit(in RayData ray, ref float maximumT, float t, in Vector3 normal, CollidableReference collidable, int childIndex)
        {
            var c = world.ColliderOf(collidable, childIndex);
            if (c is null) return;
            if (all is not null)
            {
                all.Add(new RaycastHit(c, Origin + Direction * t, SafeNormalize(normal), t));
                return;
            }
            if (t < BestT)
            {
                Best = c;
                BestT = t;
                BestNormal = normal;
                maximumT = t;
            }
        }
    }

    struct OverlapHandler(PhysicsWorld world, int layerMask, bool triggers, List<Collider> results) : ISweepHitHandler
    {
        public bool AllowTest(CollidableReference collidable) =>
            !world.IsSingle(collidable) || world.Accepts(world.ColliderOf(collidable, 0), layerMask, triggers);

        public bool AllowTest(CollidableReference collidable, int child) =>
            world.Accepts(world.ColliderOf(collidable, child), layerMask, triggers);

        public void OnHit(ref float maximumT, float t, in Vector3 hitLocation, in Vector3 hitNormal, CollidableReference collidable) => Add(collidable);

        public void OnHitAtZeroT(ref float maximumT, CollidableReference collidable) => Add(collidable);

        void Add(CollidableReference collidable)
        {
            Collider? found = null;
            if (collidable.Mobility == CollidableMobility.Static) found = world.StaticOf(collidable.StaticHandle)?.Collider;
            else if (world.BodyOf(collidable.BodyHandle) is { } st)
                foreach (var c in st.Colliders)
                    if (world.Accepts(c, layerMask, triggers))
                    {
                        found = c;
                        break;
                    }
            if (found is not null && world.Accepts(found, layerMask, triggers) && !results.Contains(found)) results.Add(found);
        }
    }

    // ---------------------------------------------------------------- callbacks for Bepu

    struct NarrowPhaseCallbacks(PhysicsWorld world) : INarrowPhaseCallbacks
    {
        public void Initialize(Simulation simulation) { }

        public bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float speculativeMargin) =>
            world.AllowPair(a, b);

        public bool AllowContactGeneration(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB) =>
            world.AllowChildPair(pair, childIndexA, childIndexB);

        public bool ConfigureContactManifold<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold, out PairMaterialProperties pairMaterial)
            where TManifold : unmanaged, IContactManifold<TManifold> =>
            world.Configure(pair, ref manifold, out pairMaterial);

        public bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB, ref ConvexContactManifold manifold) =>
            world.ConfigureChild(pair, childIndexA, childIndexB, ref manifold);

        public void Dispose() { }
    }

    struct IntegratorCallbacks(PhysicsWorld world) : IPoseIntegratorCallbacks
    {
        public readonly AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;
        public readonly bool AllowSubstepsForUnconstrainedBodies => false;
        public readonly bool IntegrateVelocityForKinematics => false;

        public void Initialize(Simulation simulation) { }
        public void PrepareForIntegration(float dt) { }

        public void IntegrateVelocity(Vector<int> bodyIndices, Vector3Wide position, QuaternionWide orientation, BodyInertiaWide localInertia,
            Vector<int> integrationMask, int workerIndex, Vector<float> dt, ref BodyVelocityWide velocity)
        {
            int lanes = Vector<float>.Count;
            Span<float> gravity = stackalloc float[lanes], linear = stackalloc float[lanes], angular = stackalloc float[lanes];
            var handles = world._sim!.Bodies.ActiveSet.IndexToHandle;
            for (int i = 0; i < lanes; i++)
            {
                if (integrationMask[i] == 0)
                {
                    linear[i] = angular[i] = 1;
                    continue;
                }
                var st = world.BodyOf(handles[bodyIndices[i]]);
                float step = dt[i];
                gravity[i] = (st?.GravityScale ?? 1f) * step;
                linear[i] = MathF.Pow(1f - Math.Clamp(st?.LinearDamping ?? 0f, 0f, 0.999f), step);
                angular[i] = MathF.Pow(1f - Math.Clamp(st?.AngularDamping ?? 0f, 0f, 0.999f), step);
            }
            var g = new Vector<float>(gravity);
            var l = new Vector<float>(linear);
            var a = new Vector<float>(angular);
            var worldGravity = world.Gravity;
            velocity.Linear.X = (velocity.Linear.X + new Vector<float>(worldGravity.X) * g) * l;
            velocity.Linear.Y = (velocity.Linear.Y + new Vector<float>(worldGravity.Y) * g) * l;
            velocity.Linear.Z = (velocity.Linear.Z + new Vector<float>(worldGravity.Z) * g) * l;
            velocity.Angular.X *= a;
            velocity.Angular.Y *= a;
            velocity.Angular.Z *= a;
        }
    }

    // ---------------------------------------------------------------- cleanup

    public void Dispose()
    {
        foreach (var rb in _bodies.Keys)
            if (rb.World == this) rb.World = null;
        _bodies.Clear();
        _joints.Clear();
        _jointed.Clear();
        _bounces.Clear();
        _anchor = null;
        _statics.Clear();
        _contacts.Clear();
        _previousContacts.Clear();
        Array.Clear(_bodyByHandle);
        Array.Clear(_staticByHandle);
        _sim?.Dispose();
        _pool?.Clear();
        _sim = null;
        _pool = null;
    }
}
