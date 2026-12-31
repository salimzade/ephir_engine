using System.Numerics;
using Ephir;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.TinySwords;

/// <summary>Gold or meat on the ground. Flies to the hero when he is near.</summary>
[ComponentMenu("Tiny Swords/Pickup")]
public sealed class Pickup : Component
{
    public int Gold;
    public float Healing;
    [Range(0f, 10f)] public float PullDistance = 2f;
    [Range(0f, 300f), Tooltip("Gold left lying collects itself after this many seconds. 0: never.")] public float CollectAfter = 12f;

    float _age, _speed;

    protected override void Update(GameTime time)
    {
        _age += time.DeltaTime;
        if (_age < 0.6f || Scene.FindComponent<Hero>() is not { RespawnIn: 0 } hero || hero.GetComponent<Health>() is not { } health) return;
        if (Healing > 0 && health.Current >= health.Max) return; // leave it for later
        var d = hero.Transform.Position.Xy() + new Vector2(0, 0.2f) - Transform.Position.Xy();
        if (d.Length() > PullDistance && _speed == 0 && !(CollectAfter > 0 && _age > CollectAfter)) return;
        _speed += 22f * time.DeltaTime;
        float step = _speed * time.DeltaTime;
        if (d.Length() > step + 0.25f)
        {
            Transform.Position += new Vector3(Vector2.Normalize(d) * step, 0);
            return;
        }
        if (Gold > 0) Scene.FindComponent<WaveDirector>()?.Earn(Gold);
        if (Healing > 0) health.Heal(Healing);
        PlaySound(Gold > 0 ? "Sounds/coin.wav" : "Sounds/heal.wav", 0.55f);
        Destroy(Entity);
    }
}

/// <summary>Hops about its meadow. Gives meat, if the hero has the heart.</summary>
[ComponentMenu("Tiny Swords/Sheep")]
public sealed class Sheep : Component
{
    [Range(0.2f, 5f)] public float Speed = 0.9f;
    [Range(0f, 8f)] public float Roam = 1.6f;
    public Prefab? Meat = new("Prefabs/Meat.prefab");

    Vector2 _home, _goal, _walk;
    float _wait;

    protected override void Start()
    {
        _home = _goal = Transform.Position.Xy();
        _wait = Random.Shared.NextSingle() * 4f;
        if (GetComponent<Health>() is not { } health) return;
        health.Died += () =>
        {
            if (Meat is not null) Instantiate(Meat, Transform.Position);
            Destroy(Entity);
        };
    }

    protected override void Update(GameTime time)
    {
        _wait -= time.DeltaTime;
        var d = _goal - Transform.Position.Xy();
        if (_wait <= 0)
        {
            float angle = Random.Shared.NextSingle() * MathF.Tau;
            _goal = _home + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * Roam * Random.Shared.NextSingle();
            _wait = 3f + Random.Shared.NextSingle() * 4f;
        }
        bool walking = d.Length() > 0.1f;
        _walk = walking ? Vector2.Normalize(d) * Speed : Vector2.Zero;
        GetComponent<SpriteAnimator>()?.Play(walking ? "Hop" : "Idle");
        if (walking && GetComponent<SpriteRenderer>() is { } sprite) sprite.FlipX = d.X < 0;
    }

    protected override void FixedUpdate(float dt)
    {
        if (Rigidbody2D is { } body) body.Velocity = _walk;
    }
}
