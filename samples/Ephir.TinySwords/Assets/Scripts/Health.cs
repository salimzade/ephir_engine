using System.Numerics;
using Ephir;
using Ephir.Scenes;
using Ephir.Scenes.Animation;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;

namespace Ephir.TinySwords;

public enum Side { Knights, Goblins, Nature }

/// <summary>Can be hurt. Flashes when hit and shows a small bar above itself once it has lost something.</summary>
[ComponentMenu("Tiny Swords/Health")]
public sealed class Health : Component, IRenderer
{
    [Range(1f, 1000f)] public float Max = 30f;
    public Side Side = Side.Goblins;
    [Tooltip("The middle of the body, where arrows go.")] public Vector2 Middle = new(0, 0.35f);
    [Tooltip("Height of the bar above the feet. 0: no bar.")] public float BarHeight = 1.15f;
    [Range(0.2f, 4f)] public float BarWidth = 0.8f;

    float _lost;

    [NotSerialized] public bool Invulnerable { get; set; }
    public float Current => MathF.Max(0, Max - _lost);
    public bool IsDead => Current <= 0;
    public Vector2 Center => Transform.Position.Xy() + Middle;

    /// <summary>How much was lost, and where the blow came from.</summary>
    public event Action<float, Vector2>? Hurt;
    public event Action? Died;

    public void Damage(float amount, Vector2 from)
    {
        if (IsDead || Invulnerable || amount <= 0) return;
        _lost += amount;
        if (GetComponent<SpriteRenderer>() is { } sprite)
            Tween.Value(this, 1f, 0f, 0.18f, t => sprite.Tint = new Color(1 + 4 * t, 1 + 2 * t, 1 + 2 * t));
        Hurt?.Invoke(amount, from);
        if (IsDead) Died?.Invoke();
    }

    public void Heal(float amount) => _lost = MathF.Max(0, _lost - amount);

    public void Render(RenderContext ctx)
    {
        if (BarHeight <= 0 || _lost <= 0 || IsDead) return;
        var middle = Transform.Position + new Vector3(0, BarHeight, 5f);
        float full = Current / Max, height = 0.09f;
        var white = ctx.Textures.White;
        ctx.DrawSprite(white, middle, new Vector2(BarWidth + 0.06f, height + 0.06f), tint: Color.FromSrgb(40, 30, 45));
        var color = Side == Side.Goblins ? Color.FromSrgb(226, 86, 76) : Color.FromSrgb(110, 205, 110);
        ctx.DrawSprite(white, middle + new Vector3(-BarWidth / 2, 0, 0.01f), new Vector2(BarWidth * full, height), tint: color, origin: new Vector2(0, 0.5f));
    }
}
