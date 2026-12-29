using Ephir.Audio;

namespace Ephir.Scenes.Audio;

/// <summary>
/// Sound files in Assets, loaded on first use and shared. Edited files reload (checked every half second), so a
/// sound can be tweaked while the game runs.
/// </summary>
public static class AudioClips
{
    sealed class Entry
    {
        public AudioClip? Clip;
        public DateTime Stamp;
        public long CheckedAt;
        public bool Loaded;
    }

    static readonly Dictionary<(string, bool), Entry> Cache = [];
    const long CheckIntervalMs = 500;

    /// <summary>
    /// The clip at an asset path, or null when it's empty, missing or unreadable (logged once). Streamed clips play
    /// from the file instead of memory: use them for music.
    /// </summary>
    public static AudioClip? Get(string? assetPath, bool stream = false)
    {
        if (string.IsNullOrWhiteSpace(assetPath)) return null;
        var key = (assetPath.Replace('\\', '/'), stream);
        long now = Environment.TickCount64;
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var entry) && now - entry.CheckedAt < CheckIntervalMs) return entry.Clip;
            entry ??= Cache[key] = new Entry();
            entry.CheckedAt = now;
            var full = Assets.Path(key.Item1);
            var stamp = File.Exists(full) ? File.GetLastWriteTimeUtc(full) : DateTime.MinValue;
            if (entry.Loaded && stamp == entry.Stamp) return entry.Clip;
            bool reload = entry.Loaded && entry.Stamp != DateTime.MinValue;
            entry.Loaded = true;
            entry.Stamp = stamp;
            if (stamp == DateTime.MinValue)
            {
                Log.Warn($"Sound not found: {key.Item1}");
                return entry.Clip = null;
            }
            try
            {
                entry.Clip = AudioClip.Load(full, stream);
                if (reload) Log.Info($"Sound reloaded: {key.Item1}");
            }
            catch (Exception e) when (e is FormatException or IOException)
            {
                Log.Error($"{key.Item1}: {e.Message}");
            }
            return entry.Clip;
        }
    }

    /// <summary>Forgets every clip (tests, switching projects).</summary>
    public static void Forget()
    {
        lock (Cache) Cache.Clear();
    }
}
