using System.Numerics;
using Ephir;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Navigation;

namespace Ephir.Sandbox;

/// <summary>
/// A townsperson who strolls between random spots near home (preferring the stone roads, which are cheaper on the
/// nav grid), stops for a while, and says hello when the hero comes close.
/// </summary>
[ComponentMenu("Town/Villager")]
public sealed class Villager : Component
{
    public string DisplayName = "Villager";
    public string Greeting = "Hello!";
    [Range(1f, 15f), Tooltip("How far from where it started the villager wanders.")] public float WanderRadius = 5f;
    [Tooltip("Seconds to stand still between walks (random in this range).")] public Vector2 PauseTime = new(1.5f, 4f);
    [Tooltip("Child with the sprite and its animator.")] public Entity? Body;
    [Tooltip("Child with a Text Renderer showing the name (and the greeting).")] public Entity? NameTag;

    NavAgent? _agent;
    SpriteRenderer? _sprite;
    SpriteAnimator? _animator;
    TextRenderer? _tag;
    Vector3 _home;
    float _wait, _greetTimer, _greetCooldown;
    Random _random = new();

    protected override void Start()
    {
        _agent = GetComponent<NavAgent>();
        _sprite = Body?.GetComponent<SpriteRenderer>();
        _animator = Body?.GetComponent<SpriteAnimator>();
        _tag = NameTag?.GetComponent<TextRenderer>();
        _home = Transform.Position;
        _random = new Random(DisplayName.GetHashCode());
        _wait = PauseTime.X;
        if (_agent is not null) _agent.Arrived += () => _wait = PauseTime.X + _random.NextSingle() * (PauseTime.Y - PauseTime.X);
        if (_tag is not null) _tag.Text = DisplayName;
    }

    protected override void Update(GameTime time)
    {
        if (_agent is null) return;
        float dt = time.DeltaTime;

        if (!_agent.HasPath && (_wait -= dt) <= 0)
        {
            _wait = 1f; // try again in a second if no spot is found
            if (_agent.Grid?.RandomPoint(_home, WanderRadius, _random, out var spot) == true) _agent.SetDestination(spot);
        }

        Greet(dt);

        var velocity = _agent.Velocity;
        _animator?.SetFloat("Speed", velocity.Length());
        _animator?.SetBool("Grounded", true);
        if (_sprite is not null && MainCamera is { } cam && MathF.Abs(Vector3.Dot(velocity, cam.Right)) > 0.05f)
            _sprite.FlipX = Vector3.Dot(velocity, cam.Right) < 0;
    }

    void Greet(float dt)
    {
        if (_tag is null) return;
        _greetCooldown -= dt;
        if (_greetTimer > 0 && (_greetTimer -= dt) <= 0) _tag.Text = DisplayName;
        if (_greetCooldown > 0 || Scene.FindComponents<HeroController>().FirstOrDefault() is not { } hero) return;
        if (Vector3.Distance(hero.Transform.Position, Transform.Position) > 1.8f) return;
        _tag.Text = Greeting;
        PlaySound("Sounds/greet.wav", 0.7f, pitchVariation: 0.15f);
        _greetTimer = 2.5f;
        _greetCooldown = 10f;
    }
}
