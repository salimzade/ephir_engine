using System.Numerics;
using Ephir.Platform;
using Xunit;

namespace Ephir.Tests;

[Collection("ComponentTypes")] // one test changes Settings.Folder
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
    public void One_key_of_a_direction_can_be_rebound()
    {
        var input = new Input();
        input.Actions.AddDefaults();
        var move = input.Action("Move");
        Assert.Equal(["Key/W", "Key/S", "Key/A", "Key/D"], input.Actions.Parts(move));

        Assert.True(input.Actions.ReplacePart(move, 0, "Key/Z"));
        Frame(input, () => input.SimulateKey(Key.Z, true));
        Assert.Equal(Vector2.UnitY, move.Vector);
        Frame(input, () => { input.SimulateKey(Key.Z, false); input.SimulateKey(Key.W, true); });
        Assert.Equal(Vector2.Zero, move.Vector);
        Assert.Contains("Key/Up,Key/Down,Key/Left,Key/Right", move.ActiveBindings); // the arrows still work

        // Picking a key of the same set swaps the two, so no direction is lost.
        Assert.True(input.Actions.ReplacePart(move, 2, "Key/D"));
        Assert.Equal(["Key/Z", "Key/S", "Key/D", "Key/A"], input.Actions.Parts(move));

        Assert.False(input.Actions.ReplacePart(move, 4, "Key/P"));
        Assert.False(input.Actions.ReplacePart(move, 0, "Gamepad/A")); // no set of buttons on the gamepad
        Assert.False(input.Actions.ReplacePart(input.Action("Jump"), 0, "Key/P"));
        input.Actions.ResetPlayerBindings(move);
        Assert.Equal("Key/W", input.Actions.Parts(move)[0]);
    }

    [Fact]
    public void Players_have_their_own_gamepads()
    {
        var input = new Input();
        input.Actions.AddDefaults();
        var (one, two) = (input.Player(0), input.Player(1));

        Frame(input, () => { input.SimulateGamepad(GamepadButton.A, true, slot: 1); input.SimulateSticks(new Vector2(1, 0), slot: 0); });
        Assert.False(one.Action("Jump").Down);
        Assert.True(two.Action("Jump").Pressed);
        Assert.Equal(Vector2.UnitX, one.Axis2D("Move"));
        Assert.Equal(Vector2.Zero, two.Axis2D("Move"));
        Assert.True(input.Action("Jump").Pressed); // everyone together
        Assert.True(input.Gamepads[1].WasPressed(GamepadButton.A) && !input.Gamepads[0].AnyPressed);

        // The keyboard is player one's until the game says otherwise.
        Frame(input, () => input.SimulateKey(Key.Space, true));
        Assert.True(one.Action("Jump").Pressed);
        Assert.False(two.Action("Jump").Pressed);
        Assert.True(two.Action("Jump").Down);
        (one.UsesKeyboard, two.UsesKeyboard, two.GamepadIndex) = (false, true, -1);
        Frame(input);
        Assert.True(one.Action("Jump").Released);
        Assert.True(two.Action("Jump").Down);
        Assert.Null(two.Gamepad);

        input.BlockKeyboard = true;
        Frame(input);
        Assert.False(two.Action("Jump").Down);
    }

    [Fact]
    public void A_players_action_follows_rebinding_and_reloading()
    {
        var input = new Input();
        input.Actions.AddDefaults();
        var player = input.Player(0);
        var jump = player.Action("Jump");
        input.Actions.ReplaceControl(input.Action("Jump"), "Key/J");
        Assert.Contains("Key/J", jump.ActiveBindings);
        Frame(input, () => input.SimulateKey(Key.J, true));
        Assert.True(jump.Pressed);

        input.Actions.Load(input.Actions.ToJson());
        Frame(input);
        Assert.True(player.Action("Jump").Down);
    }

    [Fact]
    public void Two_pads_do_not_hide_each_others_presses_and_slots_are_reused()
    {
        var input = new Input();
        Frame(input, () => input.SimulateGamepad(GamepadButton.A, true, slot: 0));
        Assert.True(input.WasPressed(GamepadButton.A) && input.UsingGamepad);
        Frame(input, () => input.SimulateGamepad(GamepadButton.B, true, slot: 1));
        Assert.True(input.IsDown(GamepadButton.A) && input.WasPressed(GamepadButton.B));
        Assert.Same(input.Gamepads[1], input.LastGamepad);
        Frame(input, () => input.SimulateDisconnect(1));
        Assert.False(input.Gamepads[1].IsConnected);
        Assert.True(input.WasReleased(GamepadButton.B));
        Assert.Same(input.Gamepads[0], input.LastGamepad);
        Frame(input, () => input.SimulateKey(Key.W, true));
        Assert.False(input.UsingGamepad);
    }

    sealed class FakeMotors : IRumble
    {
        public (float, float) Now;
        public void Set(float low, float high) => Now = (low, high);
        public void Dispose() => Now = default;
    }

    [Fact]
    public void Vibration_stops_by_itself()
    {
        var pad = new Input().Gamepads[0];
        var motors = new FakeMotors();
        pad.Connect(0, "Xbox Controller", motors);
        pad.Vibrate(0.5f, 2f, 0.3f);
        Assert.Equal((0.5f, 1f), motors.Now);
        pad.UpdateVibration(0.2f);
        Assert.Equal((0.5f, 1f), motors.Now);
        pad.UpdateVibration(0.2f);
        Assert.Equal((0f, 0f), motors.Now);
    }

    [Fact]
    public void Linux_finds_the_event_device_of_a_pad()
    {
        // An Xbox 360 pad's identifier: bus 3, vendor 045e, product 028e, version 0110.
        var ids = Rumble.Ids("030000005e0400008e02000010010000");
        Assert.Equal((3, 0x45e, 0x28e, 0x110), ids);
        Assert.Equal(48, System.Runtime.InteropServices.Marshal.SizeOf<EvdevRumble.Effect>());
        Assert.Equal(24, System.Runtime.InteropServices.Marshal.SizeOf<EvdevRumble.InputEvent>());

        var root = Directory.CreateTempSubdirectory("ephir-pads").FullName;
        try
        {
            void Device(string name, string vendor, string ff)
            {
                var id = Directory.CreateDirectory(Path.Combine(root, name, "device", "id")).FullName;
                foreach (var (file, value) in new[] { ("bustype", "0003"), ("vendor", vendor), ("product", "028e"), ("version", "0110") })
                    File.WriteAllText(Path.Combine(id, file), value + "\n");
                var caps = Directory.CreateDirectory(Path.Combine(root, name, "device", "capabilities")).FullName;
                File.WriteAllText(Path.Combine(caps, "ff"), ff + "\n");
            }
            Device("event3", "046d", "0");
            Device("event5", "045e", "0"); // a part without motors
            Device("event7", "045e", "107030000 0");
            Device("event8", "045e", "107030000 0");
            Assert.Equal("event7", EvdevRumble.FindDevice(root, ids!.Value, 0));
            Assert.Equal("event8", EvdevRumble.FindDevice(root, ids.Value, 1));
            Assert.Null(EvdevRumble.FindDevice(root, ids.Value, 2));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("Gamepad/A", "Xbox Controller", "A")]
    [InlineData("Gamepad/A", "Sony DualSense", "Cross")]
    [InlineData("Gamepad/A", "Nintendo Switch Pro Controller", "B")]
    [InlineData("Gamepad/LeftTrigger", "PS4 Controller", "L2")]
    [InlineData("Gamepad/DPadUp", "", "D-pad Up")]
    [InlineData("Gamepad/LeftStick", "", "Left Stick")]
    [InlineData("Key/W,Key/S", "", "W/S")]
    [InlineData("Key/Number1", "", "1")]
    [InlineData("Key/LeftBracket", "", "[")]
    [InlineData("Key/LeftShift", "", "Left Shift")]
    [InlineData("Mouse/Left", "", "Mouse Left")]
    public void Controls_have_names_for_the_players_own_pad(string binding, string pad, string expected) =>
        Assert.Equal(expected, ControlNames.Of(binding, Gamepad.StyleOf(pad)));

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
    public void Player_bindings_win_but_stay_out_of_the_games_file()
    {
        var input = new Input();
        input.Actions.Add("Jump", InputActionType.Button, "Key/Space", "Gamepad/A");
        var file = input.Actions.ToJson();
        int changes = 0;
        input.Actions.PlayerBindingsChanged += () => changes++;

        input.Actions.ReplaceControl(input.Action("Jump"), "Key/J");
        Assert.Equal(["Key/J", "Gamepad/A"], input.Action("Jump").ActiveBindings);
        Assert.Equal(1, changes);
        Assert.Equal(file, input.Actions.ToJson());

        input.Actions.Load(file); // Input.json reloaded
        Frame(input, () => input.SimulateKey(Key.Space, true));
        Assert.False(input.Action("Jump").Down);
        Frame(input, () => input.SimulateKey(Key.J, true));
        Assert.True(input.Action("Jump").Pressed);

        input.Actions.ReplaceControl(input.Action("Jump"), "Key/Space"); // back to the original: nothing to store
        Assert.Empty(input.Actions.PlayerBindings);
        input.Actions.ReplaceControl(input.Action("Jump"), "Gamepad/B");
        input.Actions.ResetPlayerBindings();
        Assert.Equal(["Key/Space", "Gamepad/A"], input.Action("Jump").ActiveBindings);
        Assert.Empty(input.Actions.PlayerBindings);
    }

    [Fact]
    public void Nonsense_player_bindings_fall_back_and_conflicts_are_found()
    {
        var input = new Input();
        input.Actions.AddDefaults();
        input.Actions.LoadPlayerBindings(new Dictionary<string, string[]> { ["Jump"] = ["Key/Nope"], ["Gone"] = ["Key/G"], ["Fire"] = [] });
        Assert.Equal(["Key/Space", "Gamepad/A"], input.Action("Jump").ActiveBindings);
        Assert.Empty(input.Action("Fire").ActiveBindings); // turned off on purpose

        var jump = input.Action("Jump");
        Assert.Equal("Move", input.Actions.FindByControl("Key/W", jump)?.Name); // part of WASD
        Assert.Null(input.Actions.FindByControl("Key/Space", jump));
        Assert.Null(input.Actions.FindByControl("Key/J"));
    }

    [Fact]
    public void Player_bindings_survive_a_restart_through_settings()
    {
        var before = Ephir.Scenes.Saving.Settings.Folder;
        var dir = Path.Combine(Path.GetTempPath(), $"ephir-keys-{Guid.NewGuid():N}");
        try
        {
            Ephir.Scenes.Saving.Settings.Folder = dir;
            Ephir.Scenes.Saving.Settings.Set("inputBindings", new Dictionary<string, string[]> { ["Jump"] = ["Key/J", "Gamepad/A"] });
            Ephir.Scenes.Saving.Settings.Flush();
            Ephir.Scenes.Saving.Settings.Reload();
            var input = new Input();
            input.Actions.AddDefaults();
            input.Actions.LoadPlayerBindings(Ephir.Scenes.Saving.Settings.Get<Dictionary<string, string[]>>("inputBindings"));
            Assert.Equal(["Key/J", "Gamepad/A"], input.Action("Jump").ActiveBindings);
        }
        finally
        {
            Ephir.Scenes.Saving.Settings.Folder = before;
            Directory.Delete(dir, true);
        }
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
