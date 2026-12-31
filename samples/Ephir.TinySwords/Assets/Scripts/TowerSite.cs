using System.Numerics;
using Ephir;
using Ephir.Scenes;
using Ephir.Scenes.Animation;
using Ephir.Scenes.Components;

namespace Ephir.TinySwords;

/// <summary>A foundation the hero can pay for: a pawn builds a tower with an archer on it, who shoots at goblins by himself.</summary>
[ComponentMenu("Tiny Swords/Tower Site")]
public sealed class TowerSite : Component
{
    [Tooltip("Price of each level.")] public int[] Costs = [50, 80, 120];
    [Tooltip("Picture of each level.")] public string[] Looks = ["Sprites/tower_1.png", "Sprites/tower_2.png", "Sprites/tower_3.png"];
    [Range(1f, 15f)] public float Range = 5.5f;
    public float Damage = 10f;
    [Range(0.2f, 5f), Tooltip("Seconds between shots at level 1.")] public float Interval = 1.5f;
    [Range(0f, 10f)] public float BuildTime = 2.2f;
    public Entity? Pawn;
    public Entity? Archer;
    [Tooltip("Text shown while the hero stands here.")] public Entity? Prompt;
    public Prefab? ArrowPrefab = new("Prefabs/Arrow.prefab");
    public Prefab? Dust = new("Prefabs/Dust.prefab");

    float _building, _wait;
    Health? _target;
    WaveDirector? _director;

    /// <summary>0: just the foundation.</summary>
    public int Level { get; private set; }

    protected override void Start()
    {
        _director = Scene.FindComponent<WaveDirector>();
        if (Archer is not null) Archer.Active = false;
        if (Prompt is not null) Prompt.Active = false;
        if (Archer?.GetComponent<SpriteAnimator>() is { } archer)
        {
            archer.Event += name => { if (name == "Shoot") Shoot(); };
            archer.ClipFinished += _ => archer.Play("Idle");
        }
        if (Pawn?.GetComponent<SpriteAnimator>() is { } pawn)
            pawn.Event += name => { if (name == "Knock") PlaySound("Sounds/hammer.wav", 0.5f, 0.12f); };
    }

    protected override void Update(GameTime time)
    {
        if (_building > 0)
        {
            _building -= time.DeltaTime;
            if (_building <= 0) Finish();
        }
        ShowPrompt();
        if (Level == 0 || Archer?.GetComponent<SpriteAnimator>() is not { } archer) return;
        _wait -= time.DeltaTime;
        if (_wait > 0 || FindTarget() is not { } target) return;
        _target = target;
        _wait = Interval / (1 + 0.45f * (Level - 1));
        var d = target.Center - Archer.Transform.Position.Xy();
        if (Archer.GetComponent<SpriteRenderer>() is { } sprite) sprite.FlipX = d.X < 0;
        float angle = MathF.Atan2(d.Y, MathF.Abs(d.X)) * 180f / MathF.PI;
        archer.Play(angle switch { > 67 => "Up", > 22 => "UpSide", > -22 => "Side", > -67 => "DownSide", _ => "Down" }, restart: true);
    }

    Health? FindTarget()
    {
        var here = Transform.Position.Xy();
        Health? best = null;
        float bestDistance = Range;
        foreach (var goblin in Scene.FindComponents<Goblin>())
            if (goblin.GetComponent<Health>() is { IsDead: false } health && Vector2.Distance(here, goblin.Transform.Position.Xy()) is var d && d < bestDistance)
                (best, bestDistance) = (health, d);
        return best;
    }

    void Shoot()
    {
        if (_target is not { IsDead: false, Entity.IsDestroyed: false } || Archer is null || ArrowPrefab is null) return;
        var arrow = Instantiate(ArrowPrefab, Archer.Transform.Position with { Z = 4f } + new Vector3(0, 0.35f, 0));
        arrow.GetComponent<Arrow>()?.Shoot(_target, Damage * (1 + 0.4f * (Level - 1)));
        PlaySound("Sounds/arrow.wav", 0.5f, 0.12f);
    }

    void ShowPrompt()
    {
        if (Prompt is null) return;
        bool near = _building <= 0 && Level < Costs.Length && Scene.FindComponent<Hero>() is { Controllable: true, RespawnIn: 0 } hero &&
                    Vector2.Distance(hero.Transform.Position.Xy(), Transform.Position.Xy()) < 1.9f;
        Prompt.Active = near;
        if (!near || _director is null) return;
        int cost = Costs[Level];
        bool enough = _director.Gold >= cost;
        if (Prompt.GetComponent<TextRenderer>() is { } text)
        {
            text.Text = $"[{(Input.UsingGamepad ? "A" : "E")}] {(Level == 0 ? "Build" : "Upgrade")} · {cost} gold";
            text.Color = enough ? Color.White : Color.FromSrgb(255, 150, 140);
        }
        if (!Input.Action("Build").Pressed) return;
        if (!_director.Spend(cost))
        {
            PlaySound("Sounds/hurt.wav", 0.3f);
            return;
        }
        _building = BuildTime;
        Pawn?.GetComponent<SpriteAnimator>()?.Play("Build");
    }

    void Finish()
    {
        if (GetComponent<SpriteRenderer>() is { } sprite && Level < Looks.Length) sprite.Texture = Looks[Level];
        Level++;
        if (Archer is not null) Archer.Active = true;
        Pawn?.GetComponent<SpriteAnimator>()?.Play("Idle");
        Tween.PunchScale(Transform, new Vector3(-0.08f, 0.14f, 0), 0.45f);
        PlaySound("Sounds/built.wav", 0.7f, 0);
        if (Dust is not null) Instantiate(Dust, Transform.Position + new Vector3(0, 0.2f, 0.2f));
    }
}
