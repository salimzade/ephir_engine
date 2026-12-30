using System.Numerics;

namespace Ephir.Scenes.Ui;

/// <summary>Where a UI element sits in its parent: a corner, an edge, the middle, or stretched along one or both axes.</summary>
public enum UiAnchor
{
    TopLeft, Top, TopRight,
    Left, Center, Right,
    BottomLeft, Bottom, BottomRight,
    /// <summary>Full width along the top edge.</summary>
    StretchTop,
    /// <summary>Full width through the middle.</summary>
    StretchMiddle,
    /// <summary>Full width along the bottom edge.</summary>
    StretchBottom,
    /// <summary>Full height along the left edge.</summary>
    StretchLeft,
    /// <summary>Full height through the center.</summary>
    StretchCenter,
    /// <summary>Full height along the right edge.</summary>
    StretchRight,
    /// <summary>Covers the whole parent (minus <see cref="UiTransform.Margin"/>).</summary>
    Fill,
}

/// <summary>A rectangle in canvas units, origin top-left, y down.</summary>
public readonly record struct UiRect(float X, float Y, float Width, float Height)
{
    public Vector2 Min => new(X, Y);
    public Vector2 Max => new(X + Width, Y + Height);
    public Vector2 Size => new(Width, Height);
    public Vector2 Center => new(X + Width * 0.5f, Y + Height * 0.5f);
    public float Right => X + Width;
    public float Bottom => Y + Height;

    public bool Contains(Vector2 p) => p.X >= X && p.Y >= Y && p.X < X + Width && p.Y < Y + Height;

    /// <summary>Shrinks by left, top, right, bottom.</summary>
    public UiRect Inset(Vector4 ltrb) => new(X + ltrb.X, Y + ltrb.Y, MathF.Max(0, Width - ltrb.X - ltrb.Z), MathF.Max(0, Height - ltrb.Y - ltrb.W));
    public UiRect Inset(float all) => Inset(new Vector4(all));
    public UiRect Offset(Vector2 by) => this with { X = X + by.X, Y = Y + by.Y };

    public UiRect Intersect(UiRect o)
    {
        float x0 = MathF.Max(X, o.X), y0 = MathF.Max(Y, o.Y), x1 = MathF.Min(Right, o.Right), y1 = MathF.Min(Bottom, o.Bottom);
        return new UiRect(x0, y0, MathF.Max(0, x1 - x0), MathF.Max(0, y1 - y0));
    }
}

/// <summary>
/// Places an entity in a <see cref="UiCanvas"/>: anchored to a point or edge of its parent, offset in canvas units.
/// Every UI part (panel, text, button…) needs one; it's added automatically.
/// </summary>
[ComponentMenu("UI/UI Transform")]
public sealed class UiTransform : Component
{
    [Tooltip("The point or edges of the parent this element is attached to.")]
    public UiAnchor Anchor = UiAnchor.Center;

    [Tooltip("Moves the element from its anchor, in canvas units: x right, y down.")]
    public Vector2 Offset;

    [Tooltip("Width and height, for axes that don't stretch.")]
    public Vector2 Size = new(160, 48);

    [Tooltip("Gaps to the parent's edges on stretched axes: left, top, right, bottom.")]
    public Vector4 Margin;

    [Range(0f, 1f), Tooltip("Opacity of this element and everything under it (fade whole menus).")]
    public float Opacity = 1f;

    /// <summary>Where the element was placed in the last layout, in canvas units.</summary>
    public UiRect Rect { get; internal set; }

    /// <summary>The rectangle it was placed in: its parent's, or the canvas.</summary>
    public UiRect ParentRect { get; internal set; }

    /// <summary>A parent <see cref="UiLayout"/> decides where it goes; only its size and offset count.</summary>
    public bool InLayout { get; internal set; }

    /// <summary>
    /// Changes offset, size and margins so the element covers <paramref name="rect"/> (canvas units), keeping its anchor.
    /// Uses the parent's place from the last layout. With another <paramref name="anchor"/> the element stays where it is
    /// but follows other edges of its parent from now on.
    /// </summary>
    public void SetRect(UiRect rect, UiAnchor? anchor = null)
    {
        if (anchor is { } a) Anchor = a;
        var parent = ParentRect;
        rect = rect with { Width = MathF.Max(0, rect.Width), Height = MathF.Max(0, rect.Height) };
        if (InLayout)
        {
            Offset += rect.Min - Rect.Min;
            Size = rect.Size;
            Rect = rect;
            return;
        }
        var (hx, sx) = Horizontal(Anchor);
        var (vy, sy) = Vertical(Anchor);
        if (sx)
        {
            Offset.X = 0;
            Margin.X = rect.X - parent.X;
            Margin.Z = parent.Right - rect.Right;
        }
        else
        {
            Size.X = rect.Width;
            Offset.X = rect.X - parent.X - hx * (parent.Width - rect.Width);
        }
        if (sy)
        {
            Offset.Y = 0;
            Margin.Y = rect.Y - parent.Y;
            Margin.W = parent.Bottom - rect.Bottom;
        }
        else
        {
            Size.Y = rect.Height;
            Offset.Y = rect.Y - parent.Y - vy * (parent.Height - rect.Height);
        }
        Rect = rect;
    }

    /// <summary>Set by a parent <see cref="UiLayout"/> that placed this element itself this frame.</summary>
    internal bool PlacedByLayout;

    /// <summary>The size a parent <see cref="UiLayout"/> should give this element (text can size itself).</summary>
    internal Vector2 PreferredSize(UiLayoutContext ctx)
    {
        foreach (var c in Entity.Components)
            if (c is IUiSizeProvider p && c.Enabled && p.PreferredSize(ctx) is { } s) return s;
        return Size;
    }

    static (float Anchor, bool Stretch) Horizontal(UiAnchor a) => a switch
    {
        UiAnchor.TopLeft or UiAnchor.Left or UiAnchor.BottomLeft or UiAnchor.StretchLeft => (0f, false),
        UiAnchor.Top or UiAnchor.Center or UiAnchor.Bottom or UiAnchor.StretchCenter => (0.5f, false),
        UiAnchor.TopRight or UiAnchor.Right or UiAnchor.BottomRight or UiAnchor.StretchRight => (1f, false),
        _ => (0f, true),
    };

    static (float Anchor, bool Stretch) Vertical(UiAnchor a) => a switch
    {
        UiAnchor.TopLeft or UiAnchor.Top or UiAnchor.TopRight or UiAnchor.StretchTop => (0f, false),
        UiAnchor.Left or UiAnchor.Center or UiAnchor.Right or UiAnchor.StretchMiddle => (0.5f, false),
        UiAnchor.BottomLeft or UiAnchor.Bottom or UiAnchor.BottomRight or UiAnchor.StretchBottom => (1f, false),
        _ => (0f, true),
    };

    /// <summary>True when the element's width follows its parent.</summary>
    public bool StretchesHorizontally => Horizontal(Anchor).Stretch;
    public bool StretchesVertically => Vertical(Anchor).Stretch;

    /// <summary>The element's rectangle inside <paramref name="parent"/> for a given size.</summary>
    public UiRect Place(UiRect parent, Vector2 size)
    {
        var (hx, sx) = Horizontal(Anchor);
        var (vy, sy) = Vertical(Anchor);
        float x, w, y, h;
        if (sx) { x = parent.X + Margin.X + Offset.X; w = MathF.Max(0, parent.Width - Margin.X - Margin.Z); }
        else { w = size.X; x = parent.X + hx * parent.Width - hx * w + Offset.X; }
        if (sy) { y = parent.Y + Margin.Y + Offset.Y; h = MathF.Max(0, parent.Height - Margin.Y - Margin.W); }
        else { h = size.Y; y = parent.Y + vy * parent.Height - vy * h + Offset.Y; }
        return new UiRect(x, y, w, h);
    }
}

/// <summary>A UI part that can size itself, such as text (for <see cref="UiLayout"/>).</summary>
public interface IUiSizeProvider
{
    Vector2? PreferredSize(UiLayoutContext ctx);
}

/// <summary>What layout code can use: fonts for measuring text.</summary>
public sealed class UiLayoutContext
{
    internal UiLayoutContext(Rendering.FontCache? fonts) => Fonts = fonts;

    /// <summary>Null when there's no GPU (tests): text then keeps its set size.</summary>
    public Rendering.FontCache? Fonts { get; }
}
