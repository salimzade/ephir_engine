using System.Numerics;
using Ephir;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Ui;

namespace Ephir.TinySwords;

/// <summary>The knight: walks, swings the sword toward the mouse (or where he looks), dashes, and gets back up at the castle.</summary>
[ComponentMenu("Tiny Swords/Hero")]
public sealed class Hero : Component
{
    [Range(1f, 10f)] public float Speed = 4.2f;
    [Range(1f, 100f)] public float Damage = 12f;
    [Range(0.5f, 4f)] public float Reach = 1.45f;
    [Range(4f, 30f)] public float DashSpeed = 13f;
    [Range(0f, 5f)] public float DashCooldown = 0.7f;
    [Range(1f, 20f)] public float RespawnTime = 5f;
    public Prefab? DeathEffect = new("Prefabs/Dead.prefab");
    public Prefab? Dust = new("Prefabs/Dust.prefab");

    Vector2 _move, _look = Vector2.UnitX, _swing, _knock, _dash, _home;
    float _dashLeft, _dashWait, _respawn;
    bool _attacking, _again, _second;
    SpriteAnimator? _animator;
    Health? _health;

    /// <summary>Set by the menus: off while one is open.</summary>
    [NotSerialized] public bool Controllable { get; set; }

    /// <summary>Seconds until he is back, or 0.</summary>
    public float RespawnIn => _respawn;

    protected override void Start()
    {
        _home = Transform.Position.Xy();
        _animator = GetComponent<SpriteAnimator>();
        _health = GetComponent<Health>();
        if (_animator is not null)
        {
            _animator.Event += OnAnimationEvent;
            _animator.ClipFinished += _ => EndSwing();
        }
        if (_health is not null)
        {
            _health.Hurt += (_, from) =>
            {
                _knock += Away(from) * 4f;
                PlaySound("Sounds/hurt.wav", 0.6f);
                ShakeCamera(0.25f);
            };
            _health.Died += Fall;
        }
    }

    protected override void Update(GameTime time)
    {
        float dt = time.DeltaTime;
        if (_respawn > 0)
        {
            _respawn = MathF.Max(0, _respawn - dt);
            if (_respawn == 0) GetUp();
            return;
        }
        _dashWait -= dt;
        _dashLeft -= dt;
        _knock *= MathF.Exp(-9f * dt);
        if (_health is not null) _health.Invulnerable = _dashLeft > 0;

        _move = Controllable ? Input.Axis2D("Move") : Vector2.Zero;
        if (_move.LengthSquared() > 1) _move = Vector2.Normalize(_move);
        if (Controllable && dt > 0)
        {
            if (Input.Action("Attack").Pressed && !UiCanvas.IsPointerOverUi(Scene))
            {
                if (_attacking) _again = true; // a click during a swing leads into the next one
                else Swing();
            }
            if (Input.Action("Dash").Pressed && _dashWait <= 0) Dash();
        }

        if (_attacking) return;
        if (_move.LengthSquared() > 0.01f)
        {
            _look = Vector2.Normalize(_move);
            Face(_look.X);
            _animator?.Play("Run");
        }
        else _animator?.Play("Idle");
    }

    protected override void FixedUpdate(float dt)
    {
        if (Rigidbody2D is not { } body) return;
        body.Velocity = _respawn > 0 ? Vector2.Zero
            : _dashLeft > 0 ? _dash * DashSpeed
            : _move * Speed * (_attacking ? 0.35f : 1f) + _knock;
    }

    void Swing()
    {
        _swing = _look;
        if (!Input.UsingGamepad && MouseRay() is { } ray && ray.Origin.Xy() - Transform.Position.Xy() is var toMouse && toMouse.Length() > 0.3f)
            _swing = Vector2.Normalize(toMouse);
        _look = _swing;
        Face(_swing.X);
        string clip = MathF.Abs(_swing.X) >= MathF.Abs(_swing.Y) ? "Side" : _swing.Y > 0 ? "Up" : "Down";
        _second = !_second;
        _attacking = true;
        _again = false;
        _animator?.Play(clip + (_second ? "1" : "2"), restart: true);
    }

    void EndSwing()
    {
        if (!_attacking) return;
        _attacking = false;
        if (_again && Controllable) Swing();
    }

    void OnAnimationEvent(string name)
    {
        if (name == "Step") PlaySound($"Sounds/step_{Random.Shared.Next(1, 4)}.wav", 0.25f, 0.1f);
        if (name != "Hit") return;
        PlaySound("Sounds/swing.wav", 0.7f, 0.1f);
        var here = Transform.Position.Xy();
        bool hit = false;
        foreach (var other in Scene.FindComponents<Health>().ToArray())
        {
            if (other.Side == Side.Knights || other.IsDead || !other.IsActive) continue;
            var d = other.Transform.Position.Xy() - here;
            float distance = d.Length();
            // A wide arc in front, and whatever stands right next to him.
            if (distance > Reach || (distance > 0.6f && Vector2.Dot(d / distance, _swing) < 0.25f)) continue;
            other.Damage(Damage, here);
            hit = true;
        }
        if (!hit) return;
        PlaySound("Sounds/hit.wav", 0.8f);
        ShakeCamera(0.12f);
        Game.Freeze(0.035f);
    }

    void Dash()
    {
        _dash = _move.LengthSquared() > 0.01f ? Vector2.Normalize(_move) : _look;
        _dashLeft = 0.16f;
        _dashWait = DashCooldown;
        _attacking = _again = false;
        PlaySound("Sounds/dash.wav", 0.6f);
        if (Dust is not null) Instantiate(Dust, Transform.Position);
    }

    void Fall()
    {
        _respawn = RespawnTime;
        _attacking = _again = false;
        _move = _knock = Vector2.Zero;
        if (DeathEffect is not null) Instantiate(DeathEffect, Transform.Position);
        Show(false);
    }

    void GetUp()
    {
        Transform.Position = Flat.At(_home);
        _health?.Heal(_health.Max);
        Show(true);
        PlaySound("Sounds/heal.wav", 0.6f);
    }

    void Show(bool visible)
    {
        if (GetComponent<SpriteRenderer>() is { } sprite) sprite.Enabled = visible;
    }

    void Face(float x)
    {
        if (MathF.Abs(x) > 0.05f && GetComponent<SpriteRenderer>() is { } sprite) sprite.FlipX = x < 0;
    }

    Vector2 Away(Vector2 from) => Transform.Position.Xy() - from is var d && d.LengthSquared() > 1e-4f ? Vector2.Normalize(d) : Vector2.UnitX;
}
