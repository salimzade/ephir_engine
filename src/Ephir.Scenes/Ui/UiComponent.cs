using System.Numerics;
using Ephir.Graphics;
using Ephir.Render2D;
using Ephir.Render2D.Text;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Ui;

/// <summary>Base for UI parts (panels, text, buttons…). Keeps a <see cref="UiTransform"/> on the entity.</summary>
public abstract class UiComponent : Component
{
    /// <summary>The entity's placement in the canvas (added if missing).</summary>
    public UiTransform UiTransform => GetComponent<UiTransform>() ?? Entity.AddComponent<UiTransform>();

    /// <summary>Where the element was placed in the last layout, in canvas units.</summary>
    public UiRect Rect => UiTransform.Rect;

    /// <summary>Clicks on this part stop here instead of reaching the game (panels and buttons do, text doesn't).</summary>
    public virtual bool BlocksPointer => false;

    protected internal override void Awake()
    {
        if (GetComponent<UiTransform>() is null) Entity.AddComponent<UiTransform>();
    }

    /// <summary>Draws the part. Coordinates are canvas units; the context converts to pixels.</summary>
    protected internal virtual void Draw(UiDrawContext ctx) { }

    /// <summary>Draws on top of the entity's children (scrollbars, overlays).</summary>
    protected internal virtual void DrawAfterChildren(UiDrawContext ctx) { }
}

/// <summary>Drawing helpers for UI parts, in canvas units.</summary>
public sealed class UiDrawContext
{
    internal UiDrawContext(QuadBatch batch, TextureCache textures, FontCache fonts, float scale, double time)
    {
        Batch = batch;
        Textures = textures;
        Fonts = fonts;
        Scale = scale;
        Time = time;
    }

    internal QuadBatch Batch { get; }
    public TextureCache Textures { get; }
    public FontCache Fonts { get; }

    /// <summary>Pixels per canvas unit.</summary>
    public float Scale { get; }

    /// <summary>Real time in seconds, for blinking carets and the like (runs while paused).</summary>
    public double Time { get; }

    /// <summary>Opacity inherited from <see cref="UiTransform.Opacity"/> of the element and its parents.</summary>
    public float Alpha { get; internal set; } = 1f;

    internal Color Fade(Color c) => c with { A = c.A * Alpha };

    readonly Stack<PixelRect?> _clips = new();
    PixelRect? _clip;

    /// <summary>Clips what's drawn next to <paramref name="r"/> (within any clip already active) until <see cref="PopClip"/>.</summary>
    public void PushClip(UiRect r)
    {
        _clips.Push(_clip);
        var px = new PixelRect((int)MathF.Floor(r.X * Scale), (int)MathF.Floor(r.Y * Scale),
            (int)MathF.Ceiling(r.Width * Scale), (int)MathF.Ceiling(r.Height * Scale));
        _clip = _clip is { } outer ? px.Intersect(outer) : px;
        Batch.SetClip(_clip);
    }

    public void PopClip()
    {
        _clip = _clips.Count > 0 ? _clips.Pop() : null;
        Batch.SetClip(_clip);
    }

    /// <summary>A solid or textured rectangle.</summary>
    public void Rect(UiRect r, Color color, Texture2D? texture = null, Vector2? uvMin = null, Vector2? uvMax = null)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        Batch.DrawRect(texture ?? Textures.White, r.Min * Scale, r.Max * Scale, Fade(color), uvMin, uvMax);
    }

    /// <summary>A nine-slice panel: <paramref name="border"/> texels of the texture's edge keep their size.</summary>
    public void NineSlice(UiRect r, Texture2D texture, float border, float borderScale, Color color)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        Batch.DrawNineSlice(texture, r.Min * Scale, r.Max * Scale, border, borderScale * Scale, Fade(color));
    }

    /// <summary>Lays out text for drawing at <paramref name="fontSize"/> canvas units (cached by the caller).</summary>
    public TextLayout LayoutText(Font font, string text, float fontSize, float maxWidth, TextAlign align) =>
        font.Atlas.Layout(text, fontSize * Scale, float.IsInfinity(maxWidth) ? maxWidth : maxWidth * Scale, align);

    /// <summary>Draws text laid out with <see cref="LayoutText"/>, its top-left at <paramref name="position"/> (canvas units).</summary>
    public void Text(Font font, TextLayout layout, Vector2 position, float fontSize, Color color,
        Color outlineColor = default, float outlineWidth = 0)
    {
        var origin = position * Scale;
        Batch.DrawText(font, layout, new Vector3(origin, 0), Vector3.UnitX, Vector3.UnitY, fontSize * Scale,
            Fade(color), Fade(outlineColor), outlineWidth * Scale);
    }
}
