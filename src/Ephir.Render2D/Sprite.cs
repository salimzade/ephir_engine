using System.Numerics;

namespace Ephir.Render2D;

/// <summary>How a sprite quad is oriented in the world.</summary>
public enum SpriteFacing
{
    /// <summary>In the XY plane, facing +Z. Use with a 2D camera.</summary>
    Flat,
    /// <summary>Lying on the ground (XZ plane), texture top pointing to -Z. Tiles, shadows, decals.</summary>
    Ground,
    /// <summary>Always faces the camera fully. Characters and items in isometric views, undistorted.</summary>
    Billboard,
    /// <summary>Stands upright (vertical), turning only around Y to face the camera. Trees, posts.</summary>
    UprightBillboard,
}

public enum SpriteSortMode
{
    /// <summary>Draw in the order <c>Draw</c> was called.</summary>
    Deferred,
    /// <summary>Farthest first. Needed for correct semi-transparent blending in 2.5D scenes.</summary>
    BackToFront,
    /// <summary>Group by texture for the fewest draw calls. Only for opaque or alpha-tested sprites.</summary>
    Texture,
}

/// <summary>A rectangle in pixels on a texture, origin top-left.</summary>
public readonly record struct SourceRect(int X, int Y, int Width, int Height);

/// <summary>Per-batch drawing options.</summary>
public sealed record SpriteBatchSettings
{
    public SpriteSortMode SortMode { get; init; } = SpriteSortMode.BackToFront;
    public Graphics.BlendMode Blend { get; init; } = Graphics.BlendMode.Alpha;
    /// <summary>Pixels with alpha below this are discarded. 0.5 suits pixel art and lets sprites write depth.</summary>
    public float AlphaCutoff { get; init; } = 0.5f;
    public bool DepthTest { get; init; } = true;
    public bool DepthWrite { get; init; } = true;
    /// <summary>What <c>time()</c> returns in shaders of <see cref="SpriteEffect"/>s, in seconds.</summary>
    public float Time { get; init; }
    public FogSettings Fog { get; init; }

    public static readonly SpriteBatchSettings Default = new();
    /// <summary>Soft-edged transparent sprites (smoke, UI glows): sorted, no depth writes.</summary>
    public static readonly SpriteBatchSettings Transparent = new() { AlphaCutoff = 0.001f, DepthWrite = false };
}

/// <summary>Vertex format used by <see cref="SpriteBatch"/>.</summary>
public struct SpriteVertex : Graphics.IVertex
{
    public Vector3 Position;
    public Vector2 UV;
    public Vector4 Color;

    public static Graphics.VertexLayout Layout { get; } = new(36,
    [
        new(0, Graphics.VertexFormat.Float32x3, 0),
        new(1, Graphics.VertexFormat.Float32x2, 12),
        new(2, Graphics.VertexFormat.Float32x4, 20),
    ]);
}
