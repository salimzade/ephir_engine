using Ephir.Graphics;

namespace Ephir.Render2D.Text;

/// <summary>A <see cref="FontAtlas"/> uploaded to the GPU, ready for <see cref="QuadBatch.DrawText"/>.</summary>
public sealed class Font : IDisposable
{
    readonly GraphicsDevice _device;
    readonly List<Texture2D> _outgrown = []; // smaller textures that text queued this frame may still use
    Texture2D _texture;
    int _version;

    Font(GraphicsDevice device, FontAtlas atlas)
    {
        (_device, Atlas, _version) = (device, atlas, atlas.Version);
        _texture = Upload();
    }

    public FontAtlas Atlas { get; }

    /// <summary>The atlas on the GPU, refreshed first when text added glyphs to it.</summary>
    public Texture2D Texture
    {
        get
        {
            if (_version == Atlas.Version) return _texture;
            _version = Atlas.Version;
            if (_texture.Height == Atlas.Height) _texture.Write(Pixels());
            else
            {
                _outgrown.Add(_texture);
                _texture = Upload();
            }
            return _texture;
        }
    }

    public string Name => Atlas.Name;

    public static Font FromAtlas(GraphicsDevice device, FontAtlas atlas) => new(device, atlas);

    Texture2D Upload() =>
        Texture2D.FromPixels(_device, Atlas.Width, Atlas.Height, Pixels(), TextureFilter.Linear, name: $"font {Atlas.Name}");

    byte[] Pixels()
    {
        // The distance goes in alpha (sRGB conversion leaves alpha alone); color stays white so the shader can tint.
        var distances = Atlas.Pixels;
        var rgba = new byte[distances.Length * 4];
        for (int i = 0; i < distances.Length; i++)
        {
            rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = 255;
            rgba[i * 4 + 3] = distances[i];
        }
        return rgba;
    }

    /// <summary>Rasterizes a TrueType file (.ttf) and uploads it.</summary>
    public static Font FromTrueType(GraphicsDevice device, byte[] ttf, string? name = null) =>
        FromAtlas(device, FontAtlas.Build(ttf, name: name));

    /// <summary>The engine's built-in font (Noto Sans Bold).</summary>
    public static Font CreateDefault(GraphicsDevice device) => FromTrueType(device, FontAtlas.DefaultFontData, "Noto Sans Bold");

    public void Dispose()
    {
        _texture.Dispose();
        foreach (var t in _outgrown) t.Dispose();
        _outgrown.Clear();
    }
}
