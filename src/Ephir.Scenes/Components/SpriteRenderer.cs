using System.Numerics;
using Ephir.Render2D;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Components;

/// <summary>Draws an image at the entity's position: flat, on the ground, or facing the camera.</summary>
[ComponentMenu("Rendering/Sprite Renderer")]
public sealed class SpriteRenderer : Component, IRenderer, IHasBounds
{
    [Asset(".png", ".jpg", ".jpeg", ".bmp", ".tga", ".gif")]
    public string Texture = "";

    [Tooltip("Flat: an upright card in XY. Ground: lies on XZ. Billboard: always faces the camera. Upright billboard: faces the camera but stays vertical.")]
    public SpriteFacing Facing = SpriteFacing.UprightBillboard;

    [Tooltip("Size in world units (one ground tile is 1 × 1).")]
    public Vector2 Size = Vector2.One;

    [Tooltip("The point of the image at the entity's position: (0.5, 0) is bottom center (feet), (0.5, 0.5) the middle.")]
    public Vector2 Pivot = new(0.5f, 0f);

    [Range(1, 64), Tooltip("The texture is a sprite sheet: a grid of frames, numbered left to right, top to bottom from 0.")]
    public int Columns = 1;

    [Range(1, 64)] public int Rows = 1;

    [Tooltip("Which frame of the sheet to show. A Sprite Animator sets this while playing.")]
    public int Frame;

    public Color Tint = Color.White;
    public bool FlipX;

    [Tooltip("Soft edges blended with what's behind (shadows, glows). Off: crisp pixel edges that sort correctly in depth.")]
    public bool Transparent;

    [Asset(Scenes.Material.Extension), Tooltip("Draws the image with a shader of its own. Its Blend is used instead of Transparent.")]
    public string Material = "";

    Material? _own;

    /// <summary>
    /// A copy of the material for this renderer alone, made on the first call: change it to flash, dissolve or recolor one
    /// object. It isn't saved with the scene.
    /// </summary>
    public Material OwnMaterial() => _own ??= (Materials.Get(Material) ?? new Material()).Clone();

    public void Render(RenderContext ctx)
    {
        var texture = ctx.Textures.Get(Texture);
        var tint = texture is null ? new Color(1f, 0f, 1f, Tint.A) : Tint; // magenta = missing texture
        texture ??= ctx.Textures.White;
        var scale = Transform.LossyScale;
        var size = Size * new Vector2(scale.X, Facing == SpriteFacing.Ground ? scale.Z : scale.Y);
        float rotation = -Transform.LocalEulerAngles.Z * MathF.PI / 180f;
        var source = FrameRect(texture);
        if (Materials.Pick(_own, Material) is { } material)
            ctx.DrawSprite(material, texture, Transform.Position, size, Facing, tint, Pivot, rotation, FlipX, source);
        else if (Transparent) ctx.DrawTransparentSprite(texture, Transform.Position, size, Facing, tint, Pivot, rotation, FlipX, source);
        else ctx.DrawSprite(texture, Transform.Position, size, Facing, tint, Pivot, rotation, FlipX, source);
    }

    /// <summary>The pixel rectangle of <see cref="Frame"/> on a sheet, or null for a single image.</summary>
    public SourceRect? FrameRect(Ephir.Graphics.Texture2D texture)
    {
        int cols = Math.Max(1, Columns), rows = Math.Max(1, Rows);
        if (cols == 1 && rows == 1) return null;
        int w = texture.Width / cols, h = texture.Height / rows;
        int frame = ((Frame % (cols * rows)) + cols * rows) % (cols * rows);
        return new SourceRect(frame % cols * w, frame / cols * h, w, h);
    }

    public Bounds? GetBounds()
    {
        var p = Transform.Position;
        var scale = Transform.LossyScale;
        float w = Size.X * scale.X;
        if (Facing == SpriteFacing.Ground)
        {
            float d = Size.Y * scale.Z;
            var min = p - new Vector3(Pivot.X * w, 0.01f, (1 - Pivot.Y) * d);
            return new Bounds(min, min + new Vector3(w, 0.02f, d));
        }
        float h = Size.Y * scale.Y;
        // Camera-facing sprites: a box that is as deep as it is wide, so they can be picked from any angle.
        var bottom = p - new Vector3(0, Pivot.Y * h, 0);
        float half = w * 0.5f;
        return new Bounds(bottom - new Vector3(half, 0, half), bottom + new Vector3(half, h, half));
    }
}
