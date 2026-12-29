using Ephir.Graphics;
using Ephir.Render2D.Text;

namespace Ephir.Scenes.Rendering;

/// <summary>Loads fonts (<c>.ttf</c> in Assets) on first use and shares them. The built-in font is used when none is set.</summary>
public sealed class FontCache : IDisposable
{
    readonly GraphicsDevice _device;
    readonly Dictionary<string, Font?> _fonts = new(StringComparer.Ordinal);
    Font? _default;

    public FontCache(GraphicsDevice device) => _device = device;

    /// <summary>The engine's built-in font (Noto Sans Bold), rasterized the first time it's needed.</summary>
    public Font Default => _default ??= Font.CreateDefault(_device);

    /// <summary>The font at an asset path, or <see cref="Default"/> when the path is empty or the file can't be read.</summary>
    public Font Get(string? assetPath)
    {
        if (string.IsNullOrWhiteSpace(assetPath)) return Default;
        var key = assetPath.Replace('\\', '/');
        if (!_fonts.TryGetValue(key, out var font))
        {
            try
            {
                font = Font.FromTrueType(_device, File.ReadAllBytes(Assets.Path(key)), Path.GetFileNameWithoutExtension(key));
            }
            catch (Exception e) when (e is IOException or FormatException or UnauthorizedAccessException)
            {
                Log.Warn($"Font {key} could not be loaded ({e.Message}); using the built-in font.");
                font = null;
            }
            _fonts[key] = font;
        }
        return font ?? Default;
    }

    public void Dispose()
    {
        foreach (var f in _fonts.Values) f?.Dispose();
        _fonts.Clear();
        _default?.Dispose();
    }
}
