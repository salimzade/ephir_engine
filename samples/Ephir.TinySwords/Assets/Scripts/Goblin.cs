using System.Numerics;
using Ephir;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.TinySwords;

public enum GoblinKind
{
    /// <summary>Runs up and swings a torch.</summary>
    Torch,
    /// <summary>Keeps its distance and throws dynamite.</summary>
    Thrower,
    /// <summary>Runs up and blows itself up.</summary>
    Barrel,
}

/// <summary>Heads for the castle along the <see cref="Paths"/>, and goes for the hero when he comes close.</summary>
[ComponentMenu("Tiny Swords/Goblin")]
public sealed class Goblin : Component
{
    public GoblinKind Kind;
    [Range(0.5f, 8f)] public float Speed = 2f;
    [Range(0f, 100f)] public float Damage = 8f;
    [Range(0f, 2f), Tooltip("Share of the damage that stone walls take from a torch.")] public float AgainstWalls = 0.45f;
    [Range(0.3f, 10f), Tooltip("Attacks from this far.")] public float Range = 1f;
    [Range(0f, 10f), Tooltip("Seconds between attacks.")] public float Cooldown = 1.1f;
    [Range(0f, 15f), Tooltip("Leaves its path for a hero this close.")] public float Sight = 4f;
    [Tooltip("Bags of gold it drops.")] public int Gold = 1;
    public Prefab? GoldPrefab = new("Prefabs/Gold.prefab");
    public Prefab? DeathEffect = new("Prefabs/Dead.prefab");
    public Prefab? Dynamite = new("Prefabs/Dynamite.prefab");
    public Prefab? Explosion = new("Prefabs/Explosion.prefab");

    Vector2 _walk, _knock, _aim;
    float _wait, _fuse = -1;
    bool _attacking, _atHero;
    SpriteAnimator? _animator;
    Health? _health;
    Hero? _hero;
    Castle? _castle;
    Paths? _paths;

    protected override void Start()
    {
        _animator = GetComponent<SpriteAnimator>();
        _health = GetComponent<Health>();
        _hero = Scene.FindComponent<Hero>();
        _castle = Scene.FindComponent<Castle>();
        _paths = Scene.FindComponent<Paths>();
        _wait = Random.Shared.NextSingle() * 0.5f;
        if (_animator is not null)
        {
            _animator.Event += name => { if (name == "Hit") Attack(); };
            _animator.ClipFinished += _ => _attacking = false;
        }
        if (_health is not null)
        {
            _health.Hurt += (_, from) =>
            {
                var d = Transform.Position.Xy() - from;
                if (d.LengthSquared() > 1e-4f) _knock += Vector2.Normalize(d) * (Kind == GoblinKind.Barrel ? 3f : 5f);
                if (Kind == GoblinKind.Barrel) return;
                _attacking = false; // a hit breaks off the attack
                _wait = MathF.Max(_wait, 0.45f);
            };
            _health.Died += Die;
        }
    }

    protected override void Update(GameTime time)
    {
        float dt = time.DeltaTime;
        _knock *= MathF.Exp(-9f * dt);
        _wait -= dt;
        _walk = Vector2.Zero;
        if (_fuse >= 0)
        {
            _fuse -= dt;
            if (_fuse < 0) Explode();
            return;
        }
        if (_attacking) return;

        var here = Transform.Position.Xy();
        bool heroUp = _hero?.GetComponent<Health>() is { IsDead: false };
        float toHero = heroUp ? Vector2.Distance(here, _hero!.Transform.Position.Xy()) : float.MaxValue;
        float toCastle = _castle is { IsStanding: true } ? _castle.DistanceTo(here) : float.MaxValue;
        _atHero = toHero < Sight && toHero <= toCastle + 1f;
        if (!_atHero && toCastle == float.MaxValue)
        {
            _animator?.Play("Idle"); // nothing left to do
            return;
        }

        if ((_atHero ? toHero : toCastle) <= Range)
        {
            if (_wait <= 0) StartAttack();
            else _animator?.Play("Idle");
            return;
        }
        // The last steps go straight at him; the rest follows the paths.
        _walk = _atHero && toHero < 1.2f ? Vector2.Normalize(_hero!.Transform.Position.Xy() - here) : _paths?.Direction(here, _atHero) ?? Vector2.Zero;
        if (_walk == Vector2.Zero)
        {
            _animator?.Play("Idle");
            return;
        }
        Face(_walk.X);
        _animator?.Play("Run");
        _walk += Spacing(here) * 0.8f;
    }

    protected override void FixedUpdate(float dt)
    {
        if (Rigidbody2D is { } body) body.Velocity = _walk * Speed + _knock;
    }

    /// <summary>A push away from goblins that are too close.</summary>
    Vector2 Spacing(Vector2 here)
    {
        var push = Vector2.Zero;
        foreach (var other in Scene.FindComponents<Goblin>())
        {
            if (other == this) continue;
            var d = here - other.Transform.Position.Xy();
            float length = d.Length();
            if (length is > 0.001f and < 0.7f) push += d / length * (0.7f - length) / 0.7f;
        }
        return push;
    }

    void StartAttack()
    {
        var here = Transform.Position.Xy();
        _aim = _atHero ? _hero!.Transform.Position.Xy() : _castle!.Nearest(here);
        var d = _aim - here;
        Face(d.X);
        _wait = Cooldown;
        if (Kind == GoblinKind.Barrel)
        {
            _fuse = 0.7f;
            _animator?.Play("Fuse");
            PlaySound("Sounds/fuse.wav", 0.7f);
            return;
        }
        _attacking = true;
        _animator?.Play(Kind == GoblinKind.Thrower ? "Throw" : MathF.Abs(d.X) >= MathF.Abs(d.Y) ? "Side" : d.Y > 0 ? "Up" : "Down", restart: true);
    }

    /// <summary>The frame where the torch lands or the dynamite leaves the hand.</summary>
    void Attack()
    {
        var here = Transform.Position.Xy();
        if (Kind == GoblinKind.Thrower)
        {
            if (Dynamite is null) return;
            var stick = Instantiate(Dynamite, Flat.At(here + new Vector2(0, 0.4f), 0.05f));
            stick.GetComponent<Dynamite>()?.Throw(_aim, Damage);
            PlaySound("Sounds/swing.wav", 0.4f);
            return;
        }
        PlaySound("Sounds/swing.wav", 0.35f, 0.15f);
        if (_atHero)
        {
            // He may have stepped out of the way since the swing began.
            if (_hero is not null && Vector2.Distance(here, _hero.Transform.Position.Xy()) <= Range + 0.35f)
                _hero.GetComponent<Health>()?.Damage(Damage, here);
        }
        else _castle?.GetComponent<Health>()?.Damage(Damage * AgainstWalls, here);
    }

    void Die()
    {
        if (Kind == GoblinKind.Barrel)
        {
            Explode();
            return;
        }
        if (DeathEffect is not null) Instantiate(DeathEffect, Transform.Position);
        DropGold();
        Destroy(Entity);
    }

    void Explode()
    {
        DropGold();
        var at = Transform.Position;
        Destroy(Entity); // first, so the blast doesn't find it again
        if (Explosion is not null) Instantiate(Explosion, at + new Vector3(0, 0.2f, 0.3f)).GetComponent<Explosion>()?.Go(Damage);
    }

    void DropGold()
    {
        for (int i = 0; i < Gold && GoldPrefab is not null; i++)
        {
            var offset = Gold == 1 ? Vector2.Zero : new Vector2(Random.Shared.NextSingle() - 0.5f, Random.Shared.NextSingle() - 0.5f);
            Instantiate(GoldPrefab, Flat.At(Transform.Position.Xy() + offset));
        }
    }

    void Face(float x)
    {
        if (MathF.Abs(x) > 0.05f && GetComponent<SpriteRenderer>() is { } sprite) sprite.FlipX = x < 0;
    }
}
