using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ephir.Platform;

public enum InputActionType
{
    /// <summary>On or off: Down, Pressed, Released. Analog controls count as down past half way.</summary>
    Button,
    /// <summary>One number in -1..1 (triggers 0..1, mouse wheel unbounded): zoom, throttle.</summary>
    Axis,
    /// <summary>A direction with x right and y up/forward: movement, aiming.</summary>
    Vector2,
}

/// <summary>
/// A named input such as "Jump" or "Move", bound to one or more controls. Bindings are paths:
/// <list type="bullet">
/// <item><c>Key/Space</c>, <c>Mouse/Left</c>, <c>Gamepad/A</c> — buttons</item>
/// <item><c>Gamepad/LeftTrigger</c>, <c>Gamepad/LeftStickX</c>, <c>Gamepad/LeftStickUp</c>, <c>Mouse/Wheel</c> — analog</item>
/// <item><c>Gamepad/LeftStick</c>, <c>Gamepad/RightStick</c>, <c>Gamepad/DPad</c>, <c>Mouse/Delta</c> — two-dimensional</item>
/// <item><c>Key/A,Key/D</c> — an axis from two buttons (negative, positive)</item>
/// <item><c>Key/W,Key/S,Key/A,Key/D</c> — a direction from four buttons (up, down, left, right)</item>
/// </list>
/// </summary>
public sealed class InputAction
{
    readonly List<string> _bindings = [];
    internal readonly List<Func<Vector2>> Sources = [];
    bool _wasDown;

    internal InputAction(string name, InputActionType type)
    {
        Name = name;
        Type = type;
    }

    public string Name { get; internal set; }
    public InputActionType Type { get; internal set; }

    /// <summary>The game's own bindings, as in <c>Assets/Input.json</c>.</summary>
    public IReadOnlyList<string> Bindings => _bindings;

    /// <summary>The player's replacement for <see cref="Bindings"/>, or null when they kept the game's.</summary>
    public IReadOnlyList<string>? PlayerBindings { get; private set; }

    /// <summary>The bindings in effect: the player's if there are any, else the game's.</summary>
    public IReadOnlyList<string> ActiveBindings => PlayerBindings ?? _bindings;

    /// <summary>Held (for buttons), or moved past half way (for analog actions).</summary>
    public bool Down { get; private set; }
    /// <summary>True on the frame <see cref="Down"/> became true.</summary>
    public bool Pressed { get; private set; }
    /// <summary>True on the frame <see cref="Down"/> became false.</summary>
    public bool Released { get; private set; }
    /// <summary>Buttons: 0..1. Axes: -1..1. Vectors: the length.</summary>
    public float Value { get; private set; }
    /// <summary>Vectors: the direction (length up to 1). Axes: (value, 0).</summary>
    public Vector2 Vector { get; private set; }

    internal void SetBindings(IEnumerable<string> bindings, Func<string, InputActionType, Func<Vector2>?> parse)
    {
        _bindings.Clear();
        _bindings.AddRange(Clean(bindings));
        Refresh(parse);
    }

    /// <summary>Uses <paramref name="bindings"/> instead of the game's; null goes back to the game's.</summary>
    internal void SetPlayerBindings(IEnumerable<string>? bindings, Func<string, InputActionType, Func<Vector2>?> parse)
    {
        PlayerBindings = bindings is null ? null : Clean(bindings);
        Refresh(parse);
    }

    static List<string> Clean(IEnumerable<string> bindings) =>
        bindings.Where(b => !string.IsNullOrWhiteSpace(b)).Select(b => b.Trim()).ToList();

    void Refresh(Func<string, InputActionType, Func<Vector2>?> parse)
    {
        AddSources(ActiveBindings, parse);
        // Saved player bindings that no longer make sense must not leave the action dead.
        if (Sources.Count > 0 || PlayerBindings is not { Count: > 0 }) return;
        PlayerBindings = null;
        AddSources(_bindings, parse);
    }

    void AddSources(IReadOnlyList<string> bindings, Func<string, InputActionType, Func<Vector2>?> parse)
    {
        Sources.Clear();
        foreach (var path in bindings)
        {
            if (parse(path, Type) is { } source) Sources.Add(source);
            else Log.Warn($"Input: action '{Name}' has an unknown binding '{path}'.");
        }
    }

    /// <summary>The combined value of all bindings right now: x only for buttons and axes.</summary>
    internal Vector2 Sample()
    {
        // The strongest binding wins, so a keyboard and a gamepad can both drive the same action.
        Vector2 best = default;
        foreach (var source in Sources)
        {
            var v = source();
            if (v.LengthSquared() > best.LengthSquared()) best = v;
        }
        if (Type == InputActionType.Vector2 && best.LengthSquared() > 1f) best = Vector2.Normalize(best);
        return Type == InputActionType.Vector2 ? best : new Vector2(best.X, 0);
    }

    internal void Update()
    {
        var best = Sample();
        Vector = best;
        Value = Type switch
        {
            InputActionType.Button => MathF.Min(1f, MathF.Abs(best.X)),
            InputActionType.Axis => best.X,
            _ => best.Length(),
        };
        Down = MathF.Abs(Value) >= 0.5f;
        Pressed = Down && !_wasDown;
        Released = !Down && _wasDown;
        _wasDown = Down;
    }

    internal void Clear()
    {
        Down = Pressed = Released = _wasDown = false;
        Value = 0;
        Vector = default;
    }

    public override string ToString() => $"{Name} ({Type}): {string.Join(" | ", ActiveBindings)}";
}

/// <summary>The game's input actions, usually loaded from <c>Assets/Input.json</c> (and reloaded when it changes).</summary>
public sealed class InputActionSet
{
    readonly Input _input;
    readonly List<InputAction> _actions = [];
    readonly HashSet<string> _warned = [];
    readonly Dictionary<string, string[]> _player = new(StringComparer.OrdinalIgnoreCase);
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>Where a game's actions live, relative to the assets folder.</summary>
    public const string DefaultFile = "Input.json";

    internal InputActionSet(Input input) => _input = input;

    /// <summary>Common actions for a new game: Move, Look, Jump, Fire, Interact and Pause, for keyboard, mouse and gamepad.</summary>
    public void AddDefaults()
    {
        Add("Move", InputActionType.Vector2, "Key/W,Key/S,Key/A,Key/D", "Key/Up,Key/Down,Key/Left,Key/Right", "Gamepad/LeftStick", "Gamepad/DPad");
        Add("Look", InputActionType.Vector2, "Mouse/Delta", "Gamepad/RightStick");
        Add("Jump", InputActionType.Button, "Key/Space", "Gamepad/A");
        Add("Fire", InputActionType.Button, "Mouse/Left", "Gamepad/RightTrigger");
        Add("Interact", InputActionType.Button, "Key/F", "Gamepad/X");
        Add("Pause", InputActionType.Button, "Key/Escape", "Gamepad/Start");
    }

    public IReadOnlyList<InputAction> All => _actions;

    /// <summary>The action called <paramref name="name"/>. Unknown names log a warning once and read as idle.</summary>
    public InputAction this[string name]
    {
        get
        {
            foreach (var a in _actions)
                if (string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) return a;
            if (_warned.Add(name))
                Log.Warn($"Input: no action called '{name}'. Add it in the editor's Input panel or in Assets/Input.json.");
            return new InputAction(name, InputActionType.Button);
        }
    }

    public bool Contains(string name) => _actions.Any(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds an action (or replaces the one with the same name).</summary>
    public InputAction Add(string name, InputActionType type, params string[] bindings)
    {
        _actions.RemoveAll(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
        var action = new InputAction(name, type);
        action.SetBindings(bindings, Parse);
        if (_player.TryGetValue(name, out var own)) action.SetPlayerBindings(own, Parse);
        _actions.Add(action);
        _warned.Remove(name);
        return action;
    }

    public void Remove(string name) => _actions.RemoveAll(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Changes the game's own bindings of an action, which go into Input.json (the editor does this).
    /// For a player's choice of keys use <see cref="ReplaceControl"/> or <see cref="SetPlayerBindings"/>.
    /// </summary>
    public void Rebind(InputAction action, IEnumerable<string> bindings) => action.SetBindings(bindings.ToList(), Parse);

    public void ChangeType(InputAction action, InputActionType type)
    {
        action.Type = type;
        action.SetBindings(action.Bindings.ToList(), Parse);
        action.Clear();
    }

    public void Rename(InputAction action, string name)
    {
        bool moved = _player.Remove(action.Name, out var own);
        if (moved) _player[name] = own!;
        action.Name = name;
        if (moved) PlayerBindingsChanged?.Invoke();
    }

    // ---------------------------------------------------------------- player bindings

    /// <summary>
    /// What the player changed: action name → bindings. Kept apart from the game's bindings, never written to
    /// Input.json, and applied again when that file reloads. A <c>SceneGame</c> stores them in the player's settings.
    /// </summary>
    public IReadOnlyDictionary<string, string[]> PlayerBindings => _player;

    /// <summary>The player's bindings changed (not raised by <see cref="LoadPlayerBindings"/>).</summary>
    public event Action? PlayerBindingsChanged;

    /// <summary>Replaces all of the player's bindings with saved ones (null: none).</summary>
    public void LoadPlayerBindings(IReadOnlyDictionary<string, string[]>? saved)
    {
        _player.Clear();
        foreach (var (name, bindings) in saved ?? new Dictionary<string, string[]>())
            if (bindings is not null) _player[name] = bindings;
        foreach (var a in _actions) a.SetPlayerBindings(_player.GetValueOrDefault(a.Name), Parse);
    }

    /// <summary>The player's bindings for an action, instead of the game's. An empty list turns the action off.</summary>
    public void SetPlayerBindings(InputAction action, IEnumerable<string> bindings)
    {
        action.SetPlayerBindings(bindings, Parse);
        if (action.PlayerBindings is { } own && !own.SequenceEqual(action.Bindings)) _player[action.Name] = own.ToArray();
        else
        {
            action.SetPlayerBindings(null, Parse); // the same as the game's: nothing to remember
            _player.Remove(action.Name);
        }
        PlayerBindingsChanged?.Invoke();
    }

    /// <summary>
    /// The player picked <paramref name="control"/> (see <see cref="Input.ListenForControl"/>) for an action. It takes
    /// the place of the action's first single control on the same side: keyboard and mouse, or gamepad.
    /// </summary>
    public void ReplaceControl(InputAction action, string control)
    {
        var list = action.ActiveBindings.ToList();
        int at = list.FindIndex(b => !b.Contains(',') && IsGamepad(b) == IsGamepad(control));
        if (at >= 0) list[at] = control;
        else list.Add(control);
        SetPlayerBindings(action, list.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Goes back to the game's bindings, for one action or (null) all of them.</summary>
    public void ResetPlayerBindings(InputAction? action = null)
    {
        if (action is null) _player.Clear();
        else _player.Remove(action.Name);
        foreach (var a in _actions)
            if (action is null || a == action) a.SetPlayerBindings(null, Parse);
        PlayerBindingsChanged?.Invoke();
    }

    /// <summary>An action other than <paramref name="except"/> that uses a control, also as part of a set such as WASD.</summary>
    public InputAction? FindByControl(string control, InputAction? except = null) =>
        _actions.FirstOrDefault(a => a != except && a.ActiveBindings.Any(b =>
            b.Split(',', StringSplitOptions.TrimEntries).Contains(control, StringComparer.OrdinalIgnoreCase)));

    /// <summary>True for gamepad bindings, false for keyboard and mouse.</summary>
    public static bool IsGamepad(string binding) => binding.TrimStart().StartsWith("Gamepad/", StringComparison.OrdinalIgnoreCase);

    internal void Update()
    {
        foreach (var a in _actions) a.Update();
    }

    /// <summary>
    /// The action's value right now even while the game's input is blocked, for tools such as the editor's Input panel.
    /// Buttons and axes use x.
    /// </summary>
    public Vector2 Peek(InputAction action)
    {
        var (mouse, keyboard) = (_input.BlockMouse, _input.BlockKeyboard);
        _input.BlockMouse = _input.BlockKeyboard = false;
        try { return action.Sample(); }
        finally { (_input.BlockMouse, _input.BlockKeyboard) = (mouse, keyboard); }
    }

    // ---------------------------------------------------------------- files

    /// <summary>Replaces all actions with the ones in <paramref name="json"/>.</summary>
    public void Load(string json)
    {
        var root = JsonNode.Parse(json)?.AsObject() ?? throw new InvalidDataException("The input file is empty.");
        _actions.Clear();
        _warned.Clear();
        foreach (var node in (root["actions"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var name = node["name"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(name)) continue;
            var type = Enum.TryParse<InputActionType>(node["type"]?.GetValue<string>(), true, out var t) ? t : InputActionType.Button;
            var bindings = (node["bindings"] as JsonArray ?? []).Select(b => b?.GetValue<string>() ?? "").ToArray();
            Add(name, type, bindings);
        }
    }

    public string ToJson()
    {
        var actions = new JsonArray();
        foreach (var a in _actions)
            actions.Add(new JsonObject
            {
                ["name"] = a.Name,
                ["type"] = a.Type.ToString(),
                ["bindings"] = new JsonArray(a.Bindings.Select(b => (JsonNode)b).ToArray()),
            });
        return new JsonObject { ["ephirInput"] = 1, ["actions"] = actions }.ToJsonString(Indented);
    }

    // ---------------------------------------------------------------- binding paths

    /// <summary>True when <paramref name="path"/> is a binding Ephir understands for an action of <paramref name="type"/>.</summary>
    public bool IsValidBinding(string path, InputActionType type) => Parse(path, type) is not null;

    Func<Vector2>? Parse(string path, InputActionType type)
    {
        var parts = path.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2)
        {
            // Axis from two buttons: negative, positive.
            if (Scalar(parts[0]) is not { } neg || Scalar(parts[1]) is not { } pos) return null;
            return () => new Vector2(pos() - neg(), 0);
        }
        if (parts.Length == 4)
        {
            // Direction from four buttons: up, down, left, right.
            var s = parts.Select(Scalar).ToArray();
            if (s.Any(x => x is null)) return null;
            return () => new Vector2(s[3]!() - s[2]!(), s[0]!() - s[1]!());
        }
        if (parts.Length != 1) return null;
        if (Planar(parts[0]) is { } planar)
            return type == InputActionType.Vector2 ? planar : () => new Vector2(planar().Length(), 0);
        if (Scalar(parts[0]) is { } scalar) return () => new Vector2(scalar(), 0);
        return null;
    }

    /// <summary>A control with one value: buttons 0/1, triggers 0..1, stick axes -1..1, wheel steps.</summary>
    Func<float>? Scalar(string path)
    {
        var (device, control) = Split(path);
        var i = _input;
        switch (device)
        {
            case "key" when Enum.TryParse<Key>(control, true, out var k) && k != Key.Unknown:
                return () => !i.BlockKeyboard && i.KeyDownRaw(k) ? 1f : 0f;
            case "mouse":
                switch (control)
                {
                    case "wheel": return () => i.BlockMouse ? 0f : i.ScrollRaw;
                    case "wheelup": return () => !i.BlockMouse && i.ScrollRaw > 0 ? 1f : 0f;
                    case "wheeldown": return () => !i.BlockMouse && i.ScrollRaw < 0 ? 1f : 0f;
                }
                if (Enum.TryParse<MouseButton>(control, true, out var mb) && mb != MouseButton.Unknown)
                    return () => !i.BlockMouse && i.MouseDownRaw(mb) ? 1f : 0f;
                return null;
            case "gamepad":
            {
                Func<float>? pad = control switch
                {
                    "lefttrigger" => () => i.RawLeftTrigger,
                    "righttrigger" => () => i.RawRightTrigger,
                    "leftstickx" => () => i.RawLeftStick.X,
                    "leftsticky" => () => i.RawLeftStick.Y,
                    "rightstickx" => () => i.RawRightStick.X,
                    "rightsticky" => () => i.RawRightStick.Y,
                    "leftstickup" => () => MathF.Max(0, i.RawLeftStick.Y),
                    "leftstickdown" => () => MathF.Max(0, -i.RawLeftStick.Y),
                    "leftstickleft" => () => MathF.Max(0, -i.RawLeftStick.X),
                    "leftstickright" => () => MathF.Max(0, i.RawLeftStick.X),
                    "rightstickup" => () => MathF.Max(0, i.RawRightStick.Y),
                    "rightstickdown" => () => MathF.Max(0, -i.RawRightStick.Y),
                    "rightstickleft" => () => MathF.Max(0, -i.RawRightStick.X),
                    "rightstickright" => () => MathF.Max(0, i.RawRightStick.X),
                    _ => null,
                };
                if (pad is null && Enum.TryParse<GamepadButton>(control, true, out var gb) && gb != GamepadButton.Unknown)
                    pad = () => i.PadDownRaw(gb) ? 1f : 0f;
                if (pad is null) return null;
                return () => i.BlockKeyboard ? 0f : pad();
            }
        }
        return null;
    }

    /// <summary>A control with two values: sticks, the d-pad, mouse movement.</summary>
    Func<Vector2>? Planar(string path)
    {
        var (device, control) = Split(path);
        var i = _input;
        return (device, control) switch
        {
            ("gamepad", "leftstick") => () => i.BlockKeyboard ? default : i.RawLeftStick,
            ("gamepad", "rightstick") => () => i.BlockKeyboard ? default : i.RawRightStick,
            ("gamepad", "dpad") => () => i.BlockKeyboard ? default : new Vector2(
                (i.PadDownRaw(GamepadButton.DPadRight) ? 1 : 0) - (i.PadDownRaw(GamepadButton.DPadLeft) ? 1 : 0),
                (i.PadDownRaw(GamepadButton.DPadUp) ? 1 : 0) - (i.PadDownRaw(GamepadButton.DPadDown) ? 1 : 0)),
            ("mouse", "delta") => () => i.BlockMouse ? default : new Vector2(i.MouseDeltaRaw.X, -i.MouseDeltaRaw.Y),
            _ => null,
        };
    }

    static (string Device, string Control) Split(string path)
    {
        int slash = path.IndexOf('/');
        return slash < 0 ? ("", "") : (path[..slash].Trim().ToLowerInvariant(), path[(slash + 1)..].Trim().ToLowerInvariant());
    }
}
