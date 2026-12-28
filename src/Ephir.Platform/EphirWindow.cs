using Silk.NET.Core.Contexts;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;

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

    public EphirWindow(WindowSettings settings)
    {
        Settings = settings;
        var options = WindowOptions.Default with
        {
            Title = settings.Title,
            Size = new Vector2D<int>(settings.Width, settings.Height),
            API = GraphicsAPI.None,
            WindowBorder = settings.Resizable ? WindowBorder.Resizable : WindowBorder.Fixed,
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
        Input = new Input(_window.CreateInput());
    }

    public bool IsClosing => _window.IsClosing;
    public void Close() => _window.Close();

    public string Title
    {
        get => _window.Title;
        set => _window.Title = value;
    }

    /// <summary>Window size in screen coordinates (the space mouse positions are reported in).</summary>
    public (int Width, int Height) Size => (_window.Size.X, _window.Size.Y);
    public (int Width, int Height) FramebufferSize => (_window.FramebufferSize.X, _window.FramebufferSize.Y);
    public bool IsMinimized => _window.WindowState == WindowState.Minimized || _window.FramebufferSize.X == 0;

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
