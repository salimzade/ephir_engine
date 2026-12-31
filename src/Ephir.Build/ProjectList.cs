using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ephir.Build;

/// <summary>A project the Project Hub knows.</summary>
/// <param name="File">Full path of its .csproj.</param>
/// <param name="Name">The game's name from its Game.json when it was last seen.</param>
/// <param name="Opened">When it was last opened (UTC).</param>
public sealed record ProjectEntry(string File, string Name, DateTime Opened)
{
    public string Folder => Path.GetDirectoryName(File)!;

    /// <summary>The project is still where it was.</summary>
    public bool Exists => System.IO.File.Exists(File);
}

/// <summary>
/// The projects shown in the Project Hub, most recently opened first: <c>projects.json</c> in <see cref="Engine.Home"/>.
/// The editor adds the project it opens, so projects started with <c>dotnet run</c> show up too.
/// </summary>
public sealed class ProjectList
{
    const string FileName = "projects.json";

    readonly string _file;
    readonly List<ProjectEntry> _entries = [];

    public ProjectList(string? file = null)
    {
        _file = file ?? Path.Combine(Engine.Home, FileName);
        Load();
    }

    public IReadOnlyList<ProjectEntry> Entries => _entries;

    /// <summary>Reads the file again (another program may have changed it).</summary>
    public void Load()
    {
        _entries.Clear();
        try
        {
            if (!File.Exists(_file)) return;
            if (JsonNode.Parse(File.ReadAllText(_file))?["projects"] is not JsonArray projects) return;
            foreach (var p in projects.OfType<JsonObject>())
            {
                var path = p["file"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(path) || _entries.Any(e => SamePath(e.File, path))) continue;
                var opened = p["opened"]?.GetValue<DateTime>() ?? DateTime.MinValue;
                _entries.Add(new ProjectEntry(path, p["name"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(path), opened));
            }
            _entries.Sort((a, b) => b.Opened.CompareTo(a.Opened));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            Log.Warn($"The list of projects ({_file}) couldn't be read: {e.Message}");
        }
    }

    /// <summary>Puts the project first, as opened now. Returns its entry.</summary>
    public ProjectEntry Touch(GameProject project)
    {
        string name;
        try { name = project.ReadSettings().Name; }
        catch (BuildException) { name = Path.GetFileNameWithoutExtension(project.File); }
        Load(); // keep what other programs added meanwhile
        _entries.RemoveAll(e => SamePath(e.File, project.File));
        var entry = new ProjectEntry(project.File, name, DateTime.UtcNow);
        _entries.Insert(0, entry);
        Save();
        return entry;
    }

    /// <summary>Takes the project off the list. Its files stay.</summary>
    public void Remove(string file)
    {
        Load();
        if (_entries.RemoveAll(e => SamePath(e.File, file)) > 0) Save();
    }

    void Save()
    {
        var projects = new JsonArray();
        foreach (var e in _entries)
            projects.Add(new JsonObject { ["file"] = e.File, ["name"] = e.Name, ["opened"] = e.Opened });
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            SafeFile.WriteAllText(_file, new JsonObject { ["projects"] = projects }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"The list of projects ({_file}) couldn't be saved: {e.Message}");
        }
    }

    static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b),
        OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
}
