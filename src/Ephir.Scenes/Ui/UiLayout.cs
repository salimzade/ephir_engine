using System.Numerics;

namespace Ephir.Scenes.Ui;

public enum UiLayoutDirection { Column, Row, Grid }

public enum UiAlign { Start, Center, End }

/// <summary>
/// Places the entity's UI children in a column, a row or a grid, overriding their anchors. With
/// <see cref="FitContent"/> the element grows to hold them (menus, lists inside a <see cref="UiScrollView"/>).
/// </summary>
[ComponentMenu("UI/Layout")]
public sealed class UiLayout : Component
{
    public UiLayoutDirection Direction = UiLayoutDirection.Column;

    [Tooltip("Gap between children, in canvas units.")]
    public float Spacing = 8f;

    [Tooltip("Inner gap: left, top, right, bottom.")]
    public Vector4 Padding;

    [Tooltip("Where children sit across the layout (left/center/right in a column, top/middle/bottom in a row).")]
    public UiAlign Align = UiAlign.Center;

    [Tooltip("Stretch children across the layout (full width in a column, full height in a row).")]
    public bool Expand = true;

    [Tooltip("Grow along the layout's direction to fit the children (height for columns and grids, width for rows).")]
    public bool FitContent;

    [Range(1, 16)] public int GridColumns = 3;

    [Tooltip("Grid cell size. Zero: each child's own size.")]
    public Vector2 CellSize;

    internal static IEnumerable<UiTransform> Children(Entity e) =>
        e.Children.Where(c => c.ActiveInHierarchy).Select(c => c.GetComponent<UiTransform>()).OfType<UiTransform>();

    Vector2 Cell(UiTransform child, UiLayoutContext ctx) => CellSize.X > 0 && CellSize.Y > 0 ? CellSize : child.PreferredSize(ctx);

    /// <summary>The size the children need, padding included.</summary>
    public Vector2 ContentSize(UiLayoutContext ctx)
    {
        var kids = Children(Entity).ToList();
        if (kids.Count == 0) return new Vector2(Padding.X + Padding.Z, Padding.Y + Padding.W);
        Vector2 content;
        switch (Direction)
        {
            case UiLayoutDirection.Row:
            {
                var sizes = kids.Select(k => k.PreferredSize(ctx)).ToList();
                content = new Vector2(sizes.Sum(s => s.X) + Spacing * (kids.Count - 1), sizes.Max(s => s.Y));
                break;
            }
            case UiLayoutDirection.Grid:
            {
                int cols = Math.Max(1, GridColumns), rows = (kids.Count + cols - 1) / cols;
                var cell = kids.Select(k => Cell(k, ctx)).Aggregate(Vector2.Zero, Vector2.Max);
                content = new Vector2(cols * cell.X + (cols - 1) * Spacing, rows * cell.Y + (rows - 1) * Spacing);
                break;
            }
            default:
            {
                var sizes = kids.Select(k => k.PreferredSize(ctx)).ToList();
                content = new Vector2(sizes.Max(s => s.X), sizes.Sum(s => s.Y) + Spacing * (kids.Count - 1));
                break;
            }
        }
        return content + new Vector2(Padding.X + Padding.Z, Padding.Y + Padding.W);
    }

    static float AlignIn(UiAlign align, float space, float size) => align switch
    {
        UiAlign.Center => (space - size) * 0.5f,
        UiAlign.End => space - size,
        _ => 0f,
    };

    /// <summary>Places the children inside <paramref name="rect"/> (the layout element's own rectangle).</summary>
    internal void Arrange(UiRect rect, UiLayoutContext ctx)
    {
        var inner = rect.Inset(Padding);
        var kids = Children(Entity).ToList();
        if (Direction == UiLayoutDirection.Grid)
        {
            int cols = Math.Max(1, GridColumns);
            var cell = kids.Select(k => Cell(k, ctx)).Aggregate(Vector2.Zero, Vector2.Max);
            float gridWidth = cols * cell.X + (cols - 1) * Spacing;
            float left = inner.X + AlignIn(Align, inner.Width, gridWidth);
            for (int i = 0; i < kids.Count; i++)
            {
                int c = i % cols, r = i / cols;
                Place(kids[i], new UiRect(left + c * (cell.X + Spacing), inner.Y + r * (cell.Y + Spacing), cell.X, cell.Y));
            }
            return;
        }

        float cursor = Direction == UiLayoutDirection.Row ? inner.X : inner.Y;
        foreach (var k in kids)
        {
            var size = k.PreferredSize(ctx);
            if (Direction == UiLayoutDirection.Row)
            {
                float h = Expand ? inner.Height : size.Y;
                Place(k, new UiRect(cursor, inner.Y + AlignIn(Align, inner.Height, h), size.X, h));
                cursor += size.X + Spacing;
            }
            else
            {
                float w = Expand ? inner.Width : size.X;
                Place(k, new UiRect(inner.X + AlignIn(Align, inner.Width, w), cursor, w, size.Y));
                cursor += size.Y + Spacing;
            }
        }
    }

    static void Place(UiTransform child, UiRect r)
    {
        child.Rect = r.Offset(child.Offset);
        child.PlacedByLayout = true;
    }
}

/// <summary>
/// Shows its children through a window that scrolls with the mouse wheel; keyboard and gamepad focus scrolls to the
/// focused element. Put a <see cref="UiLayout"/> with Fit Content on the child that holds the list.
/// </summary>
[ComponentMenu("UI/Scroll View")]
public sealed class UiScrollView : UiComponent
{
    [Tooltip("Canvas units per mouse-wheel step.")]
    public float WheelStep = 48f;

    public Color ScrollbarColor = new(1f, 1f, 1f, 0.35f);

    [Range(0f, 16f)] public float ScrollbarWidth = 4f;

    /// <summary>How far the content is scrolled down, in canvas units.</summary>
    [NotSerialized] public float Scroll { get; set; }

    /// <summary>Height of the content, from the last layout.</summary>
    public float ContentHeight { get; internal set; }

    public float MaxScroll => MathF.Max(0, ContentHeight - Rect.Height);

    public override bool BlocksPointer => true;

    /// <summary>The scroll the rectangles of the last layout were placed with.</summary>
    internal float LaidOutScroll;

    /// <summary>Scrolls just enough to show <paramref name="r"/> (a rectangle from the last layout).</summary>
    public void Reveal(UiRect r)
    {
        var view = Rect;
        float top = r.Y + LaidOutScroll - view.Y; // position inside the content, whatever the scroll is now
        if (top < Scroll) Scroll = top;
        else if (top + r.Height > Scroll + view.Height) Scroll = top + r.Height - view.Height;
        Scroll = Math.Clamp(Scroll, 0, MaxScroll);
    }

    protected internal override void DrawAfterChildren(UiDrawContext ctx)
    {
        if (MaxScroll <= 0 || ScrollbarWidth <= 0) return;
        var view = Rect;
        float h = MathF.Max(16, view.Height * view.Height / ContentHeight);
        float y = view.Y + (view.Height - h) * (Scroll / MaxScroll);
        ctx.Rect(new UiRect(view.Right - ScrollbarWidth - 2, y, ScrollbarWidth, h), ScrollbarColor);
    }
}
