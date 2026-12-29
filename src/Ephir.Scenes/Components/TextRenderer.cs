using System.Numerics;
using Ephir.Render2D;
using Ephir.Render2D.Text;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Components;

/// <summary>
/// Text in the world: name tags, damage numbers, signs. Drawn from a distance-field font, so it's sharp at any zoom and
/// can have an outline. Faces the camera by default.
/// </summary>
[ComponentMenu("Rendering/Text Renderer")]
public sealed class TextRenderer : Component, IRenderer, IHasBounds
{
    /// <summary>Layout happens at this many pixels per em; the world size scales it.</summary>
    const float LayoutSize = 48f;

    public string Text = "Text";

    [Asset(".ttf"), Tooltip("A TrueType font in Assets. Empty: the built-in font.")]
    public string Font = "";

    [Tooltip("Font size in world units (about the height of a line).")]
    public float Size = 0.4f;

    public Color Color = Color.White;

    public Color OutlineColor = new(0f, 0f, 0f, 0.85f);

    [Range(0f, 0.3f), Tooltip("Outline thickness as a fraction of the font size. 0: no outline.")]
    public float OutlineWidth = 0.08f;

    [Tooltip("Billboard: faces the camera. Upright billboard: stays vertical. Flat: in the XY plane. Ground: lies on XZ.")]
    public SpriteFacing Facing = SpriteFacing.Billboard;

    public TextAlign Align = TextAlign.Center;

    [Tooltip("Wrap lines longer than this many world units. 0: no wrapping.")]
    public float MaxWidth;

    [Tooltip("The point of the text block at the entity's position: (0.5, 0) bottom center, (0.5, 0.5) middle.")]
    public Vector2 Pivot = new(0.5f, 0f);

    [Tooltip("Draw over everything instead of hiding behind walls (name tags, damage numbers).")]
    public bool AlwaysOnTop;

    TextLayout? _layout;
    (string, Font, float, TextAlign) _layoutKey;
    Vector2 _worldSize;

    public void Render(RenderContext ctx)
    {
        if (string.IsNullOrEmpty(Text) || Size <= 0) return;
        var font = ctx.Fonts.Get(Font);
        float unitsPerPixel = Size / LayoutSize * Transform.LossyScale.Y;
        float maxPixels = MaxWidth > 0 ? MaxWidth / unitsPerPixel : float.PositiveInfinity;
        var key = (Text, font, maxPixels, Align);
        if (_layout is null || key != _layoutKey)
        {
            _layout = font.Atlas.Layout(Text, LayoutSize, maxPixels, Align);
            _layoutKey = key;
        }
        var cam = ctx.Camera;
        var (right, up) = Facing switch
        {
            SpriteFacing.Billboard => (cam.Right, cam.Up),
            SpriteFacing.UprightBillboard => (Vector3.Normalize(new Vector3(cam.Right.X, 0, cam.Right.Z)), Vector3.UnitY),
            SpriteFacing.Ground => (Vector3.UnitX, -Vector3.UnitZ),
            _ => (Vector3.UnitX, Vector3.UnitY),
        };
        var size = _layout.Size;
        if (!float.IsInfinity(maxPixels)) size.X = maxPixels;
        _worldSize = size * unitsPerPixel;
        var position = Transform.Position;
        var topLeft = position - right * (Pivot.X * _worldSize.X) + up * ((1f - Pivot.Y) * _worldSize.Y);

        QuadBatch batch = AlwaysOnTop ? ctx.Feature<OverlayTextFeature>().Batch : ctx.Feature<WorldTextFeature>().Batch;
        float depth = Vector3.Dot(position - cam.Position, cam.Forward);
        batch.DrawText(font, _layout, topLeft, right * unitsPerPixel, -up * unitsPerPixel, LayoutSize, Color, OutlineColor,
            OutlineWidth * LayoutSize, depth);
    }

    public Bounds? GetBounds()
    {
        var p = Transform.Position;
        var size = _worldSize == default ? new Vector2(Size * Math.Max(1, Text.Length) * 0.5f, Size) : _worldSize;
        float half = size.X * 0.5f;
        var bottom = p - new Vector3(0, Pivot.Y * size.Y, 0);
        return new Bounds(bottom - new Vector3(half, 0, half * 0.2f), bottom + new Vector3(half, size.Y, half * 0.2f));
    }
}
