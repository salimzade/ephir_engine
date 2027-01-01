namespace Ephir.Scenes;

/// <summary>A .wgsl file as materials use it.</summary>
/// <param name="Info">Its parameters, or null when they can't be read; <paramref name="Error"/> then says why.</param>
public sealed record MaterialShaderFile(string Source, MaterialShader? Info, string? Error);

/// <summary>
/// The project's materials (<c>.mat</c>) and the shaders they use, read from the Assets folder on first use, shared, and
/// read again when a file changes.
/// </summary>
public static class Materials
{
    sealed class Entry<T> where T : class
    {
        public T? Value;
        public DateTime Stamp;
        public bool Reported;
    }

    static readonly Dictionary<string, Entry<Material>> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, Entry<MaterialShaderFile>> ShaderCache = new(StringComparer.OrdinalIgnoreCase);
    static readonly Lock Gate = new();

    /// <summary>
    /// The material at a path relative to Assets, or null when it is missing or broken. Everyone gets the same object, and
    /// it stays the same when the file changes.
    /// </summary>
    public static Material? Get(string? assetPath) => Get(Cache, assetPath, Load);

    /// <summary>The shader at a path relative to Assets, or null when there is no such file.</summary>
    public static MaterialShaderFile? Shader(string? assetPath) => Get(ShaderCache, assetPath, LoadShader);

    /// <summary>A renderer's material: its own copy, else the file; null when it has neither and keeps the usual look.</summary>
    internal static Material? Pick(Material? own, string assetPath) =>
        own ?? (string.IsNullOrWhiteSpace(assetPath) ? null : Get(assetPath) ?? Material.Missing);

    /// <summary>Writes a material's file. The shared object takes over the values if it is another one.</summary>
    public static void Save(Material material, string assetPath)
    {
        var key = Key(assetPath);
        SafeFile.WriteAllText(Assets.Path(key), material.ToJson());
        lock (Gate)
        {
            if (!Cache.TryGetValue(key, out var entry)) Cache[key] = entry = new Entry<Material>();
            if (entry.Value is null) entry.Value = material;
            else entry.Value.CopyFrom(material);
            entry.Stamp = Assets.Stamp(key);
            entry.Reported = false;
        }
    }

    /// <summary>Reads again what changed on disk.</summary>
    public static void Refresh()
    {
        if (Assets.IsPacked) return;
        lock (Gate)
        {
            foreach (var (key, entry) in Cache)
                if (Assets.Stamp(key) != entry.Stamp) Load(key, entry);
            foreach (var (key, entry) in ShaderCache)
                if (Assets.Stamp(key) != entry.Stamp) LoadShader(key, entry);
        }
    }

    /// <summary>Takes back what scripts changed in shared materials (the editor, when the game stops): every file is read again.</summary>
    public static void Reload()
    {
        lock (Gate)
            foreach (var (key, entry) in Cache) Load(key, entry);
    }

    /// <summary>An asset was renamed or moved: loaded materials that use it, or that are it, follow.</summary>
    public static void Rename(string from, string to)
    {
        lock (Gate)
        {
            Cache.Remove(to);
            ShaderCache.Remove(to);
            if (Cache.Remove(from, out var material)) Cache[to] = material;
            if (ShaderCache.Remove(from, out var shader)) ShaderCache[to] = shader;
            // Their files still have the old path, with the asset's id: that is enough to find it.
            foreach (var entry in Cache.Values) entry.Value?.Rename(from, to);
        }
    }

    /// <summary>Forgets everything that was loaded, so it is read again on next use.</summary>
    public static void Forget()
    {
        lock (Gate)
        {
            Cache.Clear();
            ShaderCache.Clear();
        }
    }

    static T? Get<T>(Dictionary<string, Entry<T>> cache, string? assetPath, Action<string, Entry<T>> load) where T : class
    {
        if (string.IsNullOrWhiteSpace(assetPath)) return null;
        var key = Key(assetPath);
        lock (Gate)
        {
            if (!cache.TryGetValue(key, out var entry))
            {
                cache[key] = entry = new Entry<T>();
                load(key, entry);
            }
            return entry.Value;
        }
    }

    static string Key(string assetPath) => AssetDatabase.Resolve(assetPath).Replace('\\', '/');

    static void Load(string key, Entry<Material> entry)
    {
        entry.Stamp = Assets.Stamp(key);
        if (!Assets.Exists(key))
        {
            if (!entry.Reported) Log.Warn($"Material not found: {key}");
            entry.Reported = true;
            entry.Value = null;
            return;
        }
        try
        {
            var read = Material.Parse(Assets.ReadText(key));
            if (entry.Value is null) entry.Value = read;
            else entry.Value.CopyFrom(read);
            entry.Reported = false;
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
        {
            // A material that was fine before keeps its look while its file is being fixed.
            Log.Error($"Material '{key}' could not be read: {e.Message}");
        }
    }

    static void LoadShader(string key, Entry<MaterialShaderFile> entry)
    {
        entry.Stamp = Assets.Stamp(key);
        if (!Assets.Exists(key))
        {
            if (!entry.Reported) Log.Warn($"Shader not found: {key}");
            entry.Reported = true;
            entry.Value = null;
            return;
        }
        entry.Reported = false;
        try
        {
            var source = Assets.ReadText(key);
            try { entry.Value = new MaterialShaderFile(source, MaterialShader.Parse(source), null); }
            catch (FormatException e) { entry.Value = new MaterialShaderFile(source, null, e.Message); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Shader '{key}' could not be read: {e.Message}");
            entry.Stamp = DateTime.MinValue; // an editor is still writing it: try again
        }
    }
}
