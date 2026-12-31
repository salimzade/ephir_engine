using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ephir.Scenes.Saving;

/// <summary>
/// A component whose state goes into saves: the town's blocks, the hero's position, an opened chest.
/// <see cref="OnSave"/> writes, <see cref="OnLoad"/> reads back (on a loaded game, and when coming back to a scene).
/// </summary>
public interface ISaveable
{
    void OnSave(SaveData data);
    void OnLoad(SaveData data);
}

/// <summary>What a save slot holds, for a load menu.</summary>
public sealed record SaveSlot(string Name, DateTime SavedAt, string? Scene);

/// <summary>
/// The game being played and its save files. <see cref="Data"/> holds progress (<c>Save.Set("coins", 3)</c>); every
/// <see cref="ISaveable"/> component's state is kept per scene while the game runs, and <see cref="Write"/> puts it
/// all in a slot file, which <see cref="Load"/> restores (scene included). Most code uses the static <see cref="Save"/>.
/// </summary>
public sealed class SaveGame
{
    public const string DefaultSlot = "save";
    const int FormatVersion = 1;
    const string PersistentSection = "persistent";
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    JsonObject _scenes = [];     // scene path -> component key -> data
    JsonObject _persistent = []; // component key -> data, for entities that travel between scenes

    // From Load until its scene is in place (or couldn't be read): where it leads, and what to go back to if it fails.
    string? _loading;
    (SaveData Data, JsonObject Scenes, JsonObject Persistent)? _beforeLoad;

    public SaveGame(string folder) => Folder = folder;

    /// <summary>The game's saves, used by <see cref="Save"/>. Set by the game at start.</summary>
    public static SaveGame? Current { get; set; }

    /// <summary>Where slot files go.</summary>
    public string Folder { get; set; }

    /// <summary>Progress: anything the game wants to remember.</summary>
    public SaveData Data { get; private set; } = new();

    /// <summary>Loads the saved scene (set by the game).</summary>
    public SceneManager? Scenes { get; set; }

    /// <summary>The scene playing now (set by the game).</summary>
    public Func<Scene?>? CurrentScene { get; set; }

    public string PathOf(string slot) => Path.Combine(Folder, slot + ".json");
    public bool Exists(string slot = DefaultSlot) => File.Exists(PathOf(slot));

    /// <summary>The save files in <see cref="Folder"/>, newest first.</summary>
    public IReadOnlyList<SaveSlot> Slots()
    {
        if (!Directory.Exists(Folder)) return [];
        var slots = new List<SaveSlot>();
        foreach (var file in Directory.GetFiles(Folder, "*.json"))
        {
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(file))?.AsObject();
                if (root?["ephirSave"] is null) continue;
                var at = DateTime.TryParse(root["savedAt"]?.GetValue<string>(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t)
                    ? t : File.GetLastWriteTime(file);
                slots.Add(new SaveSlot(Path.GetFileNameWithoutExtension(file), at, root["scene"]?.GetValue<string>()));
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException) { }
        }
        return slots.OrderByDescending(s => s.SavedAt).ToList();
    }

    /// <summary>Writes the game (progress, the current scene's state and every visited scene's) to a slot file.</summary>
    public void Write(string slot = DefaultSlot)
    {
        // While a loaded game is still on its way, that game is what gets saved, not the scene about to be left.
        var scene = CurrentScene?.Invoke();
        if (scene is not null) CaptureScene(scene);
        var root = new JsonObject
        {
            ["ephirSave"] = FormatVersion,
            ["savedAt"] = DateTime.Now.ToString("o"),
            ["scene"] = _loading ?? scene?.Path,
            ["data"] = Data.Node.DeepClone(),
            ["scenes"] = _scenes.DeepClone(),
            [PersistentSection] = _persistent.DeepClone(),
        };
        Directory.CreateDirectory(Folder);
        var path = PathOf(slot);
        SafeFile.WriteAllText(path, root.ToJsonString(Indented)); // a crash mid-write leaves the old save intact
        Log.Info($"Game saved: {path}");
    }

    /// <summary>
    /// Reads a slot and goes to its scene, restoring every saveable component. False (logged) when the slot is
    /// missing or unreadable. With no scene manager only the data is read.
    /// </summary>
    public bool Load(string slot = DefaultSlot)
    {
        var path = PathOf(slot);
        JsonObject root;
        string? scenePath;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new InvalidDataException("it doesn't hold a saved game");
            scenePath = root["scene"]?.GetValue<string>() ?? CurrentScene?.Invoke()?.Path;
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            Log.Error($"Could not load save '{slot}': {e.Message}");
            return false;
        }
        bool changesScene = Scenes is not null && scenePath is not null;
        if (changesScene && !Scenes!.Change(scenePath!)) return false; // another change is in progress: nothing was touched
        if (changesScene) (_loading, _beforeLoad) = (scenePath, (Data, _scenes, _persistent));
        Data = new SaveData(root["data"]?.DeepClone() as JsonObject ?? []);
        _scenes = root["scenes"]?.DeepClone() as JsonObject ?? [];
        _persistent = root[PersistentSection]?.DeepClone() as JsonObject ?? [];
        if (changesScene) Log.Info($"Loading save '{slot}' ({scenePath})");
        return true;
    }

    /// <summary>The scene of a loaded game couldn't be opened, or its change was called off: the game goes on as it was.</summary>
    internal void AbandonLoad()
    {
        if (_beforeLoad is { } before) (Data, _scenes, _persistent) = before;
        (_loading, _beforeLoad) = (null, null);
    }

    /// <summary>Forgets all progress and scene state (a new game). Save files stay.</summary>
    public void New()
    {
        Data = new SaveData();
        _scenes = [];
        _persistent = [];
        _beforeLoad = null;
    }

    public void Delete(string slot = DefaultSlot)
    {
        if (File.Exists(PathOf(slot))) File.Delete(PathOf(slot));
    }

    // ---------------------------------------------------------------- scene state

    /// <summary>Remembers the state of every saveable component in <paramref name="scene"/>.</summary>
    internal void CaptureScene(Scene scene)
    {
        if (_loading is not null || scene.Path is null) return; // the scene being left must not overwrite what was just loaded
        var section = new JsonObject();
        foreach (var (key, persistent, saveable) in Saveables(scene))
        {
            var data = new SaveData();
            try { saveable.OnSave(data); }
            catch (Exception e) { Log.Error($"{saveable.GetType().Name}.OnSave failed: {e.Message}"); continue; }
            (persistent ? _persistent : section)[key] = data.Node;
        }
        _scenes[scene.Path] = section;
    }

    /// <summary>Gives saveable components in <paramref name="scene"/> their remembered state.</summary>
    internal void RestoreScene(Scene scene)
    {
        var section = scene.Path is null ? null : _scenes[scene.Path] as JsonObject;
        bool persistent = _loading is not null;
        (_loading, _beforeLoad) = (null, null);
        foreach (var (key, isPersistent, saveable) in Saveables(scene))
        {
            var source = isPersistent ? persistent ? _persistent : null : section;
            if (source?[key] is not JsonObject node) continue;
            try { saveable.OnLoad(new SaveData((JsonObject)node.DeepClone())); }
            catch (Exception e) { Log.Error($"{saveable.GetType().Name}.OnLoad failed: {e.Message}"); }
        }
    }

    /// <summary>
    /// Every saveable component with a stable key: entity id and component type for scene entities, and the
    /// persistent key plus the path below it for entities that travel between scenes (their ids may differ per scene).
    /// </summary>
    static IEnumerable<(string Key, bool Persistent, ISaveable Saveable)> Saveables(Scene scene)
    {
        foreach (var root in scene.Roots.ToArray())
        {
            var persistent = root.GetComponent<Persistent>();
            foreach (var e in root.SelfAndDescendants())
            {
                var counts = new Dictionary<Type, int>();
                foreach (var c in e.Components)
                {
                    if (c is not ISaveable s) continue;
                    int n = counts[c.GetType()] = counts.GetValueOrDefault(c.GetType()) + 1;
                    var type = c.GetType().FullName + (n > 1 ? $"#{n}" : "");
                    if (persistent is null) yield return ($"{e.Id:N}/{type}", false, s);
                    else yield return ($"{persistent.EffectiveKey}{RelativePath(root, e)}/{type}", true, s);
                }
            }
        }
    }

    static string RelativePath(Entity root, Entity e)
    {
        var parts = new List<string>();
        for (var x = e; x != root && x is not null; x = x.Parent) parts.Add(x.Name);
        parts.Reverse();
        return parts.Count == 0 ? "" : "/" + string.Join("/", parts);
    }
}

/// <summary>
/// The game's saves in one line: <c>Save.Set("coins", 3)</c>, <c>Save.Get("coins", 0)</c>, <c>Save.Write()</c>,
/// <c>Save.Load()</c>. Works on <see cref="SaveGame.Current"/>.
/// </summary>
public static class Save
{
    static SaveGame Game => SaveGame.Current ?? throw new InvalidOperationException("No game is running (SaveGame.Current is null).");

    public static void Set<T>(string key, T value) => Game.Data.Set(key, value);
    public static T Get<T>(string key, T fallback = default!) => Game.Data.Get(key, fallback);
    public static bool Has(string key) => Game.Data.Has(key);
    public static bool Remove(string key) => Game.Data.Remove(key);
    public static SaveData Data => Game.Data;

    public static void Write(string slot = SaveGame.DefaultSlot) => Game.Write(slot);
    public static bool Load(string slot = SaveGame.DefaultSlot) => Game.Load(slot);
    public static bool Exists(string slot = SaveGame.DefaultSlot) => Game.Exists(slot);
    public static void Delete(string slot = SaveGame.DefaultSlot) => Game.Delete(slot);
    public static void New() => Game.New();
    public static IReadOnlyList<SaveSlot> Slots() => Game.Slots();
}

/// <summary>
/// Player settings that outlive every save: volumes, zoom, key choices. <c>Settings.Set("musicVolume", 0.5f)</c> is
/// written to settings.json in the save folder shortly after (and when the game closes).
/// </summary>
public static class Settings
{
    static SaveData? _data;
    static string? _folder;
    static bool _dirty;

    /// <summary>Where settings.json lives (the game's save folder).</summary>
    public static string Folder
    {
        get => _folder ?? Path.Combine(Path.GetTempPath(), "Ephir");
        set
        {
            if (_folder == value) return;
            Flush();
            _folder = value;
            _data = null;
        }
    }

    public static string FilePath => Path.Combine(Folder, "settings.json");

    static SaveData Data
    {
        get
        {
            if (_data is not null) return _data;
            try
            {
                _data = File.Exists(FilePath) && JsonNode.Parse(File.ReadAllText(FilePath)) is JsonObject o ? new SaveData(o) : new SaveData();
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Log.Warn($"Settings could not be read ({e.Message}); starting fresh.");
                _data = new SaveData();
            }
            return _data;
        }
    }

    public static T Get<T>(string key, T fallback = default!) => Data.Get(key, fallback);

    public static void Set<T>(string key, T value)
    {
        Data.Set(key, value);
        _dirty = true;
    }

    public static bool Has(string key) => Data.Has(key);

    public static void Remove(string key)
    {
        if (Data.Remove(key)) _dirty = true;
    }

    /// <summary>Drops unsaved changes and reads settings.json again on next use.</summary>
    public static void Reload()
    {
        _data = null;
        _dirty = false;
    }

    /// <summary>Writes pending changes now (the game also does this every second and on exit).</summary>
    public static void Flush()
    {
        if (!_dirty || _data is null || _folder is null) return;
        _dirty = false;
        try
        {
            Directory.CreateDirectory(Folder);
            SafeFile.WriteAllText(FilePath, _data.Node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error($"Settings could not be written: {e.Message}");
        }
    }
}
