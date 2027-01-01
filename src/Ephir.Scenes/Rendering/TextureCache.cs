using System.Numerics;
using Ephir.Graphics;

namespace Ephir.Scenes.Rendering;

/// <summary>
/// Loads textures from the Assets folder on first use with their import settings (see <see cref="TextureImportSettings"/>),
/// shares them, and loads them again when the image or its settings (the .meta file) change.
/// </summary>
public sealed class TextureCache : IDisposable
{
    enum Use
    {
        Colors,
        /// <summary>Directions, roughness and the like: always smooth, with mipmaps.</summary>
        Numbers,
        /// <summary>A <see cref="ColorTable"/>.</summary>
        Table,
    }

    sealed class Entry
    {
        public Texture2D? Texture;
        public DateTime Stamp, MetaStamp;
        public bool Reported;
        public (Vector3 Sky, Vector3 Ground)? Light;
    }

    readonly GraphicsDevice _device;
    readonly Dictionary<(string Path, Use Use), Entry> _entries = [];
    double _lastPoll;

    public TextureCache(GraphicsDevice device)
    {
        _device = device;
        White = Texture2D.White(device);
    }

    /// <summary>A 1×1 white texture for solid colors.</summary>
    public Texture2D White { get; }

    /// <summary>The texture at an asset-relative path, or null when the path is empty or the file is missing/unreadable.</summary>
    public Texture2D? Get(string? assetPath) => Get(assetPath, Use.Colors);

    /// <param name="numbers">The image holds numbers, such as directions or roughness, and isn't shown as it is: it is always smooth, with mipmaps.</param>
    internal Texture2D? Get(string? assetPath, bool numbers) => Get(assetPath, numbers ? Use.Numbers : Use.Colors);

    /// <summary>A <see cref="ColorTable"/> as a texture: its height is the table's size. Null when the path is empty or the file is no such table.</summary>
    internal Texture2D? Lut(string? assetPath) => Get(assetPath, Use.Table);

    Texture2D? Get(string? assetPath, Use use)
    {
        if (string.IsNullOrWhiteSpace(assetPath)) return null;
        var key = AssetDatabase.Resolve(assetPath).Replace('\\', '/');
        if (!_entries.TryGetValue((key, use), out var entry))
        {
            _entries[(key, use)] = entry = new Entry();
            Load(key, entry, use);
        }
        return entry.Texture;
    }

    /// <summary>The light that a panorama (see <see cref="Components.SceneEnvironment"/>) gives off: from above and from below.</summary>
    internal (Vector3 Sky, Vector3 Ground) PanoramaLight(string assetPath)
    {
        if (Get(assetPath) is null) return default;
        var key = AssetDatabase.Resolve(assetPath).Replace('\\', '/');
        var entry = _entries[(key, Use.Colors)];
        if (entry.Light is { } known) return known;
        var light = (Vector3.Zero, Vector3.Zero);
        try
        {
            var small = TextureImporter.Import(Assets.ReadBytes(key), new TextureImportSettings { MaxSize = 64 }, canCompress: false);
            light = EnvironmentState.LightOf(small.Levels[0], small.Width, small.Height);
        }
        catch (Exception e) { Log.Warn($"The light of {key} could not be found: {e.Message}"); }
        entry.Light = light;
        return light;
    }

    readonly Dictionary<string, Texture2D> _shapes = [];

    /// <summary>
    /// A white shape with smooth edges, made once from a signed distance (negative inside) over -1..1, y down.
    /// </summary>
    internal Texture2D Shape(string name, Func<Vector2, float> distance)
    {
        if (_shapes.TryGetValue(name, out var texture)) return texture;
        const int size = 128;
        var rgba = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = distance(new Vector2((x + 0.5f) / size * 2 - 1, (y + 0.5f) / size * 2 - 1)) * size / 2;
                int i = (y * size + x) * 4;
                rgba[i] = rgba[i + 1] = rgba[i + 2] = 255;
                rgba[i + 3] = (byte)(Math.Clamp(0.5f - d / 2f, 0f, 1f) * 255);
            }
        return _shapes[name] = Texture2D.FromPixels(_device, size, size, rgba, TextureFilter.Linear, name: $"shape {name}");
    }

    void Load(string key, Entry entry, Use use)
    {
        if (!Assets.Exists(key))
        {
            if (!entry.Reported) Log.Warn($"Texture not found: {key}");
            entry.Reported = true;
            return;
        }
        try
        {
            entry.Stamp = Assets.Stamp(key);
            entry.MetaStamp = AssetDatabase.MetaStamp(key);
            var settings = TextureImportSettings.For(key);
            var filter = settings.Smooth ? TextureFilter.Linear : TextureFilter.Nearest;
            HdrImage? hdr = use != Use.Table && key.EndsWith(HdrImage.Extension, StringComparison.OrdinalIgnoreCase)
                ? HdrImage.Parse(Assets.ReadBytes(key), Math.Min(settings.MaxSize > 0 ? settings.MaxSize : 4096, _device.MaxTextureSize)) : null;
            var texture = hdr is not null
                ? Texture2D.FromHdr(_device, hdr, key)
                : use == Use.Table
                ? Table(ColorTable.Parse(Assets.ReadBytes(key), key), key)
                : use == Use.Numbers
                ? Texture2D.FromImported(_device, TextureImporter.LoadEmbedded(AssetDatabase.IdOf(key), 0, Assets.ReadBytes(key),
                    settings with { Smooth = true, Mipmaps = true, Linear = true }, canCompress: false), TextureFilter.Linear, repeat: true, key, linear: true)
                : TextureImporter.Load(key, settings, _device.SupportsBlockCompression) is { } imported
                ? Texture2D.FromImported(_device, imported, filter, settings.Repeat, key)
                : Texture2D.Load(_device, key, filter, settings.Repeat);
            entry.Texture?.Dispose();
            entry.Texture = texture;
            entry.Light = hdr is null ? null : EnvironmentState.LightOf(hdr);
            entry.Reported = false;
        }
        catch (Exception e)
        {
            if (!entry.Reported) Log.Warn($"Texture {key} could not be loaded: {e.Message}");
            entry.Reported = true;
        }
    }

    Texture2D Table(ColorTable table, string name) => Texture2D.FromImported(_device, new ImportedTexture
    {
        Width = table.Size * table.Size,
        Height = table.Size,
        Format = TexturePixelFormat.Rgba8,
        Levels = [table.Pixels],
    }, TextureFilter.Linear, repeat: false, name, linear: true);

    /// <summary>Reloads changed files. Cheap; call once per frame.</summary>
    public void Poll(double time)
    {
        if (Assets.IsPacked || time - _lastPoll < 0.75) return;
        _lastPoll = time;
        foreach (var ((key, use), entry) in _entries)
        {
            var stamp = Assets.Stamp(key);
            if (stamp != DateTime.MinValue && (entry.Texture is null || stamp != entry.Stamp || AssetDatabase.MetaStamp(key) != entry.MetaStamp))
            {
                bool hadTexture = entry.Texture is not null;
                Load(key, entry, use);
                if (hadTexture && entry.Texture is not null) Log.Info($"Texture reloaded: {key}");
            }
        }
    }

    public void Dispose()
    {
        foreach (var e in _entries.Values) e.Texture?.Dispose();
        _entries.Clear();
        foreach (var t in _shapes.Values) t.Dispose();
        _shapes.Clear();
        White.Dispose();
    }
}
