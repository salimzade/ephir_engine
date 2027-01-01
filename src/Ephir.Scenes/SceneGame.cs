using System.Numerics;
using Ephir.Graphics;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes;

/// <summary>
/// A game made of scenes. It loads <see cref="StartScene"/> (building it with <see cref="BuildDefaultScene"/> the first
/// time), updates its components in play mode and renders it through the main camera.
/// Without the editor the game starts playing at once; inside the editor it starts in edit mode.
/// </summary>
/// <example><code>
/// public sealed class MyGame : SceneGame
/// {
///     public override string StartScene => "Scenes/Level1.scene";
///     protected override void BuildDefaultScene(Scene scene) { /* create entities */ }
/// }
/// </code></example>
public abstract class SceneGame : EphirGame
{
    Scene _scene = new();

    /// <summary>
    /// Asset path of the first scene, from <c>Assets/Game.json</c> by default. Created with <see cref="BuildDefaultScene"/>
    /// if the file doesn't exist.
    /// </summary>
    public virtual string StartScene => GameSettings.Current.StartScene;

    public Scene Scene
    {
        get => _scene;
        set
        {
            if (value == _scene) return;
            _scene.Game = null;
            _scene = value;
            value.Game = this;
        }
    }

    public TextureCache Textures { get; private set; } = null!;
    public SceneRenderer Renderer { get; private set; } = null!;

    /// <summary>When set (by the editor's scene view), the scene is drawn through this camera instead of the main camera.</summary>
    public Camera? EditorCamera { get; set; }

    /// <summary>Extra drawing after the scene's renderers (the editor uses it for grids and outlines).</summary>
    public event Action<RenderContext>? AfterSceneRender;

    /// <summary>Raised after a scene was loaded or replaced through <see cref="LoadScene"/>.</summary>
    public event Action<Scene>? SceneLoaded;

    /// <summary>Where the player's own key choices live in <see cref="Saving.Settings"/>.</summary>
    const string BindingsSetting = "inputBindings";

    Camera? _fallbackCamera; // made when first needed: the style comes from Game.json, read once the assets are found
    double _settingsFlushAt;

    protected SceneGame() => Scenes = new SceneManager(() => _scene);

    /// <summary>Scene changes with fades, persistent entities and additive loading: <c>Scenes.Change("Scenes/Cave.scene")</c>.</summary>
    public SceneManager Scenes { get; }

    /// <summary>Progress and save slots (also reachable as the static <see cref="Saving.Save"/>).</summary>
    public Saving.SaveGame Saves { get; private set; } = null!;

    /// <summary>
    /// Where saves and settings.json go: the user's application data folder, named after the window title
    /// (~/.local/share/&lt;title&gt; on Linux, %LOCALAPPDATA%\&lt;title&gt; on Windows). <c>EPHIR_SAVE_DIR</c> overrides it.
    /// </summary>
    protected virtual string SaveFolder
    {
        get
        {
            if (Environment.GetEnvironmentVariable("EPHIR_SAVE_DIR") is { Length: > 0 } dir) return dir;
            var name = string.Concat(ConfigureWindow().Title.Split(Path.GetInvalidFileNameChars())).Trim();
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), name.Length > 0 ? name : "Ephir Game");
        }
    }

    /// <summary>A built game has no console: its log goes to log.txt next to the saves.</summary>
    protected override string? LogFile => Assets.IsPacked ? Path.Combine(SaveFolder, "log.txt") : null;

    /// <summary>A built game may be installed where it can't write, so its screenshots go next to the saves.</summary>
    protected override string ScreenshotFolder => Assets.IsPacked ? Path.Combine(SaveFolder, "Screenshots") : base.ScreenshotFolder;

    internal void RaiseSceneLoaded(Scene scene) => SceneLoaded?.Invoke(scene);

    protected sealed override void Init()
    {
        Textures = new TextureCache(Graphics);
        Renderer = new SceneRenderer(Graphics, Textures);
        var folder = SaveFolder;
        Saving.Settings.Folder = folder;
        Input.Actions.LoadPlayerBindings(Saving.Settings.Get<Dictionary<string, string[]>>(BindingsSetting));
        Input.Actions.PlayerBindingsChanged += () => Saving.Settings.Set(BindingsSetting, new Dictionary<string, string[]>(Input.Actions.PlayerBindings));
        Saves = new Saving.SaveGame(folder) { Scenes = Scenes, CurrentScene = () => _scene };
        Scenes.Saves = Saves;
        Saving.SaveGame.Current = Saves;
        OnInit();
        Physics.PhysicsSettings.Load();
        LoadStartScene();
        if (Overlay is null) Scene.IsPlaying = true; // the editor decides when to play
    }

    /// <summary>Your setup that runs before the first scene loads (e.g. generating assets).</summary>
    protected virtual void OnInit() { }

    /// <summary>Fills a brand-new start scene. The default adds a camera for the game's style (Assets/Game.json), and a sun, a sky and post-processing in 3D.</summary>
    protected virtual void BuildDefaultScene(Scene scene)
    {
        scene.CreateEntity("Main Camera").AddComponent<SceneCamera>().ApplyStyle(GameSettings.Current.Style);
        if (GameSettings.Current.Style != GameStyle.ThreeD) return;
        Light.CreateSun(scene);
        SceneEnvironment.Create(scene);
        PostProcessing.Create(scene);
    }

    void LoadStartScene()
    {
        if (Assets.Exists(StartScene))
        {
            LoadScene(StartScene);
            return;
        }
        var scene = new Scene(Path.GetFileNameWithoutExtension(StartScene)) { Path = StartScene };
        BuildDefaultScene(scene);
        if (Assets.IsPacked) Log.Error($"The start scene {StartScene} is missing from the game.");
        else
        {
            SceneSerializer.Save(scene, StartScene);
            Log.Info($"Created {StartScene}");
        }
        Scene = scene;
        SceneLoaded?.Invoke(scene);
    }

    /// <summary>Replaces the current scene with the one saved at <paramref name="assetPath"/>.</summary>
    public void LoadScene(string assetPath)
    {
        var scene = SceneSerializer.Load(assetPath);
        bool playing = _scene.IsPlaying;
        _scene.Unload();
        scene.IsPlaying = playing;
        Scene = scene;
        Log.Info($"Scene loaded: {assetPath} ({scene.EntityCount} entities)");
        SceneLoaded?.Invoke(scene);
    }

    /// <summary>Saves the current scene to its path (or <paramref name="assetPath"/>).</summary>
    public void SaveScene(string? assetPath = null)
    {
        var path = assetPath ?? _scene.Path ?? StartScene;
        SceneSerializer.Save(_scene, path);
    }

    protected override void FixedUpdate(float dt) => _scene.FixedUpdate(dt);

    protected override void Update(GameTime time)
    {
        Textures.Poll(time.TotalTime);
        Renderer.Models.Poll(time.TotalTime);
        Renderer.Materials.Poll(time.TotalTime);
        Renderer.Time = time.TotalTime;
        Scenes.Update(time.UnscaledDeltaTime);
        _scene.Update(time);
        if (time.TotalTime >= _settingsFlushAt)
        {
            _settingsFlushAt = time.TotalTime + 1;
            Saving.Settings.Flush();
        }
    }

    protected override void Render(Frame frame)
    {
        var main = _scene.MainCamera;
        var camera = EditorCamera ?? main?.Camera ?? (_fallbackCamera ??= Camera.ForStyle(GameSettings.Current.Style));
        var clear = main?.Background ?? ClearColor;
        Renderer.Render(frame, _scene, camera, clear, EditorCamera is not null, ctx =>
        {
            AfterSceneRender?.Invoke(ctx);
            if (Scenes.FadeAlpha > 0 && EditorCamera is null)
                ctx.Feature<FadeFeature>().Color = Scenes.FadeColor with { A = Scenes.FadeColor.A * Scenes.FadeAlpha };
        });
    }

    /// <summary>A ray from the main camera through the mouse, or null when the mouse is outside the game view.</summary>
    public Ray? MouseRay()
    {
        var size = Viewport.Size;
        var mouse = ViewportMouse;
        if (_scene.MainCamera is not { } cam || size.X < 1 || size.Y < 1 ||
            mouse.X < 0 || mouse.Y < 0 || mouse.X >= size.X || mouse.Y >= size.Y) return null;
        return cam.Camera.ScreenPointToRay(mouse, (int)size.X, (int)size.Y);
    }

    protected override void Shutdown()
    {
        _scene.Unload();
        Saving.Settings.Flush();
    }

    public override void Dispose()
    {
        Renderer?.Dispose();
        Textures?.Dispose();
        base.Dispose();
    }
}
