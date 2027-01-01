using Silk.NET.Core;
using Silk.NET.Core.Contexts;
using Silk.NET.GLFW;
using Silk.NET.Input;
using Silk.NET.Input.Glfw;
using Silk.NET.Maths;
using Silk.NET.Windowing;
using Silk.NET.Windowing.Glfw;

namespace Ephir.Platform;

/// <summary>
/// An OS window. Ephir drives its own loop, so the window only pumps events;
/// it never creates an OpenGL context (rendering goes through WebGPU).
/// </summary>
public sealed class EphirWindow : IDisposable
{
    readonly IWindow _window;

    public WindowSettings Settings { get; }
    public Input Input { get; private set; } = null!;

    /// <summary>Raised with the new framebuffer size in pixels.</summary>
    public event Action<int, int>? Resized;

    /// <summary>Raised with full paths when files or folders are dragged from the OS onto the window.</summary>
    public event Action<string[]>? FilesDropped;

    /// <param name="settings">The game's window.</param>
    /// <param name="splash">Starts as a hidden borderless window of this size instead: see <see cref="ShowSplash"/>.</param>
    public EphirWindow(WindowSettings settings, (int Width, int Height)? splash = null)
    {
        // Silk looks for these by the files next to the program, which a built game doesn't have (one executable).
        GlfwWindowing.RegisterPlatform();
        GlfwInput.RegisterPlatform();
        Settings = settings;
        IsSplash = splash is not null;
        var options = WindowOptions.Default with
        {
            Title = settings.Title,
            Size = splash is { } s ? new Vector2D<int>(s.Width, s.Height) : new Vector2D<int>(settings.Width, settings.Height),
            IsVisible = splash is null,
            API = GraphicsAPI.None,
            WindowBorder = splash is null ? Border : WindowBorder.Hidden,
            ShouldSwapAutomatically = false,
            IsEventDriven = false,
        };
        _window = Window.Create(options);
        _window.FramebufferResize += size => Resized?.Invoke(size.X, size.Y);
        _window.FileDrop += paths => FilesDropped?.Invoke(paths);
    }

    public void Initialize()
    {
        _window.Initialize();
        if (!Settings.MinimizeOnFocusLoss) KeepOpenWithoutFocus();
        if (Settings.Fullscreen && !IsSplash) _window.WindowState = WindowState.Fullscreen;
        Input = new Input(_window.CreateInput());
    }

    unsafe void KeepOpenWithoutFocus()
    {
        if (_window.Native?.Glfw is { } handle)
            GlfwProvider.GLFW.Value.SetWindowAttrib((WindowHandle*)handle, WindowAttributeSetter.AutoIconify, false);
    }

    /// <summary>
    /// Shows a picture (RGBA) as the window's icon. Does nothing where the system takes the icon from elsewhere:
    /// macOS from the app, Wayland from the desktop file.
    /// </summary>
    public void SetIcon(int width, int height, byte[] rgba)
    {
        try
        {
            int[] sizes = [16, 32, 48, 256];
            _window.SetWindowIcon(sizes.Select(s => new RawImage(s, s, IconImage.Square(width, height, rgba, s))).ToArray());
        }
        catch (Exception e) { Log.Trace($"No window icon: {e.Message}"); }
    }

    WindowBorder Border => Settings.Resizable ? WindowBorder.Resizable : WindowBorder.Fixed;

    /// <summary>The window is still the small one shown while loading.</summary>
    public bool IsSplash { get; private set; }

    /// <summary>Shows the splash window. Call when there is something to draw in it, so it doesn't open empty.</summary>
    public void ShowSplash()
    {
        Center();
        _window.IsVisible = true;
    }

    /// <summary>Turns the splash window into the game's.</summary>
    public void OpenMain()
    {
        if (!IsSplash) return;
        IsSplash = false;
        _window.IsVisible = false; // or the frame and the size would be seen changing one after the other
        _window.WindowBorder = Border;
        _window.Size = new Vector2D<int>(Settings.Width, Settings.Height);
        Center();
        _window.IsVisible = true;
        _window.DoEvents(); // takes in the new size before the next frame
    }

    void Center()
    {
        try { _window.Center(); }
        catch (Exception e) { Log.Trace($"The window can't be centered: {e.Message}"); } // Wayland places windows itself
    }

    public bool IsClosing => _window.IsClosing;
    public void Close() => _window.Close();

    /// <summary>Keeps the window open after <see cref="IsClosing"/> turned true, and brings it back when it was minimized.</summary>
    public void CancelClose()
    {
        _window.IsClosing = false;
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
    }

    public string Title
    {
        get => _window.Title;
        set => _window.Title = value;
    }

    /// <summary>Window size in screen coordinates (the space mouse positions are reported in).</summary>
    public (int Width, int Height) Size => (_window.Size.X, _window.Size.Y);
    public (int Width, int Height) FramebufferSize => (_window.FramebufferSize.X, _window.FramebufferSize.Y);
    public bool IsMinimized => _window.WindowState == WindowState.Minimized || _window.FramebufferSize.X == 0;

    /// <summary>Screen position, or null where the system doesn't tell it (Wayland).</summary>
    public (int X, int Y)? Position => TryPosition(_window);

    internal static (int X, int Y)? TryPosition(IWindow window)
    {
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") is { Length: > 0 }
            && Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") != "x11")
            return null; // GLFW on Wayland reports 0, 0 for every window
        try { return (window.Position.X, window.Position.Y); }
        catch (Exception) { return null; }
    }

    /// <summary>Native handles for graphics backends to create a surface from.</summary>
    public INativeWindowSource NativeSource => _window;

    /// <summary>Processes OS events and updates input state. Call once per frame.</summary>
    public void PollEvents()
    {
        Input.BeginFrame();
        _window.DoEvents();
        Input.EndFrame();
    }

    public void Dispose()
    {
        Input?.Dispose();
        _window.Reset();
        _window.Dispose();
    }
}
