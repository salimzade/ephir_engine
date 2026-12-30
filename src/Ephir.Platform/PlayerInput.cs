using System.Numerics;

namespace Ephir.Platform;

/// <summary>
/// The game's actions as one local player gives them, for several players on one screen:
/// <c>Input.Player(1).Axis2D("Move")</c>. Bindings are shared; each player has their own devices. At first player 0 has the
/// first gamepad and the keyboard and mouse, player 1 the second gamepad, and so on.
/// </summary>
public sealed class PlayerInput
{
    readonly Input _input;
    readonly Dictionary<InputAction, InputAction> _states = [];

    internal PlayerInput(Input input, int index)
    {
        (_input, Index, GamepadIndex, UsesKeyboard) = (input, index, index, index == 0);
        View = new InputView(input, this);
    }

    internal InputView View { get; }
    public int Index { get; }

    /// <summary>The gamepad slot this player holds; -1 for none.</summary>
    public int GamepadIndex { get; set; }

    /// <summary>Whether the keyboard and mouse are this player's.</summary>
    public bool UsesKeyboard { get; set; }

    /// <summary>The player's gamepad, or null when their slot is empty.</summary>
    public Gamepad? Gamepad =>
        GamepadIndex >= 0 && GamepadIndex < _input.Gamepads.Count && _input.Gamepads[GamepadIndex] is { IsConnected: true } pad ? pad : null;

    /// <summary>The player's own state of an action, e.g. <c>Action("Jump").Pressed</c>.</summary>
    public InputAction Action(string name)
    {
        var shared = _input.Actions[name];
        if (_states.TryGetValue(shared, out var state)) return state;
        state = new InputAction(shared);
        if (_input.Actions.All.Contains(shared))
        {
            _states[shared] = state;
            state.Update(View);
        }
        return state;
    }

    public float Axis(string name) => Action(name).Value;
    public Vector2 Axis2D(string name) => Action(name).Vector;

    /// <summary>Vibrates this player's gamepad, if they have one (see <see cref="Platform.Gamepad.Vibrate"/>).</summary>
    public void Vibrate(float low, float high, float seconds = 0.2f) => Gamepad?.Vibrate(low, high, seconds);

    internal void Update()
    {
        // Actions from a file that was reloaded since are gone.
        foreach (var gone in _states.Keys.Where(a => !_input.Actions.All.Contains(a)).ToList()) _states.Remove(gone);
        // Every action, so a press is seen even by code that asks for the action the first time.
        foreach (var shared in _input.Actions.All)
        {
            if (!_states.TryGetValue(shared, out var state)) _states[shared] = state = new InputAction(shared);
            state.Update(View);
        }
    }
}

/// <summary>The devices an action reads: all of them together, or one player's.</summary>
internal sealed class InputView(Input input, PlayerInput? player)
{
    static readonly Gamepad None = new(new Input(), -1);

    bool Keyboard => !input.BlockKeyboard && player is not { UsesKeyboard: false };
    bool Mouse => !input.BlockMouse && player is not { UsesKeyboard: false };
    Gamepad? Pad => player is null ? null : player.Gamepad ?? None;

    public bool Key(Key k) => Keyboard && input.KeyDownRaw(k);
    public bool MouseButton(MouseButton b) => Mouse && input.MouseDownRaw(b);
    public float Scroll => Mouse ? input.ScrollRaw : 0f;
    public Vector2 MouseDelta => Mouse ? input.MouseDeltaRaw : default;
    public bool Button(GamepadButton b) => !input.BlockKeyboard && (Pad is { } pad ? pad.DownRaw(b) : input.PadDownRaw(b));
    public Vector2 LeftStick => input.BlockKeyboard ? default : Pad is { } pad ? pad.RawLeftStick : input.RawLeftStick;
    public Vector2 RightStick => input.BlockKeyboard ? default : Pad is { } pad ? pad.RawRightStick : input.RawRightStick;
    public float LeftTrigger => input.BlockKeyboard ? 0f : Pad is { } pad ? pad.RawLeftTrigger : input.RawLeftTrigger;
    public float RightTrigger => input.BlockKeyboard ? 0f : Pad is { } pad ? pad.RawRightTrigger : input.RawRightTrigger;
}
