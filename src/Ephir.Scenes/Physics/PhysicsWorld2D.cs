using System.Numerics;
using Box2D.NET;
using Ephir.Scenes;
using static Box2D.NET.B2Bodies;
using static Box2D.NET.B2Geometries;
using static Box2D.NET.B2Hulls;
using static Box2D.NET.B2MathFunction;
using static Box2D.NET.B2Shapes;
using static Box2D.NET.B2Types;
using static Box2D.NET.B2Worlds;
using static Box2D.NET.B2Distances;

namespace Ephir.Physics;

/// <summary>
/// A scene's 2D physics (Box2D), in the XY plane. Like <see cref="PhysicsWorld"/> it mirrors the scene's components
/// before each fixed step and writes the new positions back. Scripts reach it as <c>Physics2D</c>.
/// </summary>
public sealed class PhysicsWorld2D : IDisposable
{
    const int SubSteps = 4;
    const float QueryDistance = 10000f;
    static readonly Lock Worlds = new(); // Box2D keeps its worlds in one shared table

    /// <summary>A body with its shapes: a <see cref="Rigidbody2D"/>, or a single static collider.</summary>
    sealed class State
    {
        public required Component Owner;
        public Rigidbody2D? Rigidbody;
        public B2BodyId Body;
        public readonly List<B2ShapeId> Shapes = [];
        public int Key, Seen;
        public Vector2 LastPosition, VelocityBefore;
        public float LastAngle;
        public (Vector2 Position, float Angle) Previous, Current;
    }

    readonly record struct ShapeKey(int Index, ushort Generation);

    readonly Scene _scene;
    readonly Dictionary<Component, State> _states = [];
    readonly Dictionary<ShapeKey, (Collider2D Collider, State State)> _shapes = [];
    readonly List<ShapeKey> _goneShapes = [];
    readonly Dictionary<(ShapeKey, ShapeKey), Touch> _touching = [];
    Dictionary<(Collider2D, Collider2D), Touch> _pairs = [], _previousPairs = [];
    readonly uint[] _masks = new uint[32];
    readonly Dictionary<Rigidbody2D, List<Collider2D>> _bodies = [];
    readonly List<Collider2D> _statics = [];
    B2WorldId _world;
    bool _created;
    int _generation;
    long _syncedFrame = -1;
    Vector2 _gravity;

    readonly record struct Touch(Collider2D A, Collider2D B, Vector2 Point, Vector2 Normal, Vector2 RelativeVelocity, bool Trigger);

    internal PhysicsWorld2D(Scene scene)
    {
        _scene = scene;
        var settings = PhysicsSettings.Current;
        _gravity = new Vector2(settings.Gravity.X, settings.Gravity.Y);
        for (int a = 0; a < 32; a++)
        for (int b = 0; b < 32; b++)
            if (settings.Collide(a, b)) _masks[a] |= 1u << b;
    }

    /// <summary>Meters per second squared. Set it to zero for top-down games.</summary>
    public Vector2 Gravity
    {
        get => _gravity;
        set
        {
            _gravity = value;
            if (_created) b2World_SetGravity(_world, V(value));
        }
    }

    /// <summary>Number of simulated bodies, static colliders not counted (for stats).</summary>
    public int BodyCount => _states.Values.Count(s => s.Rigidbody is not null);

    /// <summary>Stops (or restores) collisions between colliders on two layers in this scene.</summary>
    public void IgnoreLayerCollision(int a, int b, bool ignore = true)
    {
        if ((uint)a > 31 || (uint)b > 31) throw new ArgumentOutOfRangeException(nameof(a), "Layers are 0 to 31.");
        if (ignore)
        {
            _masks[a] &= ~(1u << b);
            _masks[b] &= ~(1u << a);
        }
        else
        {
            _masks[a] |= 1u << b;
            _masks[b] |= 1u << a;
        }
        _syncedFrame = -1;
    }

    public bool LayersCollide(int a, int b) => (_masks[a & 31] & (1u << (b & 31))) != 0;

    static B2Vec2 V(Vector2 v) => new(v.X, v.Y);
    static Vector2 V(B2Vec2 v) => new(v.X, v.Y);
    static ShapeKey KeyOf(B2ShapeId id) => new(id.index1, id.generation);

    /// <summary>The turn around Z contained in a rotation, in radians.</summary>
    internal static float AngleOf(Quaternion q)
    {
        var right = Vector3.Transform(Vector3.UnitX, q);
        return MathF.Atan2(right.Y, right.X);
    }

    // ---------------------------------------------------------------- stepping

    internal void Step(float dt)
    {
        Gather();
        if (!_created && _bodies.Count == 0 && _statics.Count == 0) return;
        Sync(dt);
        foreach (var st in _states.Values)
            st.VelocityBefore = st.Rigidbody is null ? Vector2.Zero : V(b2Body_GetLinearVelocity(st.Body));
        b2World_Step(_world, dt, SubSteps);

        foreach (var st in _states.Values)
        {
            if (st.Rigidbody is not { IsKinematic: false }) continue;
            var rotation = b2Body_GetRotation(st.Body);
            st.Previous = st.Current;
            st.Current = (V(b2Body_GetPosition(st.Body)), MathF.Atan2(rotation.s, rotation.c));
            Write(st, st.Current.Position, st.Current.Angle);
        }
        _syncedFrame = Frame;
        ReadEvents();
        Dispatch();
    }

    internal void Interpolate(float alpha)
    {
        foreach (var st in _states.Values)
        {
            if (st.Rigidbody is not { IsKinematic: false, Interpolate: true } rb || rb.Entity.IsDestroyed) continue;
            var (position, angle) = Placement(rb.Transform);
            if (position != st.LastPosition || angle != st.LastAngle) continue; // moved by a script: leave it there
            float turn = MathF.IEEERemainder(st.Current.Angle - st.Previous.Angle, MathF.Tau);
            Write(st, Vector2.Lerp(st.Previous.Position, st.Current.Position, alpha), st.Previous.Angle + turn * alpha);
        }
    }

    static (Vector2, float) Placement(Transform t)
    {
        var p = t.Position;
        return (new Vector2(p.X, p.Y), AngleOf(t.Rotation));
    }

    static void Write(State st, Vector2 position, float angle)
    {
        var rb = st.Rigidbody!;
        var t = rb.Transform;
        t.Position = new Vector3(position, t.Position.Z);
        if (!rb.FreezeRotation && MathF.Abs(MathF.IEEERemainder(AngleOf(t.Rotation) - angle, MathF.Tau)) > 1e-6f)
            t.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle);
        (st.LastPosition, st.LastAngle) = Placement(t);
    }

    long Frame => _scene.Game?.Time.FrameCount ?? -2;

    // ---------------------------------------------------------------- mirroring the scene

    void Gather()
    {
        _bodies.Clear();
        _statics.Clear();
        foreach (var e in _scene.All())
        {
            if (!e.ActiveInHierarchy) continue;
            foreach (var c in e.Components)
            {
                if (c is not Collider2D { Enabled: true } collider) continue;
                if (collider.AttachedRigidbody is not { } rb) _statics.Add(collider);
                else if (_bodies.TryGetValue(rb, out var list)) list.Add(collider);
                else _bodies[rb] = [collider];
            }
        }
    }

    void Sync(float dt)
    {
        if (!_created)
        {
            var def = b2DefaultWorldDef();
            def.gravity = V(_gravity);
            def.restitutionThreshold = 0.5f;
            lock (Worlds) _world = b2CreateWorld(ref def);
            _created = true;
        }
        _generation++;
        foreach (var collider in _statics) SyncBody(collider, null, [collider], dt);
        foreach (var (rb, colliders) in _bodies) SyncBody(rb, rb, colliders, dt);
        foreach (var st in _states.Values.Where(s => s.Seen != _generation).ToList()) Remove(st);
    }

    void SyncBody(Component owner, Rigidbody2D? rb, List<Collider2D> colliders, float dt)
    {
        var t = owner.Transform;
        var (position, angle) = Placement(t);
        var scale3 = t.LossyScale;
        var bodyScale = Matrix4x4.CreateScale(scale3);

        var key = new HashCode();
        if (rb is not null)
        {
            key.Add(rb.Type);
            key.Add(rb.Mass);
            key.Add(rb.FreezeRotation);
            key.Add(rb.ContinuousCollision);
        }
        var parts = new List<(Collider2D Collider, ShapeSpec2D Shape, Vector2 Center, float Angle)>(colliders.Count);
        foreach (var c in colliders)
        {
            // Relative to the body, from local transforms only, so it stays exactly the same while the body moves.
            var relative = Matrix4x4.Identity;
            var turn = Quaternion.Identity;
            for (var e = c.Entity; e != owner.Entity && e is not null; e = e.Parent)
            {
                relative *= e.Transform.LocalMatrix;
                turn = e.Transform.LocalRotation * turn;
            }
            var s = c.Transform.LossyScale;
            var shape = c.WorldShape(new Vector2(MathF.Abs(s.X), MathF.Abs(s.Y)));
            var center = Vector3.Transform(new Vector3(c.Offset, 0), relative * bodyScale);
            var part = (c, shape, new Vector2(center.X, center.Y), AngleOf(turn));
            parts.Add(part);
            key.Add(part);
            key.Add(HashCode.Combine(c.IsTrigger, c.Friction, c.Bounciness, c.Layer, _masks[c.Layer & 31]));
        }
        int hash = key.ToHashCode();

        if (!_states.TryGetValue(owner, out var st) || st.Key != hash)
        {
            st = Create(owner, rb, parts, position, angle, st);
            st.Key = hash;
        }
        st.Seen = _generation;
        bool moved = position != st.LastPosition || angle != st.LastAngle;

        if (rb is null || !rb.IsKinematic || dt <= 0)
        {
            if (moved)
            {
                b2Body_SetTransform(st.Body, V(position), b2MakeRot(angle));
                st.Previous = st.Current = (position, angle);
                if (rb is not null) b2Body_SetAwake(st.Body, true);
            }
        }
        else if (Vector2.DistanceSquared(position, V(b2Body_GetPosition(st.Body))) < 25f)
        {
            var target = new B2Transform(V(position), b2MakeRot(angle));
            b2Body_SetTargetTransform(st.Body, ref target, dt, true);
        }
        else b2Body_SetTransform(st.Body, V(position), b2MakeRot(angle));
        (st.LastPosition, st.LastAngle) = (position, angle);
        if (rb is null || rb.IsKinematic) return;

        if (b2Body_GetGravityScale(st.Body) != rb.GravityScale)
        {
            b2Body_SetGravityScale(st.Body, rb.GravityScale);
            b2Body_SetAwake(st.Body, true);
        }
        b2Body_SetLinearDamping(st.Body, MathF.Max(0, rb.LinearDamping));
        b2Body_SetAngularDamping(st.Body, MathF.Max(0, rb.AngularDamping));
        if (dt <= 0) return;
        if (rb.PendingForce != Vector2.Zero) b2Body_ApplyForceToCenter(st.Body, V(rb.PendingForce), true);
        if (rb.PendingImpulse != Vector2.Zero) b2Body_ApplyLinearImpulseToCenter(st.Body, V(rb.PendingImpulse), true);
        if (rb.PendingTorque != 0) b2Body_ApplyTorque(st.Body, rb.PendingTorque, true);
        rb.PendingForce = rb.PendingImpulse = Vector2.Zero;
        rb.PendingTorque = 0;
    }

    State Create(Component owner, Rigidbody2D? rb, List<(Collider2D Collider, ShapeSpec2D Shape, Vector2 Center, float Angle)> parts,
        Vector2 position, float angle, State? old)
    {
        var def = b2DefaultBodyDef();
        def.type = rb is null ? B2BodyType.b2_staticBody : rb.IsKinematic ? B2BodyType.b2_kinematicBody : B2BodyType.b2_dynamicBody;
        def.position = V(position);
        def.rotation = b2MakeRot(angle);
        if (rb is not null)
        {
            def.linearVelocity = old is null ? V(rb.PendingVelocity) : b2Body_GetLinearVelocity(old.Body);
            def.angularVelocity = old is null ? rb.PendingSpin : b2Body_GetAngularVelocity(old.Body);
            def.gravityScale = rb.GravityScale;
            def.isBullet = rb.ContinuousCollision;
            def.motionLocks.angularZ = rb.FreezeRotation;
            rb.PendingVelocity = Vector2.Zero;
            rb.PendingSpin = 0;
        }
        if (old is not null) Remove(old);

        var st = new State { Owner = owner, Rigidbody = rb, Body = b2CreateBody(_world, ref def) };
        float area = parts.Where(p => !p.Collider.IsTrigger).Sum(p => p.Shape.Area);
        foreach (var (c, spec, center, turn) in parts)
        {
            var shape = b2DefaultShapeDef();
            shape.density = rb is null || c.IsTrigger || area <= 0 ? 0 : rb.Mass / area;
            shape.material.friction = MathF.Max(0, c.Friction);
            shape.material.restitution = Math.Clamp(c.Bounciness, 0, 1);
            shape.filter.categoryBits = 1ul << (c.Layer & 31);
            shape.filter.maskBits = _masks[c.Layer & 31];
            shape.isSensor = c.IsTrigger;
            shape.enableSensorEvents = true;
            shape.enableContactEvents = true;
            B2ShapeId id;
            if (spec.Radius <= 0)
            {
                var box = b2MakeOffsetBox(spec.Half.X, spec.Half.Y, V(center), b2MakeRot(turn));
                id = b2CreatePolygonShape(st.Body, ref shape, ref box);
            }
            else if (spec.Half.Y <= 0)
            {
                var circle = new B2Circle(V(center), spec.Radius);
                id = b2CreateCircleShape(st.Body, ref shape, ref circle);
            }
            else
            {
                var up = new Vector2(-MathF.Sin(turn), MathF.Cos(turn)) * spec.Half.Y;
                var capsule = new B2Capsule(V(center - up), V(center + up), spec.Radius);
                id = b2CreateCapsuleShape(st.Body, ref shape, ref capsule);
            }
            st.Shapes.Add(id);
            _shapes[KeyOf(id)] = (c, st);
        }
        if (rb is { IsKinematic: false } && area <= 0)
        {
            // Only triggers: no solid shape to weigh, but it should still fall.
            var mass = b2Body_GetMassData(st.Body);
            mass.mass = MathF.Max(0.001f, rb.Mass);
            mass.rotationalInertia = mass.mass * 0.1f;
            b2Body_SetMassData(st.Body, mass);
        }
        st.Previous = st.Current = (position, angle);
        (st.LastPosition, st.LastAngle) = (position, angle);
        _states[owner] = st;
        if (rb is not null) rb.World = this;
        return st;
    }

    void Remove(State st)
    {
        foreach (var id in st.Shapes) _goneShapes.Add(KeyOf(id));
        b2DestroyBody(st.Body);
        _states.Remove(st.Owner);
        if (st.Rigidbody is { } rb && rb.World == this) rb.World = null;
    }

    // ---------------------------------------------------------------- rigidbody access

    internal Vector2? GetVelocity(Rigidbody2D rb) => _states.TryGetValue(rb, out var st) ? V(b2Body_GetLinearVelocity(st.Body)) : null;
    internal float? GetSpin(Rigidbody2D rb) => _states.TryGetValue(rb, out var st) ? b2Body_GetAngularVelocity(st.Body) : null;
    internal bool IsSleeping(Rigidbody2D rb) => _states.TryGetValue(rb, out var st) && !b2Body_IsAwake(st.Body);

    internal bool SetVelocity(Rigidbody2D rb, Vector2 v)
    {
        if (!_states.TryGetValue(rb, out var st)) return false;
        b2Body_SetLinearVelocity(st.Body, V(v));
        return true;
    }

    internal bool SetSpin(Rigidbody2D rb, float v)
    {
        if (!_states.TryGetValue(rb, out var st)) return false;
        b2Body_SetAngularVelocity(st.Body, v);
        return true;
    }

    // ---------------------------------------------------------------- contacts

    void ReadEvents()
    {
        // Shapes that were removed (or rebuilt) touch nothing any more.
        if (_goneShapes.Count > 0)
        {
            foreach (var key in _touching.Keys.Where(k => _goneShapes.Contains(k.Item1) || _goneShapes.Contains(k.Item2)).ToList())
                _touching.Remove(key);
            foreach (var key in _goneShapes) _shapes.Remove(key);
            _goneShapes.Clear();
        }
        var contacts = b2World_GetContactEvents(_world);
        for (int i = 0; i < contacts.endCount; i++)
            _touching.Remove((KeyOf(contacts.endEvents[i].shapeIdA), KeyOf(contacts.endEvents[i].shapeIdB)));
        for (int i = 0; i < contacts.beginCount; i++)
        {
            var e = contacts.beginEvents[i];
            var (ka, kb) = (KeyOf(e.shapeIdA), KeyOf(e.shapeIdB));
            if (!_shapes.TryGetValue(ka, out var a) || !_shapes.TryGetValue(kb, out var b)) continue;
            var (point, normal) = ContactPoint(e.shapeIdA, e.shapeIdB);
            _touching[(ka, kb)] = new Touch(a.Collider, b.Collider, point, -normal, a.State.VelocityBefore - b.State.VelocityBefore, false);
        }
        var sensors = b2World_GetSensorEvents(_world);
        for (int i = 0; i < sensors.endCount; i++)
            _touching.Remove((KeyOf(sensors.endEvents[i].sensorShapeId), KeyOf(sensors.endEvents[i].visitorShapeId)));
        for (int i = 0; i < sensors.beginCount; i++)
        {
            var (ka, kb) = (KeyOf(sensors.beginEvents[i].sensorShapeId), KeyOf(sensors.beginEvents[i].visitorShapeId));
            if (!_shapes.TryGetValue(ka, out var a) || !_shapes.TryGetValue(kb, out var b) || a.State == b.State) continue;
            _touching[(ka, kb)] = new Touch(a.Collider, b.Collider, default, default, default, true);
        }
    }

    /// <summary>The first contact point and the normal from A to B.</summary>
    static (Vector2, Vector2) ContactPoint(B2ShapeId a, B2ShapeId b)
    {
        if (!b2Shape_IsValid(a)) return default;
        int capacity = b2Shape_GetContactCapacity(a);
        if (capacity <= 0) return default;
        var data = new B2ContactData[capacity];
        int count = b2Shape_GetContactData(a, data, capacity);
        for (int i = 0; i < count; i++)
        {
            bool same = KeyOf(data[i].shapeIdB) == KeyOf(b);
            if (!same && KeyOf(data[i].shapeIdA) != KeyOf(b)) continue;
            var manifold = data[i].manifold;
            if (manifold.pointCount == 0) continue;
            var normal = V(manifold.normal);
            return (V(manifold.points[0].point), same ? normal : -normal);
        }
        return default;
    }

    void Dispatch()
    {
        (_previousPairs, _pairs) = (_pairs, _previousPairs);
        _pairs.Clear();
        // Rebuilt bodies have new shapes but the same colliders, so they don't report a false exit and enter.
        foreach (var t in _touching.Values)
            if (!_pairs.ContainsKey((t.B, t.A))) _pairs.TryAdd((t.A, t.B), t);
        bool Has(Dictionary<(Collider2D, Collider2D), Touch> set, Touch t) => set.ContainsKey((t.A, t.B)) || set.ContainsKey((t.B, t.A));
        var events = _previousPairs.Values.Where(t => !Has(_pairs, t)).Select(t => (t, false))
            .Concat(_pairs.Values.Where(t => !Has(_previousPairs, t)).Select(t => (t, true))).ToList();

        foreach (var (t, enter) in events)
        {
            var (a, b) = (t.A, t.B);
            if (t.Trigger)
            {
                string what = enter ? "OnTriggerEnter2D" : "OnTriggerExit2D";
                Send(a, enter ? x => x.OnTriggerEnter2D(b) : x => x.OnTriggerExit2D(b), what);
                Send(b, enter ? x => x.OnTriggerEnter2D(a) : x => x.OnTriggerExit2D(a), what);
                continue;
            }
            string name = enter ? "OnCollisionEnter2D" : "OnCollisionExit2D";
            var forA = new Collision2D(a, b, t.Point, t.Normal, t.RelativeVelocity);
            var forB = new Collision2D(b, a, t.Point, -t.Normal, -t.RelativeVelocity);
            Send(a, enter ? x => x.OnCollisionEnter2D(forA) : x => x.OnCollisionExit2D(forA), name);
            Send(b, enter ? x => x.OnCollisionEnter2D(forB) : x => x.OnCollisionExit2D(forB), name);
        }
    }

    void Send(Collider2D receiver, Action<Component> call, string what)
    {
        if (receiver.Entity.IsDestroyed) return;
        foreach (var component in receiver.Owner.Components.ToArray())
            if (component.Enabled && component is not Transform) _scene.SafeCall(component, () => call(component), what);
    }

    // ---------------------------------------------------------------- queries

    void SyncForQuery()
    {
        if (_scene.IsPlaying && _created && _syncedFrame == Frame) return;
        Gather();
        Sync(0);
        _syncedFrame = Frame;
    }

    static B2QueryFilter Filter(int layerMask) => new() { categoryBits = ulong.MaxValue, maskBits = (uint)layerMask };

    /// <summary>The nearest collider along the ray. Rays pass through triggers.</summary>
    public bool Raycast(Vector2 origin, Vector2 direction, out RaycastHit2D hit, float maxDistance = QueryDistance, int layerMask = Layers.All)
    {
        var all = RaycastAll(origin, direction, maxDistance, layerMask);
        hit = all.Count > 0 ? all[0] : default;
        return all.Count > 0;
    }

    /// <summary>Everything along the ray, nearest first. Rays pass through triggers.</summary>
    public List<RaycastHit2D> RaycastAll(Vector2 origin, Vector2 direction, float maxDistance = QueryDistance, int layerMask = Layers.All)
    {
        var results = new List<RaycastHit2D>();
        if (direction.LengthSquared() < 1e-12f) return results;
        SyncForQuery();
        float length = MathF.Min(maxDistance, QueryDistance);
        var filter = Filter(layerMask);
        b2World_CastRay(_world, V(origin), V(Vector2.Normalize(direction) * length), ref filter, (id, point, normal, fraction, _) =>
        {
            if (_shapes.TryGetValue(KeyOf(id), out var s) && !s.Collider.IsTrigger)
                results.Add(new RaycastHit2D(s.Collider, V(point), V(normal), fraction * length));
            return 1f; // keep going
        }, null!);
        results.Sort((x, y) => x.Distance.CompareTo(y.Distance));
        return results;
    }

    /// <summary>Solid colliders touching a circle.</summary>
    public List<Collider2D> OverlapCircle(Vector2 center, float radius, int layerMask = Layers.All) =>
        Overlap([center], MathF.Max(1e-4f, radius), layerMask);

    /// <summary>Solid colliders at a point, e.g. under the mouse.</summary>
    public List<Collider2D> OverlapPoint(Vector2 point, int layerMask = Layers.All) => Overlap([point], 1e-4f, layerMask);

    /// <summary>Solid colliders touching a box of full <paramref name="size"/>, turned by <paramref name="degrees"/>.</summary>
    public List<Collider2D> OverlapBox(Vector2 center, Vector2 size, float degrees = 0, int layerMask = Layers.All)
    {
        var (sin, cos) = MathF.SinCos(degrees * MathF.PI / 180f);
        var x = new Vector2(cos, sin) * (size.X / 2);
        var y = new Vector2(-sin, cos) * (size.Y / 2);
        return Overlap([center - x - y, center + x - y, center + x + y, center - x + y], 0, layerMask);
    }

    List<Collider2D> Overlap(Vector2[] points, float radius, int layerMask)
    {
        var results = new List<Collider2D>();
        SyncForQuery();
        var proxy = b2MakeProxy(points.Select(V).ToArray(), points.Length, radius);
        var filter = Filter(layerMask);
        b2World_OverlapShape(_world, ref proxy, ref filter, (id, _) =>
        {
            if (_shapes.TryGetValue(KeyOf(id), out var s) && !s.Collider.IsTrigger) results.Add(s.Collider);
            return true;
        }, null!);
        return results;
    }

    public void Dispose()
    {
        foreach (var st in _states.Values)
            if (st.Rigidbody is { } rb && rb.World == this) rb.World = null;
        _states.Clear();
        _shapes.Clear();
        _touching.Clear();
        _pairs.Clear();
        _previousPairs.Clear();
        _goneShapes.Clear();
        if (!_created) return;
        lock (Worlds) b2DestroyWorld(_world);
        _created = false;
    }
}
