using Ephir.Graphics;

namespace Ephir.Scenes.Rendering;

/// <summary>Loads textures from the Assets folder on first use, shares them, and reloads them when the files change.</summary>
public sealed class TextureCache : IDisposable
{
    sealed class Entry
    {
        public Texture2D? Texture;
        public DateTime Stamp;
        public bool Reported;
    }

    readonly GraphicsDevice _device;
    readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    double _lastPoll;

    public TextureCache(GraphicsDevice device)
    {
        _device = device;
        White = Texture2D.White(device);
    }

    /// <summary>A 1×1 white texture for solid colors.</summary>
    public Texture2D White { get; }

    /// <summary>The texture at an asset-relative path, or null when the path is empty or the file is missing/unreadable.</summary>
    public Texture2D? Get(string? assetPath)
    {
        if (string.IsNullOrWhiteSpace(assetPath)) return null;
        var key = assetPath.Replace('\\', '/');
        if (!_entries.TryGetValue(key, out var entry))
        {
            _entries[key] = entry = new Entry();
            Load(key, entry);
        }
        return entry.Texture;
    }

    void Load(string key, Entry entry)
    {
        var full = Assets.Path(key);
        if (!File.Exists(full))
        {
            if (!entry.Reported) Log.Warn($"Texture not found: {key}");
            entry.Reported = true;
            return;
        }
        try
        {
            entry.Stamp = File.GetLastWriteTimeUtc(full);
            var texture = Texture2D.Load(_device, key);
            entry.Texture?.Dispose();
            entry.Texture = texture;
            entry.Reported = false;
        }
        catch (Exception e)
        {
            if (!entry.Reported) Log.Warn($"Texture {key} could not be loaded: {e.Message}");
            entry.Reported = true;
        }
    }

    /// <summary>Reloads changed files. Cheap; call once per frame.</summary>
    public void Poll(double time)
    {
        if (time - _lastPoll < 0.75) return;
        _lastPoll = time;
        foreach (var (key, entry) in _entries)
        {
            var full = Assets.Path(key);
            bool exists = File.Exists(full);
            if (exists && (entry.Texture is null || File.GetLastWriteTimeUtc(full) != entry.Stamp))
            {
                bool hadTexture = entry.Texture is not null;
                Load(key, entry);
                if (hadTexture && entry.Texture is not null) Log.Info($"Texture reloaded: {key}");
            }
        }
    }

    public void Dispose()
    {
        foreach (var e in _entries.Values) e.Texture?.Dispose();
        _entries.Clear();
        White.Dispose();
    }
}
