using Ephir.Graphics;

namespace Ephir.Render2D.Text;

/// <summary>A <see cref="FontAtlas"/> uploaded to the GPU, ready for <see cref="QuadBatch.DrawText"/>.</summary>
public sealed class Font : IDisposable
{
    Font(FontAtlas atlas, Texture2D texture) => (Atlas, Texture) = (atlas, texture);

    public FontAtlas Atlas { get; }
    public Texture2D Texture { get; }
    public string Name => Atlas.Name;

    public static Font FromAtlas(GraphicsDevice device, FontAtlas atlas)
    {
        // The distance goes in alpha (sRGB conversion leaves alpha alone); color stays white so the shader can tint.
        var rgba = new byte[atlas.Width * atlas.Height * 4];
        for (int i = 0; i < atlas.Pixels.Length; i++)
        {
            rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = 255;
            rgba[i * 4 + 3] = atlas.Pixels[i];
        }
        var texture = Texture2D.FromPixels(device, atlas.Width, atlas.Height, rgba, TextureFilter.Linear, name: $"font {atlas.Name}");
        return new Font(atlas, texture);
    }

    /// <summary>Rasterizes a TrueType file (.ttf) and uploads it.</summary>
    public static Font FromTrueType(GraphicsDevice device, byte[] ttf, string? name = null) =>
        FromAtlas(device, FontAtlas.Build(ttf, name: name));

    /// <summary>The engine's built-in font (Noto Sans Bold).</summary>
    public static Font CreateDefault(GraphicsDevice device) => FromTrueType(device, FontAtlas.DefaultFontData, "Noto Sans Bold");

    public void Dispose() => Texture.Dispose();
}
