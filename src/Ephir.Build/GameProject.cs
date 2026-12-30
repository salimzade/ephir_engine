namespace Ephir.Build;

/// <summary>Why a game couldn't be built, in words for the person building it.</summary>
public sealed class BuildException(string message) : Exception(message);

/// <summary>A game project on disk: its .csproj and the Assets folder next to it.</summary>
public sealed class GameProject
{
    GameProject(string file) => File = file;

    /// <summary>Full path of the .csproj.</summary>
    public string File { get; }

    public string Folder => Path.GetDirectoryName(File)!;
    public string AssetsFolder => Path.Combine(Folder, "Assets");

    /// <summary>Where finished games go unless told otherwise.</summary>
    public string BuildsFolder => Path.Combine(Folder, "Builds");

    /// <summary>Compiler output of builds, apart from that of the editor, so building doesn't disturb a running game.</summary>
    internal string WorkFolder => Path.Combine(Folder, "obj", "ephir-build");

    /// <summary>Opens a .csproj, or the only one in a folder. Throws <see cref="BuildException"/> when it's no game project.</summary>
    public static GameProject Open(string path)
    {
        path = Path.GetFullPath(path);
        if (Directory.Exists(path))
        {
            var projects = Directory.GetFiles(path, "*.csproj");
            path = projects.Length switch
            {
                1 => projects[0],
                0 => throw new BuildException($"There is no game project (.csproj) in {path}."),
                _ => throw new BuildException($"{path} has several projects; name one: {string.Join(", ", projects.Select(Path.GetFileName))}."),
            };
        }
        if (!System.IO.File.Exists(path)) throw new BuildException($"{path} doesn't exist.");
        var project = new GameProject(path);
        if (!Directory.Exists(project.AssetsFolder)) throw new BuildException($"{project.Folder} has no Assets folder, so it isn't a game.");
        if (!System.IO.File.ReadAllText(path).Contains("Ephir.Game.targets", StringComparison.OrdinalIgnoreCase))
            throw new BuildException($"{Path.GetFileName(path)} doesn't import Ephir.Game.targets, which leaves the editor out of built games.");
        return project;
    }

    /// <summary>Assets/Game.json; without one, the project's name and defaults.</summary>
    public GameSettings ReadSettings()
    {
        var file = Path.Combine(AssetsFolder, GameSettings.FileName);
        if (!System.IO.File.Exists(file)) return new GameSettings { Name = Path.GetFileNameWithoutExtension(File) };
        try { return GameSettings.Parse(System.IO.File.ReadAllText(file)); }
        catch (InvalidDataException e) { throw new BuildException($"{GameSettings.FileName} can't be read: {e.Message}"); }
    }

    /// <summary>What goes into the pack: every asset except code (compiled into the game) and hidden files.</summary>
    internal IEnumerable<(string Path, string Source)> PackedFiles() =>
        Directory.EnumerateFiles(AssetsFolder, "*", SearchOption.AllDirectories)
            .Select(f => (Path: Path.GetRelativePath(AssetsFolder, f).Replace('\\', '/'), Source: f))
            .Where(f => !f.Path.Split('/').Any(part => part.StartsWith('.')) &&
                        Path.GetExtension(f.Path).ToLowerInvariant() is not (".cs" or ".csproj" or ".user"));
}
