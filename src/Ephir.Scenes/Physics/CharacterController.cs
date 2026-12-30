using System.Numerics;
using Ephir.Scenes;

namespace Ephir.Physics;

/// <summary>
/// Moves a character exactly as told, without forces: it slides along walls, climbs steps up to <see cref="StepHeight"/>,
/// walks slopes up to <see cref="SlopeLimit"/>, sticks to the ground downhill and rides moving platforms.
/// Call <see cref="Move"/> once per frame from Update. The shape is the entity's <see cref="CapsuleCollider"/>; both it
/// and a kinematic <see cref="Rigidbody"/> are added when play starts if they are missing.
/// </summary>
/// <example><code>
/// _fall = controller.IsGrounded ? (Input.Action("Jump").Pressed ? 5f : -1f) : _fall - 9.81f * time.DeltaTime;
/// controller.Move((walk * Speed + new Vector3(0, _fall, 0)) * time.DeltaTime);
/// </code></example>
[ComponentMenu("Physics/Character Controller")]
public sealed class CharacterController : Component
{
    /// <summary>Gap kept to everything, so the next sweep doesn't start inside a wall.</summary>
    const float Skin = 0.01f;

    [Range(0f, 2f), Tooltip("Ledges up to this height are climbed without jumping.")]
    public float StepHeight = 0.3f;

    [Range(0f, 89f), Tooltip("The steepest slope it can walk up, in degrees. It slides down steeper ones.")]
    public float SlopeLimit = 45f;

    [Range(0f, 1000f), Tooltip("How hard it pushes rigidbodies it walks into (newtons). 0 = they stop it like walls.")]
    public float PushForce = 30f;

    /// <summary>Standing on something it can walk on, after the last <see cref="Move"/>.</summary>
    public bool IsGrounded { get; private set; }

    /// <summary>The surface it stands on; straight up in the air.</summary>
    public Vector3 GroundNormal { get; private set; } = Vector3.UnitY;

    /// <summary>What it stands on, or null in the air.</summary>
    public Collider? Ground { get; private set; }

    /// <summary>The last move ran into a wall.</summary>
    public bool HitWall { get; private set; }

    /// <summary>The last move ran into a ceiling.</summary>
    public bool HitCeiling { get; private set; }

    /// <summary>Meters it actually moved during the last <see cref="Move"/>, platforms included.</summary>
    public Vector3 LastMotion { get; private set; }

    CapsuleCollider? _capsule;
    Rigidbody? _body;
    Vector3 _groundPosition;
    float _radius, _height;

    void Prepare()
    {
        if (_capsule?.Entity.IsDestroyed != false || !Entity.Components.Contains(_capsule))
            _capsule = Entity.GetComponent<CapsuleCollider>() ?? Entity.AddComponent<CapsuleCollider>();
        if (_body?.Entity.IsDestroyed != false || !Entity.Components.Contains(_body))
        {
            _body = Entity.GetComponent<Rigidbody>();
            if (_body is null)
            {
                _body = Entity.AddComponent<Rigidbody>();
                _body.Type = RigidbodyType.Kinematic;
            }
            else if (!_body.IsKinematic)
            {
                Log.Warn($"Character Controller on '{Entity.Name}' needs a kinematic Rigidbody; it was switched.");
                _body.Type = RigidbodyType.Kinematic;
            }
        }
        var shape = _capsule.WorldShape(Vector3.Abs(Transform.LossyScale));
        _radius = shape.Size.X;
        _height = shape.Size.Y + 2 * _radius;
    }

    protected internal override void Start() => Prepare();

    /// <summary>Moves by <paramref name="motion"/> (meters, not speed), stopping at and sliding along obstacles.</summary>
    public void Move(Vector3 motion)
    {
        Prepare();
        var start = _capsule!.WorldCenter;
        var center = start;
        bool wasGrounded = IsGrounded;
        HitWall = HitCeiling = false;

        // Ride along with the platform.
        if (wasGrounded && Ground is { Entity.IsDestroyed: false } ground)
        {
            var carried = ground.WorldCenter - _groundPosition;
            if (carried != Vector3.Zero && carried.LengthSquared() < 25f) center = Slide(center, carried with { Y = 0 }, climb: false);
        }

        bool rising = motion.Y > 0;
        center = Slide(center, motion with { Y = 0 }, climb: wasGrounded && !rising);

        IsGrounded = false;
        Ground = null;
        GroundNormal = Vector3.UnitY;
        if (rising)
        {
            if (Sweep(center, new Vector3(0, motion.Y, 0), out var ceiling))
            {
                center.Y += MathF.Max(0, ceiling.Distance - Skin);
                HitCeiling = true;
            }
            else center.Y += motion.Y;
        }
        else center = Fall(center, -motion.Y, wasGrounded);

        LastMotion = center - start;
        Transform.Position += LastMotion;
        if (Ground is not null) _groundPosition = Ground.WorldCenter;
    }

    bool Sweep(Vector3 center, Vector3 motion, out RaycastHit hit)
    {
        // Sweep a little further than asked, to notice walls within the skin.
        float length = motion.Length();
        hit = default;
        if (length < 1e-6f) return false;
        return Physics.SweepCapsule(center, _radius, _height, motion * ((length + Skin) / length), out hit, _capsule!.Layer, _body);
    }

    bool Walkable(Vector3 normal) => normal.Y >= MathF.Cos(SlopeLimit * MathF.PI / 180f) - 1e-3f;

    /// <summary>
    /// The normal of the surface that was hit. A capsule touching an edge reports a direction in between the two
    /// faces, which would make a ledge look like a slope; a ray onto the top face tells them apart.
    /// </summary>
    Vector3 SurfaceNormal(RaycastHit hit)
    {
        if (hit.Normal.Y <= 0.01f) return hit.Normal;
        var inward = -(hit.Normal with { Y = 0 });
        var probe = hit.Point + (inward.LengthSquared() > 1e-8f ? Vector3.Normalize(inward) * 0.01f : Vector3.Zero) + new Vector3(0, 0.05f, 0);
        foreach (var h in Physics.RaycastAll(probe, -Vector3.UnitY, 0.1f))
            if (h.Collider == hit.Collider) return h.Normal;
        return hit.Normal;
    }

    /// <summary>Horizontal movement: follows slopes, climbs steps, slides along walls.</summary>
    Vector3 Slide(Vector3 center, Vector3 motion, bool climb)
    {
        for (int i = 0; i < 4 && motion.LengthSquared() > 1e-10f; i++)
        {
            float length = motion.Length();
            var direction = motion / length;
            if (!Sweep(center, motion, out var hit)) return center + motion;

            float travel = Math.Clamp(hit.Distance - Skin, 0, length);
            center += direction * travel;
            motion = direction * (length - travel);

            var normal = SurfaceNormal(hit);
            bool ledge = Vector3.Dot(normal, hit.Normal) < 0.99f; // the top edge of something, not its side
            if (Walkable(normal) && !ledge)
            {
                // Uphill: keep the horizontal speed and rise with the slope.
                float rise = -(motion.X * normal.X + motion.Z * normal.Z) / normal.Y;
                motion = motion with { Y = rise };
                continue;
            }
            if (climb && StepHeight > 0 && TryStep(ref center, motion)) return center;

            Push(hit, direction);
            HitWall = true;
            var wall = hit.Normal with { Y = 0 };
            if (wall.LengthSquared() < 1e-6f) return center;
            wall = Vector3.Normalize(wall);
            motion = (motion - wall * MathF.Min(0, Vector3.Dot(motion, wall))) with { Y = 0 };
        }
        return center;
    }

    /// <summary>Up, forward and down again: true when that ends on walkable ground higher up.</summary>
    bool TryStep(ref Vector3 center, Vector3 motion)
    {
        var flat = motion with { Y = 0 };
        if (flat.LengthSquared() < 1e-10f) return false;
        float up = StepHeight + Skin;
        if (Sweep(center, new Vector3(0, up, 0), out var ceiling)) up = MathF.Max(0, ceiling.Distance - Skin);
        var raised = center + new Vector3(0, up, 0);

        // Look for the ledge at least a bit ahead, or tiny steps per frame would never get onto it.
        var direction = Vector3.Normalize(flat);
        var ahead = direction * MathF.Max(flat.Length(), _radius * 0.25f);
        if (Sweep(raised, ahead, out _)) return false;
        if (!Sweep(raised + ahead, new Vector3(0, -up, 0), out var floor)) return false;
        if (floor.Distance >= up || !Walkable(SurfaceNormal(floor))) return false;

        var moved = raised + flat;
        float down = up;
        if (Sweep(moved, new Vector3(0, -up, 0), out var under)) down = MathF.Max(0, under.Distance - Skin);
        center = moved - new Vector3(0, down, 0);
        return true;
    }

    /// <summary>Downward movement: lands, sticks to the ground when walking downhill, slides off steep slopes.</summary>
    Vector3 Fall(Vector3 center, float distance, bool wasGrounded)
    {
        // Start above the feet: it may touch the ground already, or a platform may have risen into it since the last frame.
        float lift = MathF.Max(StepHeight, 0.05f);
        if (Sweep(center, new Vector3(0, lift, 0), out var ceiling)) lift = MathF.Max(0, ceiling.Distance - Skin);
        float snap = wasGrounded ? MathF.Max(StepHeight, 0.05f) : 0;
        var from = center + new Vector3(0, lift, 0);
        if (!Sweep(from, new Vector3(0, -(lift + MathF.Max(distance, snap) + Skin), 0), out var hit))
            return center - new Vector3(0, distance, 0);

        float down = MathF.Max(0, hit.Distance - Skin) - lift;
        var normal = SurfaceNormal(hit);
        if (Walkable(normal))
        {
            IsGrounded = true;
            Ground = hit.Collider;
            GroundNormal = normal;
            return center - new Vector3(0, down, 0);
        }
        if (down >= distance) return center - new Vector3(0, distance, 0);
        center.Y -= MathF.Max(0, down);
        // Too steep to stand on: the rest of the fall goes down along the slope.
        float rest = distance - MathF.Max(0, down);
        var slide = new Vector3(0, -rest, 0);
        slide -= hit.Normal * Vector3.Dot(slide, hit.Normal);
        if (slide.LengthSquared() < 1e-10f) return center;
        if (!Sweep(center, slide, out var blocked)) return center + slide;
        return center + Vector3.Normalize(slide) * Math.Clamp(blocked.Distance - Skin, 0, slide.Length());
    }

    void Push(RaycastHit hit, Vector3 direction)
    {
        if (PushForce > 0 && hit.Rigidbody is { IsKinematic: false } other) other.AddForce(direction * PushForce);
    }
}
