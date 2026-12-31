using System.Numerics;
using Ephir;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.TinySwords;

/// <summary>Keeps the entity in front of what's above it on the screen and behind what's below it.</summary>
[ComponentMenu("Tiny Swords/Sort By Y")]
public sealed class SortByY : Component
{
    [Tooltip("Positive: a bit further in front.")] public float Bias;

    protected override void OnValidate() => Sort();
    protected override void Start() => Sort();
    protected override void Update(GameTime time) => Sort();

    void Sort()
    {
        var p = Transform.Position;
        float z = Flat.Depth(p.Y) + Bias;
        if (p.Z != z) Transform.Position = p with { Z = z };
    }
}

/// <summary>Plays some frames of the sprite's sheet: swaying trees, waves, fire, and one-shot effects such as explosions.</summary>
[ComponentMenu("Tiny Swords/Flip Book")]
public sealed class FlipBook : Component
{
    public int First;
    [Range(1, 64)] public int Count = 8;
    [Range(0.5f, 30f)] public float Fps = 10f;
    public bool Loop = true;
    [Tooltip("Start anywhere in the loop, so neighbors don't move in step.")] public bool RandomStart = true;
    [Tooltip("Remove the entity after the last frame (when not looping).")] public bool DestroyWhenDone;

    float _time;

    protected override void Start()
    {
        if (Loop && RandomStart) _time = Random.Shared.NextSingle() * Count / Fps;
        Show();
    }

    protected override void Update(GameTime time)
    {
        _time += time.DeltaTime;
        if (!Loop && DestroyWhenDone && _time * Fps >= Count) Destroy(Entity);
        else Show();
    }

    void Show()
    {
        if (GetComponent<SpriteRenderer>() is not { } sprite) return;
        int i = (int)(_time * Fps);
        sprite.Frame = First + (Loop ? i % Count : Math.Min(i, Count - 1));
    }
}
