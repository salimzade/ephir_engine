using System.Reflection;

namespace Ephir;

/// <summary>
/// Finds and reads assets. During development (when the game project declares an <c>EphirAssetRoot</c> assembly
/// attribute pointing at its source Assets folder) files are read straight from source, so edits hot-reload without
/// rebuilding. A built game reads them from <see cref="AssetPack"/> next to the executable, or from an <c>Assets</c>
/// folder there.
/// <para>
/// Read assets with <see cref="Exists"/>, <see cref="OpenRead"/>, <see cref="ReadText"/> and <see cref="ReadBytes"/>:
/// they work in both cases. <see cref="Path"/> gives a file on disk, which a built game doesn't have.
/// </para>
/// </summary>
public static class Assets
{
    static string? _root;
    static AssetPack? _pack;

    public static string Root
    {
        get
        {
            if (_root is null) Detect();
            return _root!;
        }
        set => (_root, _pack) = (value, null);
    }

    /// <summary>
    /// Reads assets from <paramref name="root"/> until the result is disposed (tools working on another project's
    /// Assets folder, such as the game builder). Does nothing when that already is the root.
    /// </summary>
    public static IDisposable UseRoot(string root)
    {
        root = System.IO.Path.GetFullPath(root);
        if (_root is null) Detect();
        var (oldRoot, oldPack) = (_root, _pack);
        if (_pack is null && string.Equals(System.IO.Path.GetFullPath(oldRoot!), root, StringComparison.Ordinal)) return new Restore(null);
        Root = root;
        return new Restore(() => (_root, _pack) = (oldRoot, oldPack));
    }

    sealed class Restore(Action? undo) : IDisposable
    {
        Action? _undo = undo;
        public void Dispose()
        {
            _undo?.Invoke();
            _undo = null;
        }
    }

    /// <summary>The pack assets are read from, or null when they are loose files. Setting <see cref="Root"/> clears it.</summary>
    public static AssetPack? Pack
    {
        get
        {
            if (_root is null) Detect();
            return _pack;
        }
        set
        {
            if (_root is null) Detect();
            _pack = value;
        }
    }

    /// <summary>True in a built game: assets come from a pack, can't change and can't be written.</summary>
    public static bool IsPacked => Pack is not null;

    /// <summary>True when assets are read from the game's source folder (development), so edits can hot-reload.</summary>
    public static bool IsSourceFolder => !IsPacked && Root != DefaultRoot;

    static string DefaultRoot => System.IO.Path.Combine(AppContext.BaseDirectory, "Assets");

    /// <summary>The full path of an asset on disk. For tools and saving; read assets with the other methods.</summary>
    public static string Path(string relative) => System.IO.Path.Combine(Root, relative);

    public static bool Exists(string relative) => InPack(relative) is not null || File.Exists(Path(relative));

    /// <summary>When the asset last changed, or <see cref="DateTime.MinValue"/> when it doesn't exist. Packed assets never change.</summary>
    public static DateTime Stamp(string relative)
    {
        if (InPack(relative) is not null) return DateTime.UnixEpoch;
        var full = Path(relative);
        return File.Exists(full) ? File.GetLastWriteTimeUtc(full) : DateTime.MinValue;
    }

    /// <summary>Opens an asset for reading. The stream can seek.</summary>
    public static Stream OpenRead(string relative) =>
        InPack(relative) is { } packed ? Pack!.OpenRead(packed) : File.OpenRead(Path(relative));

    public static string ReadText(string relative)
    {
        if (InPack(relative) is null) return File.ReadAllText(Path(relative));
        using var reader = new StreamReader(OpenRead(relative));
        return reader.ReadToEnd();
    }

    public static byte[] ReadBytes(string relative)
    {
        if (InPack(relative) is null) return File.ReadAllBytes(Path(relative));
        using var stream = OpenRead(relative);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>The path inside the pack, or null when the asset isn't packed.</summary>
    static string? InPack(string path)
    {
        if (Pack is not { } pack) return null;
        // A full path made with Assets.Path still means the packed asset.
        if (System.IO.Path.IsPathRooted(path)) path = System.IO.Path.GetRelativePath(Root, path);
        return pack.Contains(path) ? path : null;
    }

    static void Detect()
    {
        var source = Assembly.GetEntryAssembly()?
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "EphirAssetRoot")?.Value;

        if (source is not null && Directory.Exists(source))
        {
            _root = source;
            Log.Info($"Assets: using source folder {source} (hot reload enabled)");
            return;
        }
        _root = DefaultRoot;
        var file = System.IO.Path.Combine(AppContext.BaseDirectory, AssetPack.FileName);
        if (File.Exists(file)) _pack = AssetPack.Open(file);
    }
}
