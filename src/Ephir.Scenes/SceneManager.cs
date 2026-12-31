using System.Text.Json.Nodes;
using Ephir.Scenes.Saving;

namespace Ephir.Scenes;

/// <summary>Another scene being loaded into the current one (<see cref="SceneManager.LoadAdditive"/>).</summary>
public sealed class SceneLoad
{
    internal SceneLoad(string path, Scene target, Task<(string Name, JsonArray Entities)> reading)
    {
        Path = path;
        Target = target;
        Reading = reading;
    }

    internal readonly Scene Target;
    internal readonly Task<(string Name, JsonArray Entities)> Reading;
    readonly List<Entity> _roots = [];

    public string Path { get; }

    /// <summary>Loaded (or failed: see <see cref="Error"/>).</summary>
    public bool IsDone { get; private set; }

    /// <summary>Why loading failed, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>The top-level entities that came from the file.</summary>
    public IReadOnlyList<Entity> Roots => _roots;

    /// <summary>Raised once loading finished (also when it failed).</summary>
    public event Action<SceneLoad>? Completed;

    internal void Finish(IEnumerable<Entity> roots, string? error)
    {
        _roots.AddRange(roots);
        Error = error;
        IsDone = true;
        Completed?.Invoke(this);
    }

    /// <summary>Destroys the entities this load added.</summary>
    public void Unload()
    {
        foreach (var root in _roots) Target.Destroy(root);
        _roots.Clear();
    }
}

/// <summary>
/// Moves the game between scenes: <c>Game.Scenes.Change("Scenes/Cave.scene")</c> fades the screen out, reads the file
/// in the background, swaps the scene and fades back in. Entities with a <see cref="Persistent"/> component stay
/// (the hero, the camera, the UI, the music); everything else is replaced. Saveable components keep their state per
/// scene for the rest of the game (see <see cref="SaveGame"/>), so coming back finds things as they were left.
/// </summary>
public sealed class SceneManager
{
    enum Stage { FadingOut, Swapping, FadingIn }

    sealed class Pending(string path, float fade, bool keepPersistent, Action<Scene>? loaded, Task<(string, JsonArray)> reading)
    {
        public readonly string Path = path;
        public readonly float Fade = fade;
        public readonly bool KeepPersistent = keepPersistent;
        public readonly Action<Scene>? Loaded = loaded;
        public readonly Task<(string Name, JsonArray Entities)> Reading = reading;
        public Stage Stage;
    }

    readonly Func<Scene> _scene;
    readonly List<SceneLoad> _additive = [];
    Pending? _pending;

    public SceneManager(Func<Scene> scene) => _scene = scene;

    /// <summary>Keeps scene state between scenes and in save files; null: nothing is kept.</summary>
    public SaveGame? Saves { get; set; }

    /// <summary>Seconds to fade out (and again to fade in) when changing scenes.</summary>
    public float FadeTime { get; set; } = 0.35f;

    public Color FadeColor { get; set; } = Color.Black;

    /// <summary>How much the screen is covered by the fade right now (0..1).</summary>
    public float FadeAlpha { get; private set; }

    /// <summary>A scene change is in progress (fading or loading).</summary>
    public bool IsChanging => _pending is not null;

    /// <summary>The asset path of the scene playing now.</summary>
    public string? Current => _scene().Path;

    /// <summary>Raised after a scene change, once the new entities are in place (before they Start).</summary>
    public event Action<Scene>? Loaded;

    /// <summary>
    /// Changes to the scene at <paramref name="path"/>: fades out, swaps, fades in. <paramref name="loaded"/> runs once
    /// the new entities exist (e.g. to put the hero at a spawn point). With <paramref name="keepPersistent"/> false
    /// persistent entities are replaced too (a new game). Ignored while another change is in progress.
    /// </summary>
    public bool Change(string path, Action<Scene>? loaded = null, float? fade = null, bool keepPersistent = true)
    {
        if (_pending is not null)
        {
            Log.Warn($"Already changing to {_pending.Path}; ignoring {path}.");
            return false;
        }
        _pending = new Pending(path, MathF.Max(0, fade ?? FadeTime), keepPersistent, loaded, Read(path));
        return true;
    }

    /// <summary>Loads the scene again (persistent entities stay).</summary>
    public bool Reload(Action<Scene>? loaded = null, float? fade = null) =>
        Current is { } path && Change(path, loaded, fade);

    /// <summary>Changes scene right away, without fading or waiting (tools, tests, loading screens of your own).</summary>
    public void ChangeNow(string path, Action<Scene>? loaded = null, bool keepPersistent = true)
    {
        var (name, entities) = ReadNow(path);
        _pending = null;
        FadeAlpha = 0;
        Swap(path, name, entities, keepPersistent, loaded);
    }

    /// <summary>
    /// Adds the entities of another scene to the current one (a level section, a shared lighting rig) without
    /// unloading anything. They arrive in a frame or two; <see cref="SceneLoad.Unload"/> removes them again.
    /// </summary>
    public SceneLoad LoadAdditive(string path)
    {
        var load = new SceneLoad(path, _scene(), Read(path));
        _additive.Add(load);
        return load;
    }

    /// <summary>Drops a change in progress and clears the fade (the editor's Stop).</summary>
    public void Cancel()
    {
        _pending = null;
        _additive.Clear();
        FadeAlpha = 0;
        Saves?.AbandonLoad();
    }

    /// <summary>Advances fades and finishes loads. Call once a frame with real (unscaled) seconds, before the scene updates.</summary>
    public void Update(float dt)
    {
        for (int i = 0; i < _additive.Count; i++)
        {
            var load = _additive[i];
            if (!load.Reading.IsCompleted) continue;
            _additive.RemoveAt(i--);
            if (load.Target != _scene())
            {
                load.Finish([], SceneLeft);
                continue;
            }
            if (load.Reading.Exception is { } e)
            {
                Log.Error($"Could not load {load.Path}: {e.GetBaseException().Message}");
                load.Finish([], e.GetBaseException().Message);
                continue;
            }
            var roots = SceneSerializer.DeserializeEntities(load.Target, load.Reading.Result.Entities, null, newIds: true, skipPersistent: true);
            Log.Info($"Scene added: {load.Path} ({roots.Count} root entities)");
            load.Finish(roots, null);
        }

        if (_pending is not { } p) return;
        float step = p.Fade > 0 ? dt / p.Fade : 1f;
        switch (p.Stage)
        {
            case Stage.FadingOut:
                FadeAlpha = MathF.Min(1, FadeAlpha + step);
                if (FadeAlpha >= 1 || p.Fade <= 0) p.Stage = Stage.Swapping;
                break;
            case Stage.Swapping:
                if (!p.Reading.IsCompleted) break; // still reading the file: stay dark
                if (p.Reading.Exception is { } e)
                {
                    Log.Error($"Could not load {p.Path}: {e.GetBaseException().Message}");
                    Saves?.AbandonLoad();
                }
                else Swap(p.Path, p.Reading.Result.Name, p.Reading.Result.Entities, p.KeepPersistent, p.Loaded);
                p.Stage = Stage.FadingIn;
                break;
            case Stage.FadingIn:
                FadeAlpha = MathF.Max(0, FadeAlpha - step);
                if (FadeAlpha <= 0 && _pending == p) _pending = null;
                break;
        }
    }

    const string SceneLeft = "The scene changed before it was loaded.";

    void Swap(string path, string name, JsonArray entities, bool keepPersistent, Action<Scene>? loaded)
    {
        var scene = _scene();
        if (keepPersistent) Saves?.CaptureScene(scene); // a full reload (new game) starts from the files
        foreach (var root in scene.Roots.ToArray())
            if (!keepPersistent || root.GetComponent<Persistent>() is null) scene.Destroy(root);
        var dropped = _additive.ToArray();
        _additive.Clear();
        foreach (var load in dropped) load.Finish([], SceneLeft);
        scene.Path = path;
        scene.Name = name;
        // The new scene's entities get fresh copies of the entities they reference; persistent duplicates are skipped.
        SceneSerializer.DeserializeEntities(scene, entities, null, newIds: false, skipPersistent: keepPersistent);
        Saves?.RestoreScene(scene);
        Log.Info($"Scene changed: {path} ({scene.EntityCount} entities)");
        loaded?.Invoke(scene);
        Loaded?.Invoke(scene);
        scene.Game?.RaiseSceneLoaded(scene);
    }

    static Task<(string Name, JsonArray Entities)> Read(string path) => Task.Run(() => ReadNow(path));

    static (string Name, JsonArray Entities) ReadNow(string path)
    {
        var root = JsonNode.Parse(Assets.ReadText(path))?.AsObject() ?? throw new InvalidDataException($"{path} is empty.");
        var name = root["name"]?.GetValue<string>() ?? System.IO.Path.GetFileNameWithoutExtension(path);
        return (name, root["entities"] as JsonArray ?? []);
    }
}
