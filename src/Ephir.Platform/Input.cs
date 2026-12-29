using System.Numerics;
using Silk.NET.Input;

namespace Ephir.Platform;

/// <summary>
/// Per-frame keyboard, mouse and gamepad state, plus named <see cref="Actions"/>.
/// "Down" means held; "Pressed"/"Released" are true only on the frame the change happened.
/// </summary>
/// <remarks>Prefer actions in game code (<c>Input.Action("Jump").Pressed</c>): players can rebind them and gamepads work too.</remarks>
public sealed class Input : IDisposable
{
    const int GamepadButtonCount = 15;
    const float StickDeadzone = 0.15f;

    readonly IInputContext? _context;
    readonly HashSet<Key> _down = [], _pressed = [], _released = [];
    readonly HashSet<MouseButton> _mouseDown = [], _mousePressed = [], _mouseReleased = [];
    readonly bool[] _padDown = new bool[GamepadButtonCount], _padWasDown = new bool[GamepadButtonCount];
    readonly System.Text.StringBuilder _typed = new();
    string _typedText = "";
    Vector2 _mouseAtFrameStart;
    Vector2 _mouseDelta;
    float _scrollDelta;

    /// <summary>Mouse position in window coordinates (never blocked).</summary>
    public Vector2 MousePosition { get; private set; }
    public Vector2 MouseDelta => BlockMouse ? Vector2.Zero : _mouseDelta;
    public float ScrollDelta => BlockMouse ? 0f : _scrollDelta;

    /// <summary>When true, mouse buttons, movement and scroll read as idle. Set by tools (e.g. the editor) that own the mouse.</summary>
    public bool BlockMouse { get; set; }
    /// <summary>When true, keys and gamepads read as idle. Set by tools (e.g. the editor) while the game doesn't have focus.</summary>
    public bool BlockKeyboard { get; set; }

    /// <summary>Named actions such as "Move" or "Jump", loaded from <c>Assets/Input.json</c>.</summary>
    public InputActionSet Actions { get; }

    /// <summary>The underlying input devices, for tools that need raw events (the editor UI).</summary>
    public IInputContext Raw => _context ?? throw new InvalidOperationException("This Input has no window.");

    internal Input(IInputContext context)
    {
        _context = context;
        Actions = new InputActionSet(this);
        foreach (var keyboard in context.Keyboards)
        {
            keyboard.KeyDown += (_, key, _) => { if (_down.Add((Key)(int)key)) _pressed.Add((Key)(int)key); };
            keyboard.KeyUp += (_, key, _) => { _down.Remove((Key)(int)key); _released.Add((Key)(int)key); };
            keyboard.KeyChar += (_, c) => { if (!char.IsControl(c)) _typed.Append(c); };
        }
        foreach (var mouse in context.Mice)
        {
            mouse.MouseDown += (_, b) => { if (_mouseDown.Add((MouseButton)(int)b)) _mousePressed.Add((MouseButton)(int)b); };
            mouse.MouseUp += (_, b) => { _mouseDown.Remove((MouseButton)(int)b); _mouseReleased.Add((MouseButton)(int)b); };
            mouse.MouseMove += (_, p) => MousePosition = p;
            mouse.Scroll += (_, w) => _scrollDelta += w.Y;
        }
    }

    /// <summary>An Input with no devices, driven by the Simulate methods (tests).</summary>
    internal Input() => Actions = new InputActionSet(this);

    // Simulated devices for tests.
    readonly bool[] _simPad = new bool[GamepadButtonCount];
    Vector2 _simLeft, _simRight;
    float _simLT, _simRT;

    internal void SimulateKey(Key key, bool down)
    {
        if (down) { if (_down.Add(key)) _pressed.Add(key); }
        else if (_down.Remove(key)) _released.Add(key);
    }

    internal void SimulateMouse(MouseButton button, bool down)
    {
        if (down) { if (_mouseDown.Add(button)) _mousePressed.Add(button); }
        else if (_mouseDown.Remove(button)) _mouseReleased.Add(button);
    }

    internal void SimulateText(string text) => _typed.Append(text);

    internal void SimulateScroll(float steps) => _scrollDelta += steps;
    internal void SimulateGamepad(GamepadButton button, bool down) => _simPad[(int)button] = down;

    internal void SimulateSticks(Vector2 left, Vector2 right = default, float leftTrigger = 0, float rightTrigger = 0) =>
        (_simLeft, _simRight, _simLT, _simRT) = (left, right, leftTrigger, rightTrigger);

    // ---------------------------------------------------------------- keyboard and mouse

    /// <summary>Characters typed this frame, with the keyboard layout and Shift applied (for text fields).</summary>
    public string TypedText => BlockKeyboard ? "" : _typedText;

    public bool IsDown(Key key) => !BlockKeyboard && _down.Contains(key);
    public bool WasPressed(Key key) => !BlockKeyboard && _pressed.Contains(key);
    public bool WasReleased(Key key) => !BlockKeyboard && _released.Contains(key);

    public bool IsDown(MouseButton button) => !BlockMouse && _mouseDown.Contains(button);
    public bool WasPressed(MouseButton button) => !BlockMouse && _mousePressed.Contains(button);
    public bool WasReleased(MouseButton button) => !BlockMouse && _mouseReleased.Contains(button);

    // ---------------------------------------------------------------- gamepads (all connected pads combined)

    public bool GamepadConnected => _context?.Gamepads.Any(g => g.IsConnected) ?? false;

    public bool IsDown(GamepadButton button) => !BlockKeyboard && Pad(button, _padDown);
    public bool WasPressed(GamepadButton button) => !BlockKeyboard && Pad(button, _padDown) && !Pad(button, _padWasDown);
    public bool WasReleased(GamepadButton button) => !BlockKeyboard && !Pad(button, _padDown) && Pad(button, _padWasDown);

    static bool Pad(GamepadButton b, bool[] state) => (int)b is >= 0 and < GamepadButtonCount && state[(int)b];

    /// <summary>Left stick, x right and y up, in -1..1 with a small dead zone.</summary>
    public Vector2 LeftStick => BlockKeyboard ? Vector2.Zero : RawLeftStick;
    public Vector2 RightStick => BlockKeyboard ? Vector2.Zero : RawRightStick;
    /// <summary>Trigger pressure, 0..1.</summary>
    public float LeftTrigger => BlockKeyboard ? 0f : RawLeftTrigger;
    public float RightTrigger => BlockKeyboard ? 0f : RawRightTrigger;

    internal Vector2 RawLeftStick { get; private set; }
    internal Vector2 RawRightStick { get; private set; }
    internal float RawLeftTrigger { get; private set; }
    internal float RawRightTrigger { get; private set; }

    // Unblocked reads, for actions (which apply blocking per device) and for rebinding.
    internal bool KeyDownRaw(Key k) => _down.Contains(k);
    internal bool KeyPressedRaw(Key k) => _pressed.Contains(k);
    internal bool MouseDownRaw(MouseButton b) => _mouseDown.Contains(b);
    internal bool MousePressedRaw(MouseButton b) => _mousePressed.Contains(b);
    internal bool PadDownRaw(GamepadButton b) => Pad(b, _padDown);
    internal bool PadPressedRaw(GamepadButton b) => Pad(b, _padDown) && !Pad(b, _padWasDown);
    internal float ScrollRaw => _scrollDelta;
    internal Vector2 MouseDeltaRaw => _mouseDelta;

    void PollGamepads()
    {
        Array.Copy(_padDown, _padWasDown, GamepadButtonCount);
        Array.Clear(_padDown);
        Vector2 left = default, right = default;
        float lt = 0, rt = 0;
        if (_context is null)
        {
            Array.Copy(_simPad, _padDown, GamepadButtonCount);
            (left, right, lt, rt) = (Deadzone(_simLeft), Deadzone(_simRight), _simLT, _simRT);
        }
        foreach (var pad in _context?.Gamepads ?? [])
        {
            if (!pad.IsConnected) continue;
            foreach (var b in pad.Buttons)
                if (b.Pressed && (int)b.Name is >= 0 and < GamepadButtonCount) _padDown[(int)b.Name] = true;
            // GLFW reports y down; Ephir uses y up like the rest of the world space.
            if (pad.Thumbsticks.Count > 0) left = Strongest(left, Deadzone(new Vector2(pad.Thumbsticks[0].X, -pad.Thumbsticks[0].Y)));
            if (pad.Thumbsticks.Count > 1) right = Strongest(right, Deadzone(new Vector2(pad.Thumbsticks[1].X, -pad.Thumbsticks[1].Y)));
            // Triggers rest at -1 on some drivers and 0 on others.
            if (pad.Triggers.Count > 0) lt = MathF.Max(lt, Trigger(pad.Triggers[0].Position));
            if (pad.Triggers.Count > 1) rt = MathF.Max(rt, Trigger(pad.Triggers[1].Position));
        }
        RawLeftStick = left;
        RawRightStick = right;
        RawLeftTrigger = lt;
        RawRightTrigger = rt;
    }

    static Vector2 Strongest(Vector2 a, Vector2 b) => b.LengthSquared() > a.LengthSquared() ? b : a;
    static float Trigger(float p) => Math.Clamp(p < -0.01f ? (p + 1f) / 2f : p, 0f, 1f);

    static Vector2 Deadzone(Vector2 v)
    {
        float len = v.Length();
        if (len < StickDeadzone) return Vector2.Zero;
        float scaled = MathF.Min(1f, (len - StickDeadzone) / (1f - StickDeadzone));
        return v / len * scaled;
    }

    /// <summary>
    /// The control the player pressed this frame, as a binding path such as <c>Key/Space</c> or <c>Gamepad/A</c>,
    /// for "press a key" rebinding screens. Ignores blocking. Null when nothing was pressed.
    /// </summary>
    public string? ListenForControl()
    {
        foreach (var k in _pressed) if (k != Key.Unknown) return $"Key/{k}";
        foreach (var b in _mousePressed) if (b != MouseButton.Unknown) return $"Mouse/{b}";
        for (int i = 0; i < GamepadButtonCount; i++)
            if (_padDown[i] && !_padWasDown[i]) return $"Gamepad/{(GamepadButton)i}";
        if (RawLeftTrigger > 0.5f) return "Gamepad/LeftTrigger";
        if (RawRightTrigger > 0.5f) return "Gamepad/RightTrigger";
        if (RawLeftStick.Length() > 0.6f) return "Gamepad/LeftStick";
        if (RawRightStick.Length() > 0.6f) return "Gamepad/RightStick";
        return null;
    }

    // ---------------------------------------------------------------- actions (shortcuts)

    /// <summary>The action called <paramref name="name"/>, e.g. <c>Input.Action("Jump").Pressed</c>.</summary>
    public InputAction Action(string name) => Actions[name];

    /// <summary>The value of a one-dimensional action, e.g. <c>Input.Axis("Zoom")</c>.</summary>
    public float Axis(string name) => Actions[name].Value;

    /// <summary>The value of a two-dimensional action, e.g. <c>Input.Axis2D("Move")</c> (x right, y up/forward).</summary>
    public Vector2 Axis2D(string name) => Actions[name].Vector;

    // ---------------------------------------------------------------- frame

    internal void BeginFrame()
    {
        _typed.Clear();
        _pressed.Clear();
        _released.Clear();
        _mousePressed.Clear();
        _mouseReleased.Clear();
        _scrollDelta = 0;
        _mouseAtFrameStart = MousePosition;
    }

    internal void EndFrame()
    {
        _typedText = _typed.ToString(); // characters that arrived during this frame's events
        _mouseDelta = MousePosition - _mouseAtFrameStart;
        PollGamepads();
        Actions.Update();
    }

    public void Dispose() => _context?.Dispose();
}
