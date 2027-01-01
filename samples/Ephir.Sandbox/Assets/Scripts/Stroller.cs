using System.Numerics;
using Ephir;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.Sandbox;

/// <summary>
/// Walks an animated model in rounds past the children of a route, running where a point's name says "Run", and waves to
/// the camera at every point named "Wave". Shows blending of clips by speed and one-shot clips.
/// </summary>
[ComponentMenu("Village/Stroller")]
public sealed class Stroller : Component
{
    [Tooltip("Its children are the points to pass, in order.")] public Entity? Route;
    [Range(0.2f, 3f), Tooltip("Speed that the Walk clip was made for.")] public float WalkSpeed = 1.35f;
    [Range(1f, 8f), Tooltip("Speed that the Run clip was made for.")] public float RunSpeed = 3.2f;
    [Range(60f, 720f), Tooltip("Degrees per second.")] public float TurnSpeed = 260f;

    ModelAnimator? _animator;
    int _next;
    float _speed;
    bool _waving;

    protected override void Start()
    {
        _animator = GetComponent<ModelAnimator>();
        if (_animator is not null) _animator.ClipFinished += OnClipFinished;
    }

    protected override void OnDestroy()
    {
        if (_animator is not null) _animator.ClipFinished -= OnClipFinished;
    }

    void OnClipFinished(string clip)
    {
        if (clip == "Wave") _waving = false;
    }

    protected override void Update(GameTime time)
    {
        if (_animator is null || Route is not { Children.Count: > 0 } route) return;
        float dt = time.DeltaTime;
        if (_waving)
        {
            if (MainCamera is { } camera) TurnTo(camera.Position, dt);
            return;
        }

        var goal = route.Children[_next % route.Children.Count];
        bool run = goal.Name.Contains("Run"), wave = goal.Name.Contains("Wave");
        var way = (goal.Transform.Position - Transform.Position) with { Y = 0 };
        if (way.Length() < 0.35f)
        {
            _next = (_next + 1) % route.Children.Count;
            if (!wave) return;
            _waving = _animator.Play("Wave", loop: false);
            _speed = 0;
            return;
        }

        _speed += Math.Clamp((run ? RunSpeed : WalkSpeed) - _speed, -3f * dt, 3f * dt);
        TurnTo(goal.Transform.Position, dt);
        Transform.Position += Transform.Forward * _speed * dt;

        // Below walking speed the legs slow down as well, so the feet don't slide.
        _animator.Blend("Walk", "Run", (_speed - WalkSpeed) / (RunSpeed - WalkSpeed));
        _animator.Speed = Math.Clamp(_speed / WalkSpeed, 0.3f, 1f);
    }

    void TurnTo(Vector3 point, float dt)
    {
        _animator!.Speed = 1;
        var way = point - Transform.Position;
        float yaw = MathF.Atan2(-way.X, -way.Z) * 180 / MathF.PI, now = Transform.LocalEulerAngles.Y;
        float turn = MathF.IEEERemainder(yaw - now, 360);
        Transform.LocalEulerAngles = new Vector3(0, now + Math.Clamp(turn, -TurnSpeed * dt, TurnSpeed * dt), 0);
    }
}
