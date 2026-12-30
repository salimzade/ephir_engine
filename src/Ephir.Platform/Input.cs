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
    /// <summary>How many gamepads can be told apart.</summary>
    public const int MaxGamepads = 8;

    readonly IInputContext? _context;
    readonly HashSet<Key> _down = [], _pressed = [], _released = [];
    readonly HashSet<MouseButton> _mouseDown = [], _mousePressed = [], _mouseReleased = [];
    readonly Gamepad[] _pads;
    readonly List<PlayerInput> _players = [];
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
        _pads = Enumerable.Range(0, MaxGamepads).Select(i => new Gamepad(this, i)).ToArray();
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
    internal Input()
    {
        Actions = new InputActionSet(this);
        _pads = Enumerable.Range(0, MaxGamepads).Select(i => new Gamepad(this, i)).ToArray();
    }

    // Simulated devices for tests.
    sealed class SimulatedPad
    {
        public readonly bool[] Buttons = new bool[Gamepad.ButtonCount];
        public Vector2 Left, Right;
        public float LT, RT;
    }

    readonly Dictionary<int, SimulatedPad> _simulated = [];

    SimulatedPad Simulated(int slot, string name = "Xbox Controller")
    {
        if (_simulated.TryGetValue(slot, out var pad)) return pad;
        _pads[slot].Connect(slot, name, null);
        return _simulated[slot] = new SimulatedPad();
    }

    internal void SimulateConnect(int slot, string name) => Simulated(slot, name);
    internal void SimulateDisconnect(int slot)
    {
        _simulated.Remove(slot);
        _pads[slot].Disconnect();
    }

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
    internal void SimulateGamepad(GamepadButton button, bool down, int slot = 0) => Simulated(slot).Buttons[(int)button] = down;

    internal void SimulateSticks(Vector2 left, Vector2 right = default, float leftTrigger = 0, float rightTrigger = 0, int slot = 0)
    {
        var pad = Simulated(slot);
        (pad.Left, pad.Right, pad.LT, pad.RT) = (left, right, leftTrigger, rightTrigger);
    }

    // ---------------------------------------------------------------- keyboard and mouse

    /// <summary>Characters typed this frame, with the keyboard layout and Shift applied (for text fields).</summary>
    public string TypedText => BlockKeyboard ? "" : _typedText;

    public bool IsDown(Key key) => !BlockKeyboard && _down.Contains(key);
    public bool WasPressed(Key key) => !BlockKeyboard && _pressed.Contains(key);
    public bool WasReleased(Key key) => !BlockKeyboard && _released.Contains(key);

    public bool IsDown(MouseButton button) => !BlockMouse && _mouseDown.Contains(button);
    public bool WasPressed(MouseButton button) => !BlockMouse && _mousePressed.Contains(button);
    public bool WasReleased(MouseButton button) => !BlockMouse && _mouseReleased.Contains(button);

    // ---------------------------------------------------------------- gamepads

    /// <summary>The gamepad slots, connected or not. The members below combine all of them, as single-player games want.</summary>
    public IReadOnlyList<Gamepad> Gamepads => _pads;

    /// <summary>The actions as one local player gives them, with that player's own devices (see <see cref="PlayerInput"/>).</summary>
    public PlayerInput Player(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        while (_players.Count <= index) _players.Add(new PlayerInput(this, _players.Count));
        return _players[index];
    }

    /// <summary>The gamepad was touched more recently than the keyboard and mouse: show its buttons in hints.</summary>
    public bool UsingGamepad { get; private set; }

    /// <summary>The gamepad used last, or the first connected one.</summary>
    public Gamepad? LastGamepad => _lastPad is { IsConnected: true } ? _lastPad : _pads.FirstOrDefault(p => p.IsConnected);
    Gamepad? _lastPad;

    public bool GamepadConnected => _pads.Any(p => p.IsConnected);

    public bool IsDown(GamepadButton button) => !BlockKeyboard && PadDownRaw(button);
    public bool WasPressed(GamepadButton button) => !BlockKeyboard && PadPressedRaw(button);
    public bool WasReleased(GamepadButton button) => !BlockKeyboard && !PadDownRaw(button) && _pads.Any(p => p.WasDownRaw(button));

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
    internal bool PadDownRaw(GamepadButton b)
    {
        foreach (var p in _pads) if (p.DownRaw(b)) return true;
        return false;
    }
    internal bool PadPressedRaw(GamepadButton b)
    {
        foreach (var p in _pads) if (p.WasDownRaw(b)) return false;
        return PadDownRaw(b);
    }
    internal float ScrollRaw => _scrollDelta;
    internal Vector2 MouseDeltaRaw => _mouseDelta;

    void PollGamepads()
    {
        if (_context is null)
        {
            foreach (var pad in _pads)
                if (_simulated.TryGetValue(pad.Index, out var sim)) pad.Set(sim.Buttons, sim.Left, sim.Right, sim.LT, sim.RT);
                else pad.Set([], default, default, 0, 0);
        }
        else
        {
            var devices = _context.Gamepads.Where(g => g.IsConnected).ToArray();
            foreach (var pad in _pads)
                if (pad.IsConnected && devices.All(d => d.Index != pad.Device))
                {
                    Log.Info($"Gamepad {pad.Index + 1} disconnected: {pad.Name}");
                    pad.Disconnect();
                }
            foreach (var device in devices)
                if (_pads.All(p => p.Device != device.Index) && _pads.FirstOrDefault(p => !p.IsConnected) is { } free)
                {
                    free.Connect(device.Index, device.Name, OpenRumble(device.Index, devices));
                    Log.Info($"Gamepad {free.Index + 1} connected: {free.Name}");
                }

            Span<bool> buttons = stackalloc bool[Gamepad.ButtonCount];
            foreach (var pad in _pads)
            {
                buttons.Clear();
                if (devices.FirstOrDefault(d => d.Index == pad.Device) is not { } device)
                {
                    pad.Set(buttons, default, default, 0, 0);
                    continue;
                }
                foreach (var b in device.Buttons)
                    if ((int)b.Name is >= 0 and < Gamepad.ButtonCount) buttons[(int)b.Name] = b.Pressed;
                // GLFW reports y down; Ephir uses y up like the rest of the world space. Its triggers go from -1 to 1.
                Vector2 Stick(int i) => device.Thumbsticks.Count > i ? new Vector2(device.Thumbsticks[i].X, -device.Thumbsticks[i].Y) : default;
                float Trigger(int i) => device.Triggers.Count > i ? (device.Triggers[i].Position + 1f) / 2f : 0f;
                pad.Set(buttons, Stick(0), Stick(1), Trigger(0), Trigger(1));
            }
        }

        // All pads together: the strongest wins.
        Vector2 left = default, right = default;
        float lt = 0, rt = 0;
        foreach (var pad in _pads)
        {
            left = Strongest(left, pad.RawLeftStick);
            right = Strongest(right, pad.RawRightStick);
            lt = MathF.Max(lt, pad.RawLeftTrigger);
            rt = MathF.Max(rt, pad.RawRightTrigger);
            if (pad.Used) (_lastPad, UsingGamepad) = (pad, true);
        }
        (RawLeftStick, RawRightStick, RawLeftTrigger, RawRightTrigger) = (left, right, lt, rt);
        if (_pressed.Count > 0 || _mousePressed.Count > 0 || !GamepadConnected) UsingGamepad = false;
    }

    static IRumble? OpenRumble(int device, IGamepad[] all)
    {
        var glfw = Silk.NET.GLFW.GlfwProvider.GLFW.Value;
        var guid = glfw.GetJoystickGUID(device) ?? "";
        // Windows numbers all XInput pads together, whatever kind they are.
        static string Family(string g) => g.StartsWith("78696e707574", StringComparison.OrdinalIgnoreCase) ? "xinput" : g;
        int twin = all.Count(g => g.Index < device && Family(glfw.GetJoystickGUID(g.Index) ?? "") == Family(guid));
        return Rumble.Open(guid, twin);
    }

    static Vector2 Strongest(Vector2 a, Vector2 b) => b.LengthSquared() > a.LengthSquared() ? b : a;

    /// <summary>
    /// The control the player pressed this frame, as a binding path such as <c>Key/Space</c> or <c>Gamepad/A</c>,
    /// for "press a key" rebinding screens. Ignores blocking. Null when nothing was pressed.
    /// </summary>
    public string? ListenForControl()
    {
        foreach (var k in _pressed) if (k != Key.Unknown) return $"Key/{k}";
        foreach (var b in _mousePressed) if (b != MouseButton.Unknown) return $"Mouse/{b}";
        for (int i = 0; i < Gamepad.ButtonCount; i++)
            if (PadPressedRaw((GamepadButton)i)) return $"Gamepad/{(GamepadButton)i}";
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
        float elapsed = _frame.IsRunning ? (float)_frame.Elapsed.TotalSeconds : 0f;
        _frame.Restart();
        foreach (var pad in _pads) pad.UpdateVibration(elapsed);
        Actions.Update();
        foreach (var player in _players) player.Update();
    }

    readonly System.Diagnostics.Stopwatch _frame = new(); // real time: vibration ends in a paused game too

    public void Dispose()
    {
        foreach (var pad in _pads) pad.Disconnect(); // stops the motors
        _context?.Dispose();
    }
}
