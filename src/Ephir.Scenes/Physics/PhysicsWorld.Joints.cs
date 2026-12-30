using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.Constraints;

namespace Ephir.Physics;

public sealed partial class PhysicsWorld
{
    static readonly SpringSettings Stiff = new(30, 1);

    sealed class JointState
    {
        public required Joint Joint;
        public required BodyState A;
        public BodyState? B; // null: the world
        public int Hash, Seen;
        public readonly List<ConstraintHandle> Constraints = [];
        // The arrangement to keep, in each body's own frame (from the entity's origin, not the center of mass).
        public Vector3 AnchorA, AnchorB;
        public Quaternion RotationBInA;
        public Quaternion FrameA; // the joint entity's rotation relative to body A
        public float Distance;
    }

    readonly Dictionary<Joint, JointState> _joints = [];
    readonly HashSet<(int, int)> _jointed = []; // body handles that must not collide with each other
    BodyHandle? _anchor;

    /// <summary>Number of active joints (for stats).</summary>
    public int JointCount => _joints.Count;

    /// <summary>A body that never moves, for joints to the world.</summary>
    BodyHandle WorldAnchor => _anchor ??= _sim!.Bodies.Add(
        BodyDescription.CreateKinematic(new RigidPose(Vector3.Zero, Quaternion.Identity), new CollidableDescription(), new BodyActivityDescription(0.01f)));

    void SyncJoints()
    {
        foreach (var joint in _scene.FindComponents<Joint>())
        {
            if (!joint.IsActive || joint.Body is not { } rb || !_bodies.TryGetValue(rb, out var a)) continue;
            BodyState? b = null;
            if (joint.ConnectedBody is { } other && (other == rb || !_bodies.TryGetValue(other, out b))) continue;
            if (joint.ConnectedTo is { IsDestroyed: true }) continue; // the other end is gone: let go

            int hash = HashCode.Combine(joint.SettingsHash, joint.Anchor, joint.CollideConnected, rb.FreezeRotation, joint.ConnectedBody?.FreezeRotation);
            if (_joints.TryGetValue(joint, out var st))
            {
                st.Seen = _generation;
                if (st.A == a && st.B == b && st.Hash == hash) continue;
                RemoveConstraints(st);
                // A rebuilt body or a changed setting keeps the arrangement; a different partner starts a new one.
                bool samePartner = st.A.Rigidbody == rb && st.B?.Rigidbody == b?.Rigidbody;
                (st.A, st.B, st.Hash) = (a, b, hash);
                if (!samePartner) Capture(st);
                else st.AnchorA = LocalPoint(a, joint.WorldAnchor);
            }
            else
            {
                st = new JointState { Joint = joint, A = a, B = b, Hash = hash, Seen = _generation };
                Capture(st);
                _joints[joint] = st;
            }
            AddConstraints(st);
        }

        List<JointState>? gone = null;
        foreach (var st in _joints.Values)
            if (st.Seen != _generation) (gone ??= []).Add(st);
        if (gone is null) return;
        foreach (var st in gone)
        {
            RemoveConstraints(st);
            _joints.Remove(st.Joint);
        }
        RefreshJointed();
    }

    static Vector3 Origin(BodyState st) => st.Rigidbody.Transform.Position;
    static Vector3 LocalPoint(BodyState st, Vector3 world) =>
        Vector3.Transform(world - Origin(st), Quaternion.Conjugate(st.Rigidbody.Transform.Rotation));

    static void Capture(JointState st)
    {
        var joint = st.Joint;
        var anchor = joint.WorldAnchor;
        var far = anchor;
        if (joint is DistanceJoint d)
        {
            far = joint.ConnectedTo is { IsDestroyed: false } e ? Vector3.Transform(d.ConnectedAnchor, e.Transform.WorldMatrix) : d.ConnectedAnchor;
            st.Distance = Vector3.Distance(anchor, far);
        }
        var rotationA = st.A.Rigidbody.Transform.Rotation;
        st.AnchorA = LocalPoint(st.A, anchor);
        st.AnchorB = st.B is { } b ? LocalPoint(b, far) : far;
        st.RotationBInA = Quaternion.Conjugate(rotationA) * (st.B?.Rigidbody.Transform.Rotation ?? Quaternion.Identity);
        st.FrameA = Quaternion.Conjugate(rotationA) * joint.Transform.Rotation;
    }

    void AddConstraints(JointState st)
    {
        var solver = _sim!.Solver;
        var a = st.A.Handle;
        var b = st.B?.Handle ?? WorldAnchor;
        if (st.A.Kinematic && st.B is null or { Kinematic: true }) return; // nothing a joint could move
        var offsetA = st.AnchorA - st.A.Center;
        var offsetB = st.AnchorB - (st.B?.Center ?? Vector3.Zero);
        // Between bodies that can't turn, rotation constraints have nothing to act on (and would divide by zero).
        bool turns = Turns(st.A) || (st.B is { } other && Turns(other));
        // Vectors in A's frame, seen from B.
        Vector3 InB(Vector3 v) => Vector3.Transform(v, Quaternion.Conjugate(st.RotationBInA));

        switch (st.Joint)
        {
            case FixedJoint when turns:
                st.Constraints.Add(solver.Add(a, b, new Weld
                {
                    // Weld wants B's center seen from A.
                    LocalOffset = offsetA - Vector3.Transform(offsetB, st.RotationBInA),
                    LocalOrientation = st.RotationBInA,
                    SpringSettings = Stiff,
                }));
                break;

            case HingeJoint hinge when turns:
            {
                var axis = Vector3.Transform(SafeAxis(hinge.Axis, Vector3.UnitY), st.FrameA);
                st.Constraints.Add(solver.Add(a, b, new Hinge
                {
                    LocalOffsetA = offsetA, LocalOffsetB = offsetB,
                    LocalHingeAxisA = axis, LocalHingeAxisB = InB(axis),
                    SpringSettings = Stiff,
                }));
                if (hinge.UseLimits)
                {
                    var basis = BasisWithZ(axis);
                    // Bepu measures how far B turned relative to A; the limits are about A turning, so they swap and flip.
                    st.Constraints.Add(solver.Add(a, b, new TwistLimit
                    {
                        LocalBasisA = basis,
                        LocalBasisB = Quaternion.Conjugate(st.RotationBInA) * basis,
                        MinimumAngle = -MathF.Max(hinge.MinAngle, hinge.MaxAngle) * MathF.PI / 180f,
                        MaximumAngle = -MathF.Min(hinge.MinAngle, hinge.MaxAngle) * MathF.PI / 180f,
                        SpringSettings = Stiff,
                    }));
                }
                if (hinge.MotorTorque > 0)
                    st.Constraints.Add(solver.Add(a, b, new AngularAxisMotor
                    {
                        LocalAxisA = axis,
                        TargetVelocity = hinge.MotorSpeed * MathF.PI / 180f,
                        Settings = new MotorSettings(hinge.MotorTorque, 1e-4f),
                    }));
                break;
            }

            case SliderJoint slider:
            {
                // Measured from B, so the rail stays put while A moves along it.
                var axis = InB(Vector3.Transform(SafeAxis(slider.Axis, Vector3.UnitX), st.FrameA));
                st.Constraints.Add(solver.Add(b, a, new PointOnLineServo
                {
                    LocalOffsetA = offsetB, LocalOffsetB = offsetA, LocalDirection = axis,
                    ServoSettings = ServoSettings.Default, SpringSettings = Stiff,
                }));
                if (turns)
                    st.Constraints.Add(solver.Add(a, b, new AngularServo
                    {
                        TargetRelativeRotationLocalA = st.RotationBInA,
                        ServoSettings = ServoSettings.Default, SpringSettings = Stiff,
                    }));
                if (slider.UseLimits)
                    st.Constraints.Add(solver.Add(b, a, new LinearAxisLimit
                    {
                        LocalOffsetA = offsetB, LocalOffsetB = offsetA, LocalAxis = axis,
                        MinimumOffset = MathF.Min(slider.MinDistance, slider.MaxDistance),
                        MaximumOffset = MathF.Max(slider.MinDistance, slider.MaxDistance),
                        SpringSettings = Stiff,
                    }));
                if (slider.MotorForce > 0)
                    st.Constraints.Add(solver.Add(b, a, new LinearAxisMotor
                    {
                        LocalOffsetA = offsetB, LocalOffsetB = offsetA, LocalAxis = axis,
                        TargetVelocity = slider.MotorSpeed,
                        Settings = new MotorSettings(slider.MotorForce, 1e-4f),
                    }));
                break;
            }

            case DistanceJoint d:
            {
                float distance = MathF.Max(0.001f, d.Distance > 0 ? d.Distance : st.Distance);
                var spring = new SpringSettings(MathF.Max(0.01f, d.Stiffness), MathF.Max(0f, d.Damping));
                st.Constraints.Add(d.Rope
                    ? solver.Add(a, b, new DistanceLimit(offsetA, offsetB, 0f, distance, spring))
                    : solver.Add(a, b, new DistanceServo(offsetA, offsetB, distance, spring)));
                break;
            }

            default:
                st.Constraints.Add(solver.Add(a, b, new BallSocket { LocalOffsetA = offsetA, LocalOffsetB = offsetB, SpringSettings = Stiff }));
                break;
        }
        WakeBody(a);
        RefreshJointed();
    }

    void WakeBody(BodyHandle handle)
    {
        var body = _sim!.Bodies[handle];
        body.Awake = true;
    }

    static bool Turns(BodyState st) => !st.Kinematic && !st.Rigidbody.FreezeRotation;

    static Vector3 SafeAxis(Vector3 axis, Vector3 fallback) => axis.LengthSquared() > 1e-8f ? Vector3.Normalize(axis) : fallback;

    /// <summary>A rotation whose Z axis is <paramref name="z"/>.</summary>
    static Quaternion BasisWithZ(Vector3 z)
    {
        var x = Vector3.Normalize(Vector3.Cross(MathF.Abs(z.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, z));
        var y = Vector3.Cross(z, x);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)));
    }

    void RemoveConstraints(JointState st)
    {
        if (st.Constraints.Count == 0) return;
        foreach (var c in st.Constraints) _sim!.Solver.Remove(c);
        st.Constraints.Clear();
        // A body hanging still from the joint is asleep; it has to notice that it is free now.
        if (_bodyByHandle[st.A.Handle.Value] == st.A) WakeBody(st.A.Handle);
        if (st.B is { } b && _bodyByHandle[b.Handle.Value] == b) WakeBody(b.Handle);
    }

    /// <summary>A body is about to go: its joints let go first. They are made again if the body comes back.</summary>
    void RemoveJointsOf(BodyState body)
    {
        foreach (var st in _joints.Values)
            if (st.A == body || st.B == body) RemoveConstraints(st);
    }

    void RefreshJointed()
    {
        _jointed.Clear();
        foreach (var st in _joints.Values)
            if (st.B is { } b && !st.Joint.CollideConnected && st.Constraints.Count > 0)
                _jointed.Add(Ordered(st.A.Handle.Value, b.Handle.Value));
    }

    static (int, int) Ordered(int a, int b) => a < b ? (a, b) : (b, a);

    bool JointsForbid(CollidableReference a, CollidableReference b) =>
        _jointed.Count > 0 && a.Mobility != CollidableMobility.Static && b.Mobility != CollidableMobility.Static &&
        _jointed.Contains(Ordered(a.BodyHandle.Value, b.BodyHandle.Value));
}
