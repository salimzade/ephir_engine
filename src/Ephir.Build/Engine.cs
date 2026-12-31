using System.Reflection;

namespace Ephir.Build;

/// <summary>Where this copy of the engine is and where it keeps things shared by every project.</summary>
public static class Engine
{
    /// <summary>The engine's version, such as 0.3.0: the version of its packages too.</summary>
    public static string Version { get; } =
        typeof(Engine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    /// <summary>
    /// The folder for what belongs to no project: the list of projects and the local package feed. <c>~/.ephir</c>, or
    /// the EPHIR_HOME environment variable.
    /// </summary>
    public static string Home
    {
        get
        {
            var home = Environment.GetEnvironmentVariable("EPHIR_HOME");
            return string.IsNullOrWhiteSpace(home)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ephir")
                : Path.GetFullPath(home);
        }
    }

    /// <summary>The local NuGet feed: <c>dotnet pack</c> in the engine's folder puts the packages here.</summary>
    public static string PackageFeed => Path.Combine(Home, "packages");

    /// <summary>True when the local feed has the engine packages of <paramref name="version"/>.</summary>
    public static bool FeedHas(string version) => File.Exists(Path.Combine(PackageFeed, $"Ephir.Game.{version}.nupkg"));

    /// <summary>Where new projects go unless told otherwise: an "Ephir Projects" folder in the user's documents.</summary>
    public static string DefaultProjectsFolder
    {
        get
        {
            var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            if (string.IsNullOrEmpty(documents)) documents = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(documents, "Ephir Projects");
        }
    }

    /// <summary>
    /// The engine's source folder (the one with src/Ephir.Game.targets) this program was built from, or null when it
    /// runs from packages, as an installed tool does.
    /// </summary>
    public static string? SourceFolder { get; } = FindSource(AppContext.BaseDirectory);

    /// <summary>The engine's source folder at or above <paramref name="start"/>, or null.</summary>
    public static string? FindSource(string start)
    {
        for (var dir = new DirectoryInfo(Path.GetFullPath(start)); dir is not null; dir = dir.Parent)
            if (IsSource(dir.FullName)) return dir.FullName;
        return null;
    }

    /// <summary>True when <paramref name="folder"/> is the engine's source folder.</summary>
    public static bool IsSource(string folder) => File.Exists(Path.Combine(folder, "src", "Ephir.Game.targets"));
}
