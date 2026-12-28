using System.Reflection;

namespace Ephir;

/// <summary>
/// Resolves asset paths. During development (when the game project declares an
/// <c>EphirAssetRoot</c> assembly attribute pointing at its source Assets folder)
/// files are read straight from source, so edits hot-reload without rebuilding.
/// Otherwise assets are read from the <c>Assets</c> folder next to the executable.
/// </summary>
public static class Assets
{
    static string? _root;

    public static string Root
    {
        get => _root ??= DetectRoot();
        set => _root = value;
    }

    public static string Path(string relative) => System.IO.Path.Combine(Root, relative);

    public static string ReadText(string relative) => File.ReadAllText(Path(relative));

    static string DetectRoot()
    {
        var source = Assembly.GetEntryAssembly()?
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "EphirAssetRoot")?.Value;

        if (source is not null && Directory.Exists(source))
        {
            Log.Info($"Assets: using source folder {source} (hot reload enabled)");
            return source;
        }
        return System.IO.Path.Combine(AppContext.BaseDirectory, "Assets");
    }
}
