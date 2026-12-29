using System.Numerics;
using Ephir;
using Ephir.Graphics;
using Ephir.Physics;
using Ephir.Scenes;
using Ephir.Scenes.Saving;
using Ephir.Scenes.Animation;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;

namespace Ephir.Sandbox;

/// <summary>
/// Walks the hero relative to the camera through physics: the rigidbody's velocity follows the "Move" action,
/// gravity and collisions do the rest. "Jump" hops onto low blocks.
/// Feeds the body's <see cref="SpriteAnimator"/> (Speed, Grounded) and squashes the sprite on landing.
/// </summary>
[ComponentMenu("Town/Hero Controller")]
public sealed class HeroController : Component, ISaveable
{
    [Range(0.5f, 12f)] public float Speed = 3.5f;
    [Range(0f, 12f), Tooltip("Upward speed of a jump. 0 turns jumping off.")] public float JumpSpeed = 5f;
    [Tooltip("Child that bobs while walking and flips to face the direction of travel.")] public Entity? Body;
    [Range(0f, 0.3f), Tooltip("Bob while walking, when the body has no Sprite Animator.")] public float BobHeight = 0.06f;
    [Tooltip("Small puff at each footstep (the walk clip's Step events).")] public Prefab? StepDust = new("Prefabs/StepDust.prefab");

    Vector3 _move, _spawn;
    float _walkTime, _airTime;
    bool _grounded = true;
    SpriteAnimator? _animator;

    protected override void Start()
    {
        _spawn = Transform.Position;
        _animator = Body?.GetComponent<SpriteAnimator>();
        if (_animator is not null) _animator.Event += OnAnimationEvent;
    }

    protected override void OnDestroy()
    {
        if (_animator is not null) _animator.Event -= OnAnimationEvent;
    }

    void OnAnimationEvent(string name)
    {
        if (name != "Step") return;
        if (StepDust is not null) Instantiate(StepDust, Transform.Position);
        PlaySound($"Sounds/step_{Random.Shared.Next(1, 4)}.wav", 0.55f, pitchVariation: 0.1f);
    }

    protected override void Update(GameTime time)
    {
        if (MainCamera is not { } camera || Rigidbody is not { } body) return;
        var forward = Vector3.Normalize(camera.Forward with { Y = 0 });
        var right = Vector3.Normalize(camera.Right with { Y = 0 });

        // "Move" is WASD, the arrow keys, the left stick or the d-pad (see Assets/Input.json).
        var input = Input.Axis2D("Move");
        _move = forward * input.Y + right * input.X; // a half-tilted stick walks at half speed

        bool grounded = IsGrounded();
        if (Input.Action("Jump").Pressed && JumpSpeed > 0 && grounded)
        {
            body.Velocity = body.Velocity with { Y = JumpSpeed };
            PlaySound("Sounds/jump.wav", 0.5f);
            grounded = false;
        }
        // Ignore tiny hops (walking over a seam) so the jump clip only plays for real airtime.
        _airTime = grounded ? 0 : _airTime + time.DeltaTime;
        if (grounded && !_grounded && Body is not null)
        {
            Tween.KillAll(Body, complete: true); // a new squash starts from the resting scale
            Tween.PunchScale(Body.Transform, new Vector3(0.18f, -0.18f, 0), 0.3f, wobbles: 1);
            PlaySound("Sounds/land.wav", 0.6f);
        }
        _grounded = grounded || _airTime < 0.08f;
        if (_animator is not null)
        {
            _animator.SetFloat("Speed", _move.Length() * Speed);
            _animator.SetBool("Grounded", _grounded);
        }

        // Fell off the world? Start again.
        if (Transform.Position.Y < -10) Transform.Position = _spawn;

        Animate(time, right);
    }

    // Physics runs in fixed steps, so the velocity is set there too.
    protected override void FixedUpdate(float dt)
    {
        if (Rigidbody is { } body)
            body.Velocity = new Vector3(_move.X * Speed, body.Velocity.Y, _move.Z * Speed);
    }

    bool IsGrounded()
    {
        // A short ray down from just above the feet, ignoring the hero's own collider.
        foreach (var hit in Physics.RaycastAll(Transform.Position + new Vector3(0, 0.1f, 0), -Vector3.UnitY, 0.25f))
            if (hit.Entity != Entity) return true;
        return false;
    }

    void Animate(GameTime time, Vector3 right)
    {
        var bodyTransform = Body?.Transform;
        if (_move == Vector3.Zero)
        {
            _walkTime = 0;
            if (bodyTransform is not null) bodyTransform.LocalPosition = bodyTransform.LocalPosition with { Y = 0 };
            return;
        }
        _walkTime += time.DeltaTime;
        if (Body?.GetComponent<SpriteRenderer>() is { } sprite && MathF.Abs(Vector3.Dot(_move, right)) > 1e-4f)
            sprite.FlipX = Vector3.Dot(_move, right) < 0;
        if (bodyTransform is not null && _animator is null)
            bodyTransform.LocalPosition = bodyTransform.LocalPosition with { Y = MathF.Abs(MathF.Sin(_walkTime * 12f)) * BobHeight };
    }

    // Saves: where the hero stands (and in which direction it was going).
    public void OnSave(SaveData data) => data.Set("position", Transform.Position);

    public void OnLoad(SaveData data)
    {
        Transform.Position = data.Get("position", Transform.Position);
        if (GetComponent<Rigidbody>() is { } body) body.Velocity = Vector3.Zero;
    }
}
