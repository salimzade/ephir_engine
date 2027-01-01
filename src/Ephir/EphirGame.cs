using System.Diagnostics;
using System.Numerics;
using Ephir.Graphics;
using Ephir.Platform;

namespace Ephir;

/// <summary>
/// Base class for an Ephir game. Override the hooks you need and call <see cref="Run"/>.
/// <para>
/// Loop order each frame: poll input, run <see cref="FixedUpdate"/> zero or more times at a
/// fixed rate (use it for physics and deterministic logic), run <see cref="Update"/> once,
/// then <see cref="Render"/>.
/// </para>
/// </summary>
public abstract class EphirGame : IDisposable
{
    public EphirWindow Window { get; private set; } = null!;
    public GraphicsDevice Graphics { get; private set; } = null!;
    public Input Input => Window.Input;
    public GameTime Time { get; private set; }

    /// <summary>Sound: music, effects, 3D voices and volume buses. Silent (but working) when there's no audio device.</summary>
    public Audio.AudioEngine Audio { get; private set; } = null!;

    /// <summary>Optional wrapper such as the editor. Set before <see cref="Run"/>.</summary>
    public IGameOverlay? Overlay { get; set; }

    /// <summary>Where the game is shown in the window. Use it with <see cref="ViewportMouse"/> for picking.</summary>
    public GameViewport Viewport { get; set; }

    /// <summary>Mouse position relative to the game viewport's top-left corner.</summary>
    public Vector2 ViewportMouse => Input.MousePosition - Viewport.Position;

    /// <summary>How far the frame is between the last fixed update and the next (0..1), for interpolating physics.</summary>
    public float FixedAlpha { get; private set; } = 1f;

    /// <summary>Seconds per fixed update. Default 1/60.</summary>
    public double FixedTimeStep { get; set; } = 1.0 / 60.0;

    /// <summary>
    /// How fast game time runs: 1 normal, 0.5 slow motion, 0 paused (no fixed updates or physics; <c>Update</c> still runs
    /// with a zero <see cref="GameTime.DeltaTime"/>, so menus keep working with <see cref="GameTime.UnscaledDeltaTime"/>).
    /// </summary>
    public float TimeScale
    {
        get => _timeScale;
        set => _timeScale = Math.Max(0f, value);
    }

    float _timeScale = 1f;
    double _freeze;

    /// <summary>Stops game time for a moment of real time ("hitstop"), e.g. <c>Freeze(0.06f)</c> when a heavy blow lands.</summary>
    public void Freeze(float seconds) => _freeze = Math.Max(_freeze, seconds);

    /// <summary>Saves the next rendered frame as a PNG (the whole window, editor included).</summary>
    public void Screenshot(string path)
    {
        Graphics.CanCapture = true;
        _screenshotPath = path;
    }

    string? _screenshotPath;

    /// <summary>Where F12 puts screenshots.</summary>
    protected virtual string ScreenshotFolder => "Screenshots";

    /// <summary>Writes a captured frame. A folder that can't be written to is logged: it must not end the game.</summary>
    internal static bool SaveScreenshot(string path, int width, int height, byte[] rgba)
    {
        try
        {
            path = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Png.Write(path, width, height, rgba);
            Log.Info($"Screenshot saved: {path}");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log.Error($"Screenshot {path} could not be saved: {e.Message}");
            return false;
        }
    }

    /// <summary>Background color used by the default <see cref="Render"/>.</summary>
    public Color ClearColor { get; set; } = Color.EphirNight;

    FileWatcher? _inputWatcher;

    /// <summary>Largest frame time the loop will simulate, so a hitch doesn't cause a spiral of catch-up steps.</summary>
    const double MaxFrameTime = 0.25;

    /// <summary>How the window opens. By default as <c>Assets/Game.json</c> says (<see cref="GameSettings"/>).</summary>
    protected virtual WindowSettings ConfigureWindow() => WindowSettings.From(GameSettings.Current);

    /// <summary>A file that gets the log as well, or null.</summary>
    protected virtual string? LogFile => null;

    protected virtual void Init() { }
    protected virtual void FixedUpdate(float dt) { }
    protected virtual void Update(GameTime time) { }

    protected virtual void Render(Frame frame)
    {
        using var pass = frame.BeginPass(ClearColor);
    }

    protected virtual void Shutdown() { }

    /// <summary>
    /// EPHIR_SCREENSHOT=path.png saves a frame after EPHIR_SCREENSHOT_FRAME frames (default 90) and, with
    /// EPHIR_SCREENSHOT_EXIT=1, quits: for checking visuals from scripts and CI.
    /// </summary>
    void AutoScreenshot(long frame)
    {
        var path = Environment.GetEnvironmentVariable("EPHIR_SCREENSHOT");
        if (string.IsNullOrEmpty(path)) return;
        int at = int.TryParse(Environment.GetEnvironmentVariable("EPHIR_SCREENSHOT_FRAME"), out var n) ? n : 90;
        if (frame == at)
        {
            Screenshot(path);
            var stats = Graphics.Stats;
            Log.Info($"Frame {frame}: {stats.DrawCalls} draw calls, {stats.Instances} copies, {stats.Triangles:N0} triangles, {Time.Fps:0} fps");
        }
        else if (frame == at + 2 && ExitsAfterScreenshot) Exit();
    }

    static bool ExitsAfterScreenshot => Environment.GetEnvironmentVariable("EPHIR_SCREENSHOT") is { Length: > 0 }
        && Environment.GetEnvironmentVariable("EPHIR_SCREENSHOT_EXIT") == "1";

    /// <summary>Requests the game to close at the end of the current frame.</summary>
    public void Exit() => Window.Close();

    public void Run()
    {
        if (LogFile is { } file) Log.ToFile(file);
        try { RunLoop(); }
        catch (Exception e) when (Report(e)) { throw; }
        finally { Log.CloseFile(); }

        static bool Report(Exception e)
        {
            Log.Error($"The game crashed: {e}");
            return false;
        }
    }

    /// <summary>Gives the window the icon from its settings.</summary>
    void LoadIcon(string assetPath)
    {
        if (assetPath.Length == 0) return;
        try
        {
            var image = StbImageSharp.ImageResult.FromMemory(Assets.ReadBytes(assetPath), StbImageSharp.ColorComponents.RedGreenBlueAlpha);
            Window.SetIcon(image.Width, image.Height, image.Data);
        }
        catch (Exception e) { Log.Warn($"Icon {assetPath} could not be loaded: {e.Message}"); }
    }

    void RunLoop()
    {
        Log.Info("Ephir starting");
        NativeLibraries.Install();
        var splash = Overlay?.SplashSize;
        var settings = ConfigureWindow();
        if (Overlay is not null) settings = settings with { Fullscreen = false }; // the editor needs its window
        // Nobody is there to bring the window back when another one takes the focus: it would wait for its frame for good.
        if (ExitsAfterScreenshot) settings = settings with { MinimizeOnFocusLoss = false };
        Window = new EphirWindow(settings, splash);
        Window.Initialize();
        if (Overlay is null) LoadIcon(settings.Icon);
        Graphics = new GraphicsDevice(Window);
        void Loading(string step, float progress)
        {
            if (splash is not null) Overlay!.Loading(this, step, progress);
        }
        if (splash is not null) Window.ShowSplash();
        Loading("Starting", 0.1f);
        Audio = new Audio.AudioEngine(useDevice: Environment.GetEnvironmentVariable("EPHIR_NO_AUDIO") != "1");

        var (ww, wh) = splash is null ? Window.Size : (Window.Settings.Width, Window.Settings.Height);
        Viewport = new GameViewport(Vector2.Zero, new Vector2(ww, wh));
        LoadInputActions();
        Loading("Loading the game", 0.25f);
        Init();
        Loading("Opening the editor", 0.5f);
        Overlay?.Attach(this);

        var clock = Stopwatch.StartNew();
        double previous = 0, accumulator = 0, fpsTimer = 0;
        long frames = 0, shown = 0; // shown: without those of the splash
        int fpsFrames = 0;
        float fps = 0;
        bool minimized = false;

        bool Closing()
        {
            if (!Window.IsClosing) return false;
            if (Overlay?.AllowClose() ?? true) return true;
            Window.CancelClose();
            return false;
        }

        while (!Closing())
        {
            Window.PollEvents();
            if (Closing()) break;
            if (_inputWatcher?.PollChanged() == true) LoadInputActions(reload: true);
            if (Input.WasPressed(Key.F12)) Screenshot(Path.Combine(ScreenshotFolder, $"ephir-{DateTime.Now:yyyyMMdd-HHmmss}.png"));

            double now = clock.Elapsed.TotalSeconds;
            double frameTime = Math.Min(now - previous, MaxFrameTime);
            previous = now;

            fpsTimer += frameTime;
            fpsFrames++;
            if (fpsTimer >= 1.0)
            {
                fps = (float)(fpsFrames / fpsTimer);
                fpsTimer = 0;
                fpsFrames = 0;
            }

            double scaled = _freeze > 0 ? 0 : frameTime * _timeScale;
            _freeze = Math.Max(0, _freeze - frameTime);
            var realTime = new GameTime((float)frameTime, now, frames, fps);
            Time = realTime with { DeltaTime = (float)scaled, UnscaledDeltaTime = (float)frameTime };

            Audio.Update((float)frameTime);

            (ww, wh) = Window.Size;
            Viewport = new GameViewport(Vector2.Zero, new Vector2(ww, wh));
            Overlay?.BeginFrame(realTime); // tools run in real time, paused or not
            bool loading = Overlay?.IsLoading ?? false;
            if (Window.IsSplash && !loading) Window.OpenMain();

            if (Overlay?.ShouldUpdateGame() ?? true)
            {
                accumulator += scaled;
                while (accumulator >= FixedTimeStep)
                {
                    FixedUpdate((float)FixedTimeStep);
                    accumulator -= FixedTimeStep;
                }
                FixedAlpha = (float)(accumulator / FixedTimeStep);
                Update(Time);
            }

            if (Window.IsMinimized != minimized)
            {
                minimized = !minimized;
                Log.Info(minimized ? "Window minimized: drawing is paused" : "Window restored: drawing again");
            }
            if (minimized)
            {
                Thread.Sleep(16); // nothing to draw; don't spin the CPU
                continue;
            }

            if (Graphics.TryBeginFrame(out var frame))
            {
                if (Overlay is null) Render(frame);
                else Overlay.Render(frame, Render);
                if (_screenshotPath is { } shot && Graphics.CanCapture)
                {
                    _screenshotPath = null;
                    frame.Capture((w, h, rgba) => SaveScreenshot(shot, w, h, rgba));
                }
                Graphics.EndFrame();
                if (!loading) AutoScreenshot(shown++);
                frames++;
            }
        }

        Shutdown();
        Log.Info("Ephir stopped");
    }

    /// <summary>Loads <c>Assets/Input.json</c> (or default actions when the game has none) and watches it for edits.</summary>
    void LoadInputActions(bool reload = false)
    {
        try
        {
            if (Assets.Exists(InputActionSet.DefaultFile))
            {
                var json = Assets.ReadText(InputActionSet.DefaultFile);
                if (reload && json == Input.Actions.ToJson()) return; // our own save (e.g. from the editor's Input panel)
                Input.Actions.Load(json);
                if (reload) Log.Info($"Input actions reloaded ({Input.Actions.All.Count})");
            }
            else if (!reload) Input.Actions.AddDefaults();
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException)
        {
            Log.Error($"{InputActionSet.DefaultFile} could not be read: {e.Message}");
        }
        if (_inputWatcher is null && Assets.IsSourceFolder && Directory.Exists(Assets.Root)) _inputWatcher = new FileWatcher(Assets.Path(InputActionSet.DefaultFile));
    }

    public virtual void Dispose()
    {
        _inputWatcher?.Dispose();
        Overlay?.Dispose();
        Audio?.Dispose();
        Graphics?.Dispose();
        Window?.Dispose();
        GC.SuppressFinalize(this);
    }
}
