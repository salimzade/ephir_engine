using System.Numerics;

namespace Ephir.Platform;

/// <summary>The family a gamepad belongs to, which decides what its buttons are called and look like.</summary>
public enum GamepadStyle { Xbox, PlayStation, Nintendo }

/// <summary>
/// One gamepad slot (<c>Input.Gamepads[0]</c> is the first). A slot keeps its pad until it's unplugged, and a pad that comes
/// back takes the lowest free slot. Reads idle while nothing is connected. For actions per player see <see cref="PlayerInput"/>.
/// </summary>
public sealed class Gamepad
{
    internal const int ButtonCount = 15;
    const float StickDeadzone = 0.15f;

    readonly Input _input;
    readonly bool[] _down = new bool[ButtonCount], _wasDown = new bool[ButtonCount];
    float _low, _high, _rumbleLeft;
    IRumble? _rumble;

    internal Gamepad(Input input, int index) => (_input, Index) = (input, index);

    /// <summary>The slot's number, from 0.</summary>
    public int Index { get; }
    public bool IsConnected { get; private set; }
    /// <summary>The pad's name as the system reports it, or "" when nothing is connected.</summary>
    public string Name { get; private set; } = "";
    public GamepadStyle Style { get; private set; }
    /// <summary>The device number of the windowing library, or -1.</summary>
    internal int Device { get; private set; } = -1;

    public bool IsDown(GamepadButton button) => !_input.BlockKeyboard && DownRaw(button);
    public bool WasPressed(GamepadButton button) => !_input.BlockKeyboard && PressedRaw(button);
    public bool WasReleased(GamepadButton button) => !_input.BlockKeyboard && !DownRaw(button) && WasDownRaw(button);

    /// <summary>Any button went down this frame: "press a button to join".</summary>
    public bool AnyPressed
    {
        get
        {
            for (int i = 0; i < ButtonCount; i++) if (WasPressed((GamepadButton)i)) return true;
            return false;
        }
    }

    /// <summary>Left stick, x right and y up, in -1..1 with a small dead zone.</summary>
    public Vector2 LeftStick => _input.BlockKeyboard ? default : RawLeftStick;
    public Vector2 RightStick => _input.BlockKeyboard ? default : RawRightStick;
    /// <summary>Trigger pressure, 0..1.</summary>
    public float LeftTrigger => _input.BlockKeyboard ? 0f : RawLeftTrigger;
    public float RightTrigger => _input.BlockKeyboard ? 0f : RawRightTrigger;

    internal Vector2 RawLeftStick, RawRightStick;
    internal float RawLeftTrigger, RawRightTrigger;

    static bool Has(GamepadButton b) => (int)b is >= 0 and < ButtonCount;
    internal bool DownRaw(GamepadButton b) => Has(b) && _down[(int)b];
    internal bool WasDownRaw(GamepadButton b) => Has(b) && _wasDown[(int)b];
    internal bool PressedRaw(GamepadButton b) => DownRaw(b) && !WasDownRaw(b);

    /// <summary>The player touched this pad this frame.</summary>
    internal bool Used
    {
        get
        {
            for (int i = 0; i < ButtonCount; i++) if (PressedRaw((GamepadButton)i)) return true;
            return RawLeftStick.Length() > 0.3f || RawRightStick.Length() > 0.3f || RawLeftTrigger > 0.3f || RawRightTrigger > 0.3f;
        }
    }

    // ---------------------------------------------------------------- vibration

    /// <summary>Whether the pad can vibrate here. Xbox-compatible pads on Windows; pads with force feedback on Linux.</summary>
    public bool CanVibrate => _rumble is not null;

    /// <summary>
    /// Vibrates for a while: <paramref name="low"/> is the heavy motor (hits, explosions), <paramref name="high"/> the light
    /// one (clicks, engines), both 0..1. A new call replaces the one before. Does nothing on pads that can't vibrate.
    /// </summary>
    public void Vibrate(float low, float high, float seconds = 0.2f)
    {
        _rumbleLeft = seconds > 0 ? seconds : 0;
        (_low, _high) = _rumbleLeft > 0 ? (Math.Clamp(low, 0f, 1f), Math.Clamp(high, 0f, 1f)) : (0, 0);
        _rumble?.Set(_low, _high);
    }

    public void StopVibration() => Vibrate(0, 0, 0);

    /// <summary>The strength of the two motors right now.</summary>
    public (float Low, float High) Vibration => (_low, _high);

    internal void UpdateVibration(float seconds)
    {
        if (_rumbleLeft <= 0) return;
        _rumbleLeft -= seconds;
        if (_rumbleLeft <= 0) StopVibration();
    }

    // ---------------------------------------------------------------- state

    internal void Connect(int device, string name, IRumble? rumble)
    {
        (Device, Name, IsConnected, _rumble) = (device, name, true, rumble);
        Style = StyleOf(name);
    }

    internal void Disconnect()
    {
        _rumble?.Dispose();
        _rumble = null;
        (Device, Name, IsConnected) = (-1, "", false);
        _low = _high = _rumbleLeft = 0;
    }

    internal void Set(ReadOnlySpan<bool> buttons, Vector2 left, Vector2 right, float leftTrigger, float rightTrigger)
    {
        _down.CopyTo(_wasDown, 0);
        Array.Clear(_down);
        buttons.CopyTo(_down);
        (RawLeftStick, RawRightStick) = (Deadzone(left), Deadzone(right));
        (RawLeftTrigger, RawRightTrigger) = (Math.Clamp(leftTrigger, 0f, 1f), Math.Clamp(rightTrigger, 0f, 1f));
    }

    static Vector2 Deadzone(Vector2 v)
    {
        float len = v.Length();
        if (len < StickDeadzone) return Vector2.Zero;
        return v / len * MathF.Min(1f, (len - StickDeadzone) / (1f - StickDeadzone));
    }

    internal static GamepadStyle StyleOf(string name)
    {
        bool Has(params string[] parts) => parts.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));
        if (Has("PlayStation", "PS3", "PS4", "PS5", "DualShock", "DualSense", "Sony")) return GamepadStyle.PlayStation;
        if (Has("Nintendo", "Switch", "Joy-Con", "JoyCon")) return GamepadStyle.Nintendo;
        return GamepadStyle.Xbox;
    }
}
