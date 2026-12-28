using System.Numerics;
using Silk.NET.Input;

namespace Ephir.Platform;

/// <summary>
/// Per-frame keyboard and mouse state.
/// "Down" means held; "Pressed"/"Released" are true only on the frame the change happened.
/// </summary>
public sealed class Input : IDisposable
{
    readonly IInputContext _context;
    readonly HashSet<Key> _down = [], _pressed = [], _released = [];
    readonly HashSet<MouseButton> _mouseDown = [], _mousePressed = [], _mouseReleased = [];
    Vector2 _mouseAtFrameStart;

    public Vector2 MousePosition { get; private set; }
    public Vector2 MouseDelta { get; private set; }
    public float ScrollDelta { get; private set; }

    internal Input(IInputContext context)
    {
        _context = context;
        foreach (var keyboard in context.Keyboards)
        {
            keyboard.KeyDown += (_, key, _) => { if (_down.Add(key)) _pressed.Add(key); };
            keyboard.KeyUp += (_, key, _) => { _down.Remove(key); _released.Add(key); };
        }
        foreach (var mouse in context.Mice)
        {
            mouse.MouseDown += (_, b) => { if (_mouseDown.Add(b)) _mousePressed.Add(b); };
            mouse.MouseUp += (_, b) => { _mouseDown.Remove(b); _mouseReleased.Add(b); };
            mouse.MouseMove += (_, p) => MousePosition = p;
            mouse.Scroll += (_, w) => ScrollDelta += w.Y;
        }
    }

    public bool IsDown(Key key) => _down.Contains(key);
    public bool WasPressed(Key key) => _pressed.Contains(key);
    public bool WasReleased(Key key) => _released.Contains(key);

    public bool IsDown(MouseButton button) => _mouseDown.Contains(button);
    public bool WasPressed(MouseButton button) => _mousePressed.Contains(button);
    public bool WasReleased(MouseButton button) => _mouseReleased.Contains(button);

    internal void BeginFrame()
    {
        _pressed.Clear();
        _released.Clear();
        _mousePressed.Clear();
        _mouseReleased.Clear();
        ScrollDelta = 0;
        _mouseAtFrameStart = MousePosition;
    }

    internal void EndFrame() => MouseDelta = MousePosition - _mouseAtFrameStart;

    public void Dispose() => _context.Dispose();
}
