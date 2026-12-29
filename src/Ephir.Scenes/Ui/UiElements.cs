using System.Numerics;
using Ephir.Render2D.Text;

namespace Ephir.Scenes.Ui;

/// <summary>A colored or textured rectangle: backgrounds, frames, buttons. Textures can be nine-sliced.</summary>
[ComponentMenu("UI/Panel")]
public sealed class UiPanel : UiComponent
{
    public Color Color = Color.FromSrgb(26, 28, 41, 235);

    [Asset(".png", ".jpg", ".jpeg", ".bmp", ".tga", ".gif"), Tooltip("Empty: a solid color.")]
    public string Texture = "";

    [Tooltip("Nine-slice border in texels: the texture's edges keep their size while the middle stretches. 0: stretch the whole image.")]
    public int Border;

    [Tooltip("Canvas units per texel of the border (pixel art frames: 2–4).")]
    public float BorderScale = 3f;

    [Tooltip("Clicks on the panel stop here instead of reaching the game.")]
    public bool BlockClicks = true;

    /// <summary>Multiplied with <see cref="Color"/>; set by a <see cref="UiSelectable"/> for hover and press. Not saved.</summary>
    [NotSerialized] public Color StateTint = Color.White;

    public override bool BlocksPointer => BlockClicks;

    protected internal override void Draw(UiDrawContext ctx)
    {
        var color = new Color(Color.R * StateTint.R, Color.G * StateTint.G, Color.B * StateTint.B, Color.A * StateTint.A);
        var texture = ctx.Textures.Get(Texture);
        if (texture is not null && Border > 0) ctx.NineSlice(Rect, texture, Border, BorderScale, color);
        else ctx.Rect(Rect, color, texture);
    }
}

/// <summary>A picture: icons, portraits, logos.</summary>
[ComponentMenu("UI/Image")]
public sealed class UiImage : UiComponent
{
    [Asset(".png", ".jpg", ".jpeg", ".bmp", ".tga", ".gif")]
    public string Texture = "";

    public Color Tint = Color.White;

    [Tooltip("Keep the image's proportions inside the rectangle.")]
    public bool PreserveAspect = true;

    protected internal override void Draw(UiDrawContext ctx)
    {
        var texture = ctx.Textures.Get(Texture);
        if (texture is null) return;
        var r = Rect;
        if (PreserveAspect && texture.Height > 0 && r.Height > 0)
        {
            float aspect = texture.Width / (float)texture.Height;
            float w = MathF.Min(r.Width, r.Height * aspect), h = w / aspect;
            r = new UiRect(r.X + (r.Width - w) * 0.5f, r.Y + (r.Height - h) * 0.5f, w, h);
        }
        ctx.Rect(r, Tint, texture);
    }
}

public enum UiVerticalAlign { Top, Middle, Bottom }

/// <summary>Text in the UI, from a distance-field font: sharp at any resolution, optional outline.</summary>
[ComponentMenu("UI/Text")]
public sealed class UiText : UiComponent, IUiSizeProvider
{
    public string Text = "Text";

    [Asset(".ttf"), Tooltip("A TrueType font in Assets. Empty: the built-in font.")]
    public string Font = "";

    [Tooltip("Font size in canvas units.")]
    public float FontSize = 24f;

    public Color Color = Color.White;

    public TextAlign Align = TextAlign.Center;

    public UiVerticalAlign VerticalAlign = UiVerticalAlign.Middle;

    [Tooltip("Break long lines to fit the width.")]
    public bool Wrap;

    public Color OutlineColor = new(0f, 0f, 0f, 0.8f);

    [Range(0f, 8f), Tooltip("Outline thickness in canvas units. 0: none.")]
    public float OutlineWidth;

    [Tooltip("In a layout, take the text's own size instead of Size (wraps at Size.x when Wrap is on).")]
    public bool AutoSize;

    TextLayout? _layout;
    (string, Render2D.Text.Font, float, float, TextAlign) _key;

    Vector2? IUiSizeProvider.PreferredSize(UiLayoutContext ctx)
    {
        if (!AutoSize || ctx.Fonts is null) return null;
        var atlas = ctx.Fonts.Get(Font).Atlas;
        float max = Wrap ? UiTransform.Size.X : float.PositiveInfinity;
        var size = atlas.Measure(Text ?? "", FontSize, max);
        return new Vector2(Wrap ? UiTransform.Size.X : MathF.Ceiling(size.X), MathF.Ceiling(size.Y));
    }

    protected internal override void Draw(UiDrawContext ctx)
    {
        if (string.IsNullOrEmpty(Text) || FontSize <= 0) return;
        var font = ctx.Fonts.Get(Font);
        var r = Rect;
        float max = Wrap ? r.Width : float.PositiveInfinity;
        var key = (Text, font, FontSize * ctx.Scale, Wrap ? r.Width * ctx.Scale : -1, Align);
        if (_layout is null || key != _key)
        {
            _layout = ctx.LayoutText(font, Text, FontSize, max, Align);
            _key = key;
        }
        var size = _layout.Size / ctx.Scale;
        float x = Wrap ? r.X : r.X + Align switch
        {
            TextAlign.Center => (r.Width - size.X) * 0.5f,
            TextAlign.Right => r.Width - size.X,
            _ => 0f,
        };
        float y = r.Y + VerticalAlign switch
        {
            UiVerticalAlign.Middle => (r.Height - size.Y) * 0.5f,
            UiVerticalAlign.Bottom => r.Height - size.Y,
            _ => 0f,
        };
        ctx.Text(font, _layout, new Vector2(x, y), FontSize, Color, OutlineColor, OutlineWidth);
    }
}

public enum UiFillDirection { LeftToRight, RightToLeft, BottomToTop, TopToBottom }

/// <summary>A bar that fills with <see cref="Value"/>: health, loading, goals.</summary>
[ComponentMenu("UI/Progress Bar")]
public sealed class UiProgressBar : UiComponent
{
    [Range(0f, 1f)] public float Value = 0.5f;
    public Color BackgroundColor = new(0f, 0f, 0f, 0.5f);
    public Color FillColor = Color.FromSrgb(89, 204, 102);
    public UiFillDirection Direction = UiFillDirection.LeftToRight;
    [Tooltip("Gap between the background's edge and the fill, in canvas units.")]
    public float Padding = 2f;

    protected internal override void Draw(UiDrawContext ctx)
    {
        var r = Rect;
        ctx.Rect(r, BackgroundColor);
        var inner = r.Inset(Padding);
        float v = Math.Clamp(Value, 0f, 1f);
        var fill = Direction switch
        {
            UiFillDirection.RightToLeft => inner with { X = inner.Right - inner.Width * v, Width = inner.Width * v },
            UiFillDirection.BottomToTop => inner with { Y = inner.Bottom - inner.Height * v, Height = inner.Height * v },
            UiFillDirection.TopToBottom => inner with { Height = inner.Height * v },
            _ => inner with { Width = inner.Width * v },
        };
        ctx.Rect(fill, FillColor);
    }
}
