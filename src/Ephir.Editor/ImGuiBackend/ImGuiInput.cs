using System.Numerics;
using ImGuiNET;
using Silk.NET.Input;

namespace Ephir.Editor.ImGuiBackend;

// The editor UI reads raw Silk.NET events; Ephir.Key and Ephir.MouseButton are for game code.
using Key = Silk.NET.Input.Key;
using MouseButton = Silk.NET.Input.MouseButton;

/// <summary>
/// Feeds raw keyboard and mouse events of one window into ImGui: into the context that was current when it was made,
/// whichever is current when the events come (one poll delivers the events of every window).
/// </summary>
public sealed class ImGuiInput : IDisposable
{
    readonly IInputContext _context;
    readonly nint _imgui;
    readonly Action<IKeyboard, Key, int> _keyDown, _keyUp;
    readonly Action<IKeyboard, char> _keyChar;
    readonly Action<IMouse, Vector2> _mouseMove;
    readonly Action<IMouse, MouseButton> _mouseDown, _mouseUp;
    readonly Action<IMouse, ScrollWheel> _scroll;
    bool _toggleRequested;
    StandardCursor _cursor = StandardCursor.Default;

    public ImGuiInput(IInputContext context)
    {
        _context = context;
        _imgui = ImGui.GetCurrentContext();
        _keyDown = (kb, key, _) => In(() => OnKey(kb, key, true));
        _keyUp = (kb, key, _) => In(() => OnKey(kb, key, false));
        _keyChar = (_, c) => In(() => ImGui.GetIO().AddInputCharacter(c));
        _mouseMove = (_, p) => In(() => ImGui.GetIO().AddMousePosEvent(p.X, p.Y));
        _mouseDown = (_, b) => In(() => OnMouseButton(b, true));
        _mouseUp = (_, b) => In(() => OnMouseButton(b, false));
        _scroll = (_, w) => In(() => ImGui.GetIO().AddMouseWheelEvent(w.X, w.Y));

        foreach (var kb in context.Keyboards)
        {
            kb.KeyDown += _keyDown;
            kb.KeyUp += _keyUp;
            kb.KeyChar += _keyChar;
        }
        foreach (var m in context.Mice)
        {
            m.MouseMove += _mouseMove;
            m.MouseDown += _mouseDown;
            m.MouseUp += _mouseUp;
            m.Scroll += _scroll;
        }
    }

    void In(Action action)
    {
        var current = ImGui.GetCurrentContext();
        if (current == _imgui)
        {
            action();
            return;
        }
        ImGui.SetCurrentContext(_imgui);
        try { action(); }
        finally { ImGui.SetCurrentContext(current); }
    }

    /// <summary>True once after F1 was pressed (toggles the editor UI).</summary>
    public bool ConsumeToggle()
    {
        bool t = _toggleRequested;
        _toggleRequested = false;
        return t;
    }

    /// <summary>Shows the pointer ImGui asked for (resize arrows, text beam). The game's own pointer is left alone.</summary>
    public void UpdateCursor(bool gameHasMouse)
    {
        var wanted = gameHasMouse ? StandardCursor.Default : ImGui.GetMouseCursor() switch
        {
            ImGuiMouseCursor.ResizeEW => StandardCursor.HResize,
            ImGuiMouseCursor.ResizeNS => StandardCursor.VResize,
            ImGuiMouseCursor.TextInput => StandardCursor.IBeam,
            ImGuiMouseCursor.Hand => StandardCursor.Hand,
            _ => StandardCursor.Default,
        };
        if (wanted == _cursor) return;
        _cursor = wanted;
        foreach (var m in _context.Mice)
            if (m.Cursor.IsSupported(wanted)) m.Cursor.StandardCursor = wanted;
    }

    void OnKey(IKeyboard kb, Key key, bool down)
    {
        if (down && key == Key.F1) _toggleRequested = true;
        var io = ImGui.GetIO();
        io.AddKeyEvent(ImGuiKey.ModCtrl, kb.IsKeyPressed(Key.ControlLeft) || kb.IsKeyPressed(Key.ControlRight));
        io.AddKeyEvent(ImGuiKey.ModShift, kb.IsKeyPressed(Key.ShiftLeft) || kb.IsKeyPressed(Key.ShiftRight));
        io.AddKeyEvent(ImGuiKey.ModAlt, kb.IsKeyPressed(Key.AltLeft) || kb.IsKeyPressed(Key.AltRight));
        io.AddKeyEvent(ImGuiKey.ModSuper, kb.IsKeyPressed(Key.SuperLeft) || kb.IsKeyPressed(Key.SuperRight));
        var mapped = Map(key);
        if (mapped != ImGuiKey.None) io.AddKeyEvent(mapped, down);
    }

    static void OnMouseButton(MouseButton button, bool down)
    {
        int index = button switch { MouseButton.Left => 0, MouseButton.Right => 1, MouseButton.Middle => 2, _ => -1 };
        if (index >= 0) ImGui.GetIO().AddMouseButtonEvent(index, down);
    }

    static ImGuiKey Map(Key key)
    {
        if (key is >= Key.A and <= Key.Z) return ImGuiKey.A + (key - Key.A);
        if (key is >= Key.Number0 and <= Key.Number9) return ImGuiKey._0 + (key - Key.Number0);
        if (key is >= Key.F1 and <= Key.F12) return ImGuiKey.F1 + (key - Key.F1);
        if (key is >= Key.Keypad0 and <= Key.Keypad9) return ImGuiKey.Keypad0 + (key - Key.Keypad0);
        return key switch
        {
            Key.Tab => ImGuiKey.Tab,
            Key.Left => ImGuiKey.LeftArrow,
            Key.Right => ImGuiKey.RightArrow,
            Key.Up => ImGuiKey.UpArrow,
            Key.Down => ImGuiKey.DownArrow,
            Key.PageUp => ImGuiKey.PageUp,
            Key.PageDown => ImGuiKey.PageDown,
            Key.Home => ImGuiKey.Home,
            Key.End => ImGuiKey.End,
            Key.Insert => ImGuiKey.Insert,
            Key.Delete => ImGuiKey.Delete,
            Key.Backspace => ImGuiKey.Backspace,
            Key.Space => ImGuiKey.Space,
            Key.Enter => ImGuiKey.Enter,
            Key.KeypadEnter => ImGuiKey.KeypadEnter,
            Key.KeypadDecimal => ImGuiKey.KeypadDecimal,
            Key.Escape => ImGuiKey.Escape,
            Key.Apostrophe => ImGuiKey.Apostrophe,
            Key.Comma => ImGuiKey.Comma,
            Key.Minus => ImGuiKey.Minus,
            Key.Period => ImGuiKey.Period,
            Key.Slash => ImGuiKey.Slash,
            Key.Semicolon => ImGuiKey.Semicolon,
            Key.Equal => ImGuiKey.Equal,
            Key.LeftBracket => ImGuiKey.LeftBracket,
            Key.BackSlash => ImGuiKey.Backslash,
            Key.RightBracket => ImGuiKey.RightBracket,
            Key.GraveAccent => ImGuiKey.GraveAccent,
            Key.ShiftLeft => ImGuiKey.LeftShift,
            Key.ShiftRight => ImGuiKey.RightShift,
            Key.ControlLeft => ImGuiKey.LeftCtrl,
            Key.ControlRight => ImGuiKey.RightCtrl,
            Key.AltLeft => ImGuiKey.LeftAlt,
            Key.AltRight => ImGuiKey.RightAlt,
            Key.SuperLeft => ImGuiKey.LeftSuper,
            Key.SuperRight => ImGuiKey.RightSuper,
            _ => ImGuiKey.None,
        };
    }

    public void Dispose()
    {
        foreach (var kb in _context.Keyboards)
        {
            kb.KeyDown -= _keyDown;
            kb.KeyUp -= _keyUp;
            kb.KeyChar -= _keyChar;
        }
        foreach (var m in _context.Mice)
        {
            m.MouseMove -= _mouseMove;
            m.MouseDown -= _mouseDown;
            m.MouseUp -= _mouseUp;
            m.Scroll -= _scroll;
        }
    }
}
