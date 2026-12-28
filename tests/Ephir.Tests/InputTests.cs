using System.Numerics;
using Ephir.Platform;
using Xunit;

namespace Ephir.Tests;

public class InputTests
{
    static void Frame(Input input, Action? simulate = null)
    {
        input.BeginFrame();
        simulate?.Invoke();
        input.EndFrame();
    }

    [Fact]
    public void Button_action_reports_pressed_once_then_down_then_released()
    {
        var input = new Input();
        input.Actions.Add("Jump", InputActionType.Button, "Key/Space", "Gamepad/A");
        var jump = input.Action("Jump");

        Frame(input, () => input.SimulateKey(Key.Space, true));
        Assert.True(jump.Pressed);
        Assert.True(jump.Down);

        Frame(input);
        Assert.False(jump.Pressed);
        Assert.True(jump.Down);

        Frame(input, () => input.SimulateKey(Key.Space, false));
        Assert.True(jump.Released);
        Assert.False(jump.Down);

        Frame(input, () => input.SimulateGamepad(GamepadButton.A, true));
        Assert.True(jump.Pressed);
    }

    [Fact]
    public void Four_key_vector_is_normalized_and_the_stick_is_analog()
    {
        var input = new Input();
        input.Actions.AddDefaults();

        Frame(input, () => { input.SimulateKey(Key.W, true); input.SimulateKey(Key.D, true); });
        var move = input.Axis2D("Move");
        Assert.Equal(1f, move.Length(), 3);
        Assert.True(move.X > 0 && move.Y > 0);

        Frame(input, () => { input.SimulateKey(Key.W, false); input.SimulateKey(Key.D, false); input.SimulateSticks(new Vector2(-0.5f, 0)); });
        move = input.Axis2D("Move");
        Assert.True(move.X < -0.3f && move.X > -0.5f, $"half a stick (minus the dead zone) walks slower: {move}");
        Assert.Equal(0f, move.Y);

        Frame(input, () => input.SimulateSticks(new Vector2(0.05f, 0.05f)));
        Assert.Equal(Vector2.Zero, input.Axis2D("Move")); // dead zone
    }

    [Fact]
    public void Axis_from_two_keys_and_the_wheel()
    {
        var input = new Input();
        input.Actions.Add("Turn", InputActionType.Axis, "Key/A,Key/D", "Gamepad/LeftStickX");
        input.Actions.Add("Zoom", InputActionType.Axis, "Mouse/Wheel");

        Frame(input, () => { input.SimulateKey(Key.A, true); input.SimulateScroll(2); });
        Assert.Equal(-1f, input.Axis("Turn"));
        Assert.Equal(2f, input.Axis("Zoom"));

        Frame(input);
        Assert.Equal(0f, input.Axis("Zoom")); // the wheel only counts on the frame it turned
    }

    [Fact]
    public void Blocking_silences_actions_but_peek_still_sees_them()
    {
        var input = new Input();
        input.Actions.Add("Fire", InputActionType.Button, "Mouse/Left");
        input.BlockMouse = true;
        Frame(input, () => input.SimulateMouse(MouseButton.Left, true));
        Assert.False(input.Action("Fire").Down);
        Assert.Equal(1f, input.Actions.Peek(input.Action("Fire")).X);
        Assert.True(input.BlockMouse);
    }

    [Fact]
    public void Actions_round_trip_through_json_and_bad_bindings_are_reported()
    {
        var input = new Input();
        input.Actions.AddDefaults();
        input.Actions.Add("Throttle", InputActionType.Axis, "Gamepad/RightTrigger", "Key/Nope");

        var copy = new Input();
        copy.Actions.Load(input.Actions.ToJson());
        Assert.Equal(input.Actions.ToJson(), copy.Actions.ToJson());
        Assert.Equal(7, copy.Actions.All.Count);
        Assert.False(copy.Actions.IsValidBinding("Key/Nope", InputActionType.Axis));
        Assert.True(copy.Actions.IsValidBinding("Key/W,Key/S,Key/A,Key/D", InputActionType.Vector2));
        Assert.False(copy.Actions.IsValidBinding("Key/W,Key/S,Key/A", InputActionType.Vector2));

        Frame(copy, () => copy.SimulateSticks(default, rightTrigger: 0.75f));
        Assert.Equal(0.75f, copy.Axis("Throttle"));
    }

    [Fact]
    public void Unknown_actions_read_as_idle_and_listening_reports_the_control()
    {
        var input = new Input();
        Frame(input, () => input.SimulateKey(Key.G, true));
        Assert.False(input.Action("Nothing").Down);
        Assert.Equal("Key/G", input.ListenForControl());

        Frame(input, () => input.SimulateGamepad(GamepadButton.Start, true));
        Assert.Equal("Gamepad/Start", input.ListenForControl());
        Frame(input);
        Assert.Null(input.ListenForControl());
    }

    [Fact]
    public void Sandbox_input_file_is_valid()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "../../../../../samples/Ephir.Sandbox/Assets/Input.json");
        var input = new Input();
        input.Actions.Load(File.ReadAllText(path));
        foreach (var a in input.Actions.All)
        foreach (var b in a.Bindings)
            Assert.True(input.Actions.IsValidBinding(b, a.Type), $"{a.Name}: {b}");
        Assert.True(input.Actions.Contains("Move"));
    }
}
