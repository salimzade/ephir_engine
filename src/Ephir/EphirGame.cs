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

    /// <summary>Optional wrapper such as the editor. Set before <see cref="Run"/>.</summary>
    public IGameOverlay? Overlay { get; set; }

    /// <summary>Where the game is shown in the window. Use it with <see cref="ViewportMouse"/> for picking.</summary>
    public GameViewport Viewport { get; set; }

    /// <summary>Mouse position relative to the game viewport's top-left corner.</summary>
    public Vector2 ViewportMouse => Input.MousePosition - Viewport.Position;

    /// <summary>Seconds per fixed update. Default 1/60.</summary>
    public double FixedTimeStep { get; set; } = 1.0 / 60.0;

    /// <summary>Background color used by the default <see cref="Render"/>.</summary>
    public Color ClearColor { get; set; } = Color.EphirNight;

    /// <summary>Largest frame time the loop will simulate, so a hitch doesn't cause a spiral of catch-up steps.</summary>
    const double MaxFrameTime = 0.25;

    protected virtual WindowSettings ConfigureWindow() => new();
    protected virtual void Init() { }
    protected virtual void FixedUpdate(float dt) { }
    protected virtual void Update(GameTime time) { }

    protected virtual void Render(Frame frame)
    {
        using var pass = frame.BeginPass(ClearColor);
    }

    protected virtual void Shutdown() { }

    /// <summary>Requests the game to close at the end of the current frame.</summary>
    public void Exit() => Window.Close();

    public void Run()
    {
        Log.Info("Ephir starting");
        NativeLibraries.Install();
        Window = new EphirWindow(ConfigureWindow());
        Window.Initialize();
        Graphics = new GraphicsDevice(Window);

        var (ww, wh) = Window.Size;
        Viewport = new GameViewport(Vector2.Zero, new Vector2(ww, wh));
        Init();
        Overlay?.Attach(this);

        var clock = Stopwatch.StartNew();
        double previous = 0, accumulator = 0, fpsTimer = 0;
        long frames = 0;
        int fpsFrames = 0;
        float fps = 0;

        while (!Window.IsClosing)
        {
            Window.PollEvents();
            if (Window.IsClosing) break;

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

            Time = new GameTime((float)frameTime, now, frames, fps);

            (ww, wh) = Window.Size;
            Viewport = new GameViewport(Vector2.Zero, new Vector2(ww, wh));
            Overlay?.BeginFrame(Time);

            if (Overlay?.ShouldUpdateGame() ?? true)
            {
                accumulator += frameTime;
                while (accumulator >= FixedTimeStep)
                {
                    FixedUpdate((float)FixedTimeStep);
                    accumulator -= FixedTimeStep;
                }
                Update(Time);
            }

            if (Window.IsMinimized)
            {
                Thread.Sleep(16); // nothing to draw; don't spin the CPU
                continue;
            }

            if (Graphics.TryBeginFrame(out var frame))
            {
                if (Overlay is null) Render(frame);
                else Overlay.Render(frame, Render);
                Graphics.EndFrame();
                frames++;
            }
        }

        Shutdown();
        Log.Info("Ephir stopped");
    }

    public virtual void Dispose()
    {
        Overlay?.Dispose();
        Graphics?.Dispose();
        Window?.Dispose();
        GC.SuppressFinalize(this);
    }
}
