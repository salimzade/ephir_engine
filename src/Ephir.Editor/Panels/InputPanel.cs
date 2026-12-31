using System.Numerics;
using Ephir.Editor.Ui;
using Ephir.Platform;
using ImGuiNET;

namespace Ephir.Editor.Panels;

/// <summary>
/// The Input panel: the game's named actions (Assets/Input.json), their bindings, "press a key" recording
/// and a live preview of each action's value.
/// </summary>
sealed class InputPanel
{
    static readonly string[] TypeNames = ["Button", "Axis", "Vector2"];
    static readonly string[] AxisParts = ["negative", "positive"];
    static readonly string[] VectorParts = ["up", "down", "left", "right"];

    readonly Input _input;
    readonly Toasts _toasts;
    bool _dirty;
    string _newName = "";

    // "Press a key" recording: which binding, how many controls it needs, and what was pressed so far.
    int _listenAction = -1, _listenBinding = -1, _listenParts;
    readonly List<string> _listened = [];

    public InputPanel(Input input, Toasts toasts)
    {
        _input = input;
        _toasts = toasts;
    }

    InputActionSet Actions => _input.Actions;
    static string FilePath => Assets.Path(InputActionSet.DefaultFile);

    public void DrawPanel()
    {
        W.Wrapped(File.Exists(FilePath) ? $"Saved in Assets/{InputActionSet.DefaultFile}" :
            $"Default actions. Change anything to save them to Assets/{InputActionSet.DefaultFile}.",
            Theme.TextMuted, ImGui.GetContentRegionAvail().X, Theme.Small);
        W.Spacing(10);

        DrawAddRow();
        W.Spacing(12);

        var all = Actions.All;
        int remove = -1;
        for (int i = 0; i < all.Count; i++)
        {
            ImGui.PushID(i);
            if (DrawAction(i, all[i])) remove = i;
            ImGui.PopID();
            W.Spacing(10);
        }
        if (remove >= 0)
        {
            Actions.Remove(all[remove].Name);
            StopListening();
            _dirty = true;
        }
        if (all.Count == 0) W.Text("No actions yet.", Theme.TextMuted, Theme.Regular);

        Listen();
        if (_dirty && !ImGui.IsAnyItemActive()) Save();
    }

    void DrawAddRow()
    {
        ImGui.SetNextItemWidth(MathF.Min(Theme.S(260), ImGui.GetContentRegionAvail().X * 0.5f));
        bool submit = ImGui.InputTextWithHint("##newaction", "New action name, e.g. Jump", ref _newName, 64, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        submit |= W.Pill("##addaction", "Add action", Icon.Plus);
        if (submit && _newName.Trim() is { Length: > 0 } name)
        {
            if (Actions.Contains(name)) _toasts.Push("Input", $"There is already an action called '{name}'.", ToastKind.Warning, 4);
            else
            {
                Actions.Add(name, InputActionType.Button);
                _newName = "";
                _dirty = true;
            }
        }
        ImGui.SameLine();
        if (W.Pill("##defaults", "Add common actions", primary: false))
        {
            // Move, Look, Jump, Fire, Interact, Pause; actions that already exist keep their bindings.
            var keep = Actions.All.Select(a => (a.Name, a.Type, Bindings: a.Bindings.ToArray())).ToList();
            Actions.AddDefaults();
            foreach (var (n, t, b) in keep) Actions.Add(n, t, b);
            _dirty = true;
        }
    }

    /// <summary>Draws one action card. Returns true when the user deleted it.</summary>
    bool DrawAction(int index, InputAction action)
    {
        bool delete = false;
        W.BeginCard("##action", padding: 14);

        // Header: name, type, live value, delete.
        var name = action.Name;
        ImGui.SetNextItemWidth(Theme.S(200));
        ImGui.PushFont(Theme.Medium);
        if (ImGui.InputText("##name", ref name, 64) && name.Trim().Length > 0 &&
            (string.Equals(name.Trim(), action.Name, StringComparison.OrdinalIgnoreCase) || !Actions.Contains(name.Trim())))
        {
            Actions.Rename(action, name.Trim());
            _dirty = true;
        }
        ImGui.PopFont();
        if (ImGui.IsItemHovered()) W.Tooltip($"Scripts use this name: Input.{CodeFor(action)}");

        ImGui.SameLine(0, Theme.S(12));
        int type = (int)action.Type;
        if (W.Segmented("##type", TypeNames, ref type))
        {
            Actions.ChangeType(action, (InputActionType)type);
            _dirty = true;
        }

        ImGui.SameLine(0, Theme.S(16));
        DrawPreview(action);

        ImGui.SameLine(ImGui.GetContentRegionAvail().X + ImGui.GetCursorPosX() - Theme.S(28));
        if (W.IconButton("##delete", Icon.Trash, "Delete action")) delete = true;

        W.Spacing(6);
        W.Text(CodeFor(action), Theme.TextMuted, Theme.Small);
        W.Spacing(8);

        // Bindings.
        var bindings = action.Bindings.ToList();
        int removeAt = -1;
        bool changed = false;
        for (int b = 0; b < bindings.Count; b++)
        {
            ImGui.PushID(b);
            var text = bindings[b];
            bool valid = Actions.IsValidBinding(text, action.Type);
            bool listening = _listenAction == index && _listenBinding == b;

            ImGui.SetNextItemWidth(MathF.Min(Theme.S(340), MathF.Max(Theme.S(120), ImGui.GetContentRegionAvail().X - Theme.S(90))));
            if (!valid) ImGui.PushStyleColor(ImGuiCol.Text, Theme.Danger);
            var shown = listening ? ListenPrompt(action.Type) : text;
            if (ImGui.InputText("##binding", ref shown, 128, listening ? ImGuiInputTextFlags.ReadOnly : ImGuiInputTextFlags.None) && !listening)
            {
                bindings[b] = shown;
                changed = true;
            }
            if (!valid) ImGui.PopStyleColor();
            if (!valid && ImGui.IsItemHovered()) W.Tooltip("Ephir doesn't understand this binding. Examples: Key/Space, Mouse/Left, Gamepad/A, Gamepad/LeftStick, Key/A,Key/D");

            ImGui.SameLine();
            if (W.IconButton("##listen", Icon.Keyboard, listening ? "Cancel (Esc)" : "Record: press the key or button", active: listening))
            {
                if (listening) StopListening();
                else StartListening(index, b, PartsFor(action.Type, text));
            }
            ImGui.SameLine();
            if (W.IconButton("##remove", Icon.Close, "Remove binding")) removeAt = b;
            ImGui.SameLine(0, Theme.S(10));
            W.Text(Describe(text), Theme.TextMuted, Theme.Small);
            ImGui.PopID();
        }
        if (removeAt >= 0)
        {
            bindings.RemoveAt(removeAt);
            changed = true;
            StopListening();
        }

        // Keys changed in the game's own options win over the ones above, which would be puzzling without a note.
        if (action.PlayerBindings is { } own)
        {
            W.Text($"Changed by the player: {(own.Count == 0 ? "off" : string.Join("  |  ", own))}", Theme.Accent, Theme.Small);
            ImGui.SameLine(0, Theme.S(10));
            if (W.Pill("##resetplayer", "Reset", primary: false)) Actions.ResetPlayerBindings(action);
            W.Spacing(4);
        }

        // Add binding: single control, or a composite from keys for axes and vectors.
        if (W.Pill("##addbinding", "Binding", Icon.Plus, primary: false))
        {
            bindings.Add("");
            changed = true;
            StartListening(index, bindings.Count - 1, 1);
        }
        if (action.Type != InputActionType.Button)
        {
            ImGui.SameLine();
            var label = action.Type == InputActionType.Axis ? "Two keys (− / +)" : "Four keys (up/down/left/right)";
            if (W.Pill("##addcomposite", label, Icon.Plus, primary: false))
            {
                bindings.Add("");
                changed = true;
                StartListening(index, bindings.Count - 1, action.Type == InputActionType.Axis ? 2 : 4);
            }
        }

        if (changed)
        {
            Actions.Rebind(action, bindings);
            _dirty = true;
        }
        W.EndCard();
        return delete;
    }

    static string CodeFor(InputAction a) => a.Type switch
    {
        InputActionType.Button => $"Action(\"{a.Name}\").Pressed",
        InputActionType.Axis => $"Axis(\"{a.Name}\")",
        _ => $"Axis2D(\"{a.Name}\")",
    };

    static int PartsFor(InputActionType type, string current) =>
        current.Split(',').Length is var n && n is 2 or 4 ? n : 1;

    void DrawPreview(InputAction action)
    {
        var v = Actions.Peek(action);
        var dl = ImGui.GetWindowDrawList();
        float h = Theme.S(24);
        var p = ImGui.GetCursorScreenPos();
        uint bg = ImGui.GetColorU32(Theme.Raised), border = ImGui.GetColorU32(Theme.Border), on = ImGui.GetColorU32(Theme.Accent);
        switch (action.Type)
        {
            case InputActionType.Button:
            {
                var size = new Vector2(h, h);
                ImGui.Dummy(size);
                var c = p + size / 2;
                dl.AddCircleFilled(c, h * 0.32f, MathF.Abs(v.X) >= 0.5f ? on : bg);
                dl.AddCircle(c, h * 0.32f, border);
                break;
            }
            case InputActionType.Axis:
            {
                var size = new Vector2(Theme.S(120), h);
                ImGui.Dummy(size);
                var mid = p + new Vector2(size.X / 2, h / 2);
                float half = size.X / 2 - Theme.S(2), barH = Theme.S(6);
                dl.AddRectFilled(mid - new Vector2(half, barH / 2), mid + new Vector2(half, barH / 2), bg, barH / 2);
                float x = Math.Clamp(v.X, -1, 1) * half;
                if (x != 0) dl.AddRectFilled(mid + new Vector2(MathF.Min(0, x), -barH / 2), mid + new Vector2(MathF.Max(0, x), barH / 2), on, barH / 2);
                dl.AddLine(mid - new Vector2(0, h / 2 - Theme.S(4)), mid + new Vector2(0, h / 2 - Theme.S(4)), border);
                break;
            }
            default:
            {
                var size = new Vector2(h, h);
                ImGui.Dummy(size);
                var c = p + size / 2;
                float r = h / 2 - 1;
                dl.AddCircleFilled(c, r, bg);
                dl.AddCircle(c, r, border);
                dl.AddCircleFilled(c + new Vector2(v.X, -v.Y) * (r - Theme.S(3)), Theme.S(3.5f), v == Vector2.Zero ? border : on);
                break;
            }
        }
        if (ImGui.IsItemHovered()) W.Tooltip(action.Type == InputActionType.Vector2 ? $"({v.X:0.00}, {v.Y:0.00})" : $"{v.X:0.00}");
    }

    // ---------------------------------------------------------------- recording

    void StartListening(int action, int binding, int parts)
    {
        _listenAction = action;
        _listenBinding = binding;
        _listenParts = parts;
        _listened.Clear();
    }

    void StopListening()
    {
        // A binding added for recording and never filled is dropped.
        if (_listenAction >= 0 && _listenAction < Actions.All.Count)
        {
            var a = Actions.All[_listenAction];
            var list = a.Bindings.ToList();
            if (_listenBinding < list.Count && list[_listenBinding].Length == 0)
            {
                list.RemoveAt(_listenBinding);
                Actions.Rebind(a, list);
            }
        }
        _listenAction = _listenBinding = -1;
        _listened.Clear();
    }

    string ListenPrompt(InputActionType type)
    {
        if (_listenParts == 1) return "Press a key, mouse button or gamepad control…";
        var names = _listenParts == 2 ? AxisParts : VectorParts;
        return $"Press the key for {names[_listened.Count]} ({_listened.Count + 1}/{_listenParts})…";
    }

    void Listen()
    {
        if (_listenAction < 0) return;
        if (_listenAction >= Actions.All.Count) { StopListening(); return; }
        if (_input.ListenForControl() is not { } control) return;
        if (control == "Key/Escape")
        {
            StopListening();
            return;
        }
        // Clicking the page's own buttons shouldn't record the mouse; only accept mouse buttons over empty space.
        if (control.StartsWith("Mouse/") && ImGui.IsAnyItemHovered()) return;
        _listened.Add(control);
        if (_listened.Count < _listenParts) return;

        var action = Actions.All[_listenAction];
        var list = action.Bindings.ToList();
        var binding = string.Join(",", _listened);
        if (_listenBinding < list.Count) list[_listenBinding] = binding;
        else list.Add(binding);
        Actions.Rebind(action, list);
        _listenAction = _listenBinding = -1;
        _listened.Clear();
        _dirty = true;
    }

    // ---------------------------------------------------------------- helpers

    static string Describe(string binding)
    {
        var parts = binding.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length == 2) return $"{Short(parts[0])} − / {Short(parts[1])} +";
        if (parts.Length == 4) return string.Join(" ", parts.Select(Short));
        return binding switch
        {
            "Gamepad/LeftStick" => "left stick",
            "Gamepad/RightStick" => "right stick",
            "Gamepad/DPad" => "d-pad",
            "Mouse/Delta" => "mouse movement",
            "Mouse/Wheel" => "mouse wheel",
            _ => "",
        };
    }

    static string Short(string path) => path[(path.IndexOf('/') + 1)..];

    void Save()
    {
        _dirty = false;
        try
        {
            SafeFile.WriteAllText(FilePath, Actions.ToJson());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _toasts.Push("Input", $"Couldn't save {InputActionSet.DefaultFile}: {e.Message}", ToastKind.Error, 8);
        }
    }
}
