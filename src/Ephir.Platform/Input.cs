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

    Vector2 _mouseDelta;
    float _scrollDelta;

    /// <summary>Mouse position in window coordinates (never blocked).</summary>
    public Vector2 MousePosition { get; private set; }
    public Vector2 MouseDelta => BlockMouse ? Vector2.Zero : _mouseDelta;
    public float ScrollDelta => BlockMouse ? 0f : _scrollDelta;

    /// <summary>When true, mouse buttons, movement and scroll read as idle. Set by tools (e.g. the editor) that own the mouse.</summary>
    public bool BlockMouse { get; set; }
    /// <summary>When true, keys read as released. Set by tools (e.g. the editor) while typing in a text field.</summary>
    public bool BlockKeyboard { get; set; }

    /// <summary>The underlying input devices, for tools that need raw events (the editor UI).</summary>
    public IInputContext Raw => _context;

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
            mouse.Scroll += (_, w) => _scrollDelta += w.Y;
        }
    }

    public bool IsDown(Key key) => !BlockKeyboard && _down.Contains(key);
    public bool WasPressed(Key key) => !BlockKeyboard && _pressed.Contains(key);
    public bool WasReleased(Key key) => !BlockKeyboard && _released.Contains(key);

    public bool IsDown(MouseButton button) => !BlockMouse && _mouseDown.Contains(button);
    public bool WasPressed(MouseButton button) => !BlockMouse && _mousePressed.Contains(button);
    public bool WasReleased(MouseButton button) => !BlockMouse && _mouseReleased.Contains(button);

    internal void BeginFrame()
    {
        _pressed.Clear();
        _released.Clear();
        _mousePressed.Clear();
        _mouseReleased.Clear();
        _scrollDelta = 0;
        _mouseAtFrameStart = MousePosition;
    }

    internal void EndFrame() => _mouseDelta = MousePosition - _mouseAtFrameStart;

    public void Dispose() => _context.Dispose();
}
