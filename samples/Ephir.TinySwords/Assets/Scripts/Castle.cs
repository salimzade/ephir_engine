using System.Numerics;
using Ephir;
using Ephir.Physics;
using Ephir.Scenes;
using Ephir.Scenes.Animation;
using Ephir.Scenes.Components;

namespace Ephir.TinySwords;

/// <summary>What the goblins are after. Catches fire as it takes damage; when it falls, the game is lost.</summary>
[ComponentMenu("Tiny Swords/Castle")]
public sealed class Castle : Component
{
    [Asset(".png")] public string Ruin = "Sprites/castle_destroyed.png";
    [Tooltip("Lit one after the other as the castle loses health.")] public List<Entity?> Fires = [];

    public event Action? Fell;

    public bool IsStanding => GetComponent<Health>() is { IsDead: false };

    protected override void Start()
    {
        foreach (var fire in Fires)
            if (fire is not null) fire.Active = false;
        if (GetComponent<Health>() is not { } health) return;
        health.Hurt += (_, _) =>
        {
            Tween.KillAll(Entity, complete: true);
            Tween.PunchScale(Transform, new Vector3(0.02f, -0.02f, 0), 0.2f);
            PlaySound("Sounds/hammer.wav", 0.5f, 0.15f);
            ShowFires(health);
        };
        health.Died += () =>
        {
            if (GetComponent<SpriteRenderer>() is { } sprite) sprite.Texture = Ruin;
            PlaySound("Sounds/explosion.wav");
            ShakeCamera(1f);
            Fell?.Invoke();
        };
    }

    public void Repair(float amount)
    {
        if (GetComponent<Health>() is not { IsDead: false } health) return;
        health.Heal(amount);
        ShowFires(health);
    }

    void ShowFires(Health health)
    {
        float lost = 1 - health.Current / health.Max;
        for (int i = 0; i < Fires.Count; i++)
            if (Fires[i] is { } fire) fire.Active = lost >= (i + 1f) / (Fires.Count + 1);
    }

    /// <summary>The point of its walls closest to <paramref name="p"/>.</summary>
    public Vector2 Nearest(Vector2 p)
    {
        if (GetComponent<BoxCollider2D>() is not { } box) return Transform.Position.Xy();
        var middle = Transform.Position.Xy() + box.Offset;
        return Vector2.Clamp(p, middle - box.Size / 2, middle + box.Size / 2);
    }

    public float DistanceTo(Vector2 p) => Vector2.Distance(p, Nearest(p));
}
