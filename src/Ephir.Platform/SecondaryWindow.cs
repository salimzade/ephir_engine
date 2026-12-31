using Silk.NET.Core.Contexts;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace Ephir.Platform;

/// <summary>
/// One more OS window next to the game's, such as an editor panel taken out of it. Its events are pumped by
/// <see cref="EphirWindow.PollEvents"/> (one call serves every window); it has raw input of its own and no game input.
/// </summary>
public sealed class SecondaryWindow : IDisposable
{
    readonly IWindow _window;

    /// <summary>Raised when the size or the position changes (for remembering them).</summary>
    public event Action? Changed;

    /// <param name="position">Where to put it, in screen coordinates; ignored where the system places windows (Wayland).</param>
    public SecondaryWindow(string title, int width, int height, (int X, int Y)? position = null)
    {
        var options = WindowOptions.Default with
        {
            Title = title,
            Size = new Vector2D<int>(width, height),
            IsVisible = true,
            API = GraphicsAPI.None,
            WindowBorder = WindowBorder.Resizable,
            ShouldSwapAutomatically = false,
            IsEventDriven = false,
        };
        if (position is { } p) options = options with { Position = new Vector2D<int>(p.X, p.Y) };
        _window = Window.Create(options);
        _window.Resize += _ => Changed?.Invoke();
        _window.Move += _ => Changed?.Invoke();
    }

    public IInputContext Input { get; private set; } = null!;

    public void Initialize()
    {
        _window.Initialize();
        Input = _window.CreateInput();
    }

    public bool IsClosing => _window.IsClosing;

    /// <summary>Keeps it open after the close button was pressed (the owner hides it instead).</summary>
    public void CancelClose() => _window.IsClosing = false;

    public (int Width, int Height) Size => (_window.Size.X, _window.Size.Y);
    public (int Width, int Height) FramebufferSize => (_window.FramebufferSize.X, _window.FramebufferSize.Y);
    public bool IsMinimized => _window.WindowState == WindowState.Minimized || _window.FramebufferSize.X == 0;
    /// <summary>Screen position, or null where the system doesn't tell it (Wayland).</summary>
    public (int X, int Y)? Position => EphirWindow.TryPosition(_window);

    public INativeWindowSource NativeSource => _window;

    public void Dispose()
    {
        Input?.Dispose();
        _window.Reset();
        _window.Dispose();
    }
}
