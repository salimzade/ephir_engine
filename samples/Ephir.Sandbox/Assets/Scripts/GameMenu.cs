using Ephir;
using Ephir.Platform;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Saving;
using Ephir.Scenes.Ui;

namespace Ephir.Sandbox;

/// <summary>
/// Main menu, pause menu (Esc / gamepad Start), options and the HUD block counter. Lives on the UI canvas entity;
/// the screens are its children, and buttons are found by name. Continue / Save Game / Load Game use the save slot,
/// and the options (volumes, zoom, name, controls) are kept in the player's settings.
/// </summary>
[ComponentMenu("Town/Game Menu")]
public sealed class GameMenu : Component
{
    public Entity? MainMenu;
    public Entity? PauseMenu;
    public Entity? Options;
    [Tooltip("The screen where the player picks their own keys.")]
    public Entity? Controls;
    public Entity? Hud;
    [Tooltip("The hero's floating name, renamed from the options screen.")]
    public Entity? NameTag;
    [Tooltip("Start on the main menu. Off: straight into the game (handy while editing).")]
    public bool ShowMainMenuOnStart = true;
    [Tooltip("A text shown for a moment on top of everything (\"Game saved\").")]
    public Entity? Notice;

    enum Screen { Main, Playing, Paused, Options, Controls }

    Screen _screen;
    Screen _optionsReturn;
    bool _resumeNextFrame;
    UiCanvas? _canvas;
    UiText? _counter;
    int _shownBlocks = -1;
    bool _played;
    float _noticeTime;
    /// <summary>Actions on the controls screen; each has an "&lt;action&gt; Key" and an "&lt;action&gt; Pad" button.</summary>
    static readonly string[] Rebindable = ["Jump", "Build", "Demolish", "TurnLeft", "TurnRight", "CameraStyle"];

    /// <summary>The buttons for the keys of Move, in the order of its binding (up, down, left, right).</summary>
    static readonly string[] MoveParts = ["Move Up", "Move Down", "Move Left", "Move Right"];

    int _listeningPart = -1; // which key of Move
    bool _hintForGamepad;
    string? _listening; // the action waiting for a new control
    bool _listeningForPad, _listenNextFrame, _wakeCanvas;
    static bool _skipTitle; // a new game reloads the town: go straight into it

    protected override void Start()
    {
        _canvas = GetComponent<UiCanvas>();
        _counter = Hud is null ? null : Named(Hud, "Count")?.GetComponent<UiText>();

        OnClick("Continue", Continue);
        OnClick("New Game", NewGame);
        OnClick("Resume", () => Show(Screen.Playing));
        OnClick("Save Game", WriteSave);
        OnClick("Load Game", Continue);
        OnClick("Main Options", () => OpenOptions(Screen.Main));
        OnClick("Pause Options", () => OpenOptions(Screen.Paused));
        OnClick("Main Menu", () => Show(Screen.Main));
        OnClick("Back", () => Show(_optionsReturn));
        OnClick("Quit", Quit);
        OnClick("Open Controls", () => Show(Screen.Controls));
        OnClick("Controls Back", () => Show(Screen.Options));
        OnClick("Reset Controls", () =>
        {
            Input.Actions.ResetPlayerBindings();
            RefreshControls("");
        });
        foreach (var action in Rebindable)
        {
            OnClick(action + " Key", () => Listen(action, pad: false));
            OnClick(action + " Pad", () => Listen(action, pad: true));
        }
        for (int i = 0; i < MoveParts.Length; i++)
        {
            int part = i;
            OnClick(MoveParts[i], () => Listen("Move", pad: false, part));
        }

        ApplySettings();
        RefreshHudHint();
        if (Options is not null && Named(Options, "Zoom")?.GetComponent<UiSlider>() is { } zoom)
            zoom.ValueChanged += v =>
            {
                foreach (var c in Scene.FindComponents<CameraController>()) c.Zoom = v;
                Settings.Set("zoom", v);
            };
        BindVolume("Music Volume", "Music");
        BindVolume("Effects Volume", "Effects");
        if (Options is not null && Named(Options, "Name")?.GetComponent<UiInputField>() is { } name)
            name.Changed += text =>
            {
                if (NameTag?.GetComponent<TextRenderer>() is { } tag) tag.Text = text;
                Settings.Set("heroName", text);
            };
        if (Notice is not null) Notice.Active = false;

        _played = _skipTitle;
        Show(_skipTitle || !ShowMainMenuOnStart ? Screen.Playing : Screen.Main);
        _skipTitle = false;
    }

    protected override void Update(GameTime time)
    {
        if (_resumeNextFrame)
        {
            // A frame after closing the menu, so the click or gamepad A that closed it doesn't also build a block.
            _resumeNextFrame = false;
            SetGameplay(true);
        }

        if (_wakeCanvas)
        {
            // A frame after a key was picked, so picking Enter or A doesn't also press the focused button.
            _wakeCanvas = false;
            if (_canvas is not null) _canvas.Interactive = true;
        }

        if (_listening is not null) ListenForControl();
        else if (Input.Action("Pause").Pressed)
        {
            switch (_screen)
            {
                case Screen.Playing: Show(Screen.Paused); break;
                case Screen.Paused: Show(Screen.Playing); break;
                case Screen.Options: Show(_optionsReturn); break;
                case Screen.Controls: Show(Screen.Options); break;
            }
        }

        if (_hintForGamepad != Input.UsingGamepad) RefreshHudHint(); // the player switched devices

        if (Notice is not null && Notice.Active)
        {
            _noticeTime += time.UnscaledDeltaTime; // also counts in the (frozen) pause menu
            if (Notice.GetComponent<UiTransform>() is { } t) t.Opacity = Math.Clamp((2f - _noticeTime) / 0.5f, 0f, 1f);
            if (_noticeTime > 2f) Notice.Active = false;
        }

        if (_counter is not null)
        {
            int blocks = Scene.FindComponents<BlockStack>().Sum(b => b.Height);
            if (blocks != _shownBlocks)
            {
                if (_shownBlocks >= 0) Ephir.Scenes.Animation.Tween.Value(_counter, 34f, 26f, 0.3f, v => _counter.FontSize = v).WithEase(Ephir.Scenes.Animation.Ease.OutQuad);
                _shownBlocks = blocks;
                _counter.Text = $"Blocks: {blocks}";
            }
        }
    }

    void Show(Screen screen)
    {
        _screen = screen;
        SetActive(MainMenu, screen == Screen.Main);
        SetActive(PauseMenu, screen == Screen.Paused);
        SetActive(Options, screen == Screen.Options);
        SetActive(Controls, screen == Screen.Controls);
        SetActive(Hud, screen == Screen.Playing);
        if (screen == Screen.Controls) RefreshControls("");
        bool paused = screen is Screen.Paused || (screen is Screen.Options or Screen.Controls && _optionsReturn == Screen.Paused);
        if (Scene.Game is { } game)
        {
            game.TimeScale = paused ? 0f : 1f;
            game.Audio.Bus("Effects").Paused = paused; // the world goes quiet; music and menu clicks go on
        }
        // Continue and Load Game need a save to load.
        bool hasSave = Ephir.Scenes.Saving.SaveGame.Current?.Exists() == true;
        if (MainMenu is not null) SetActive(Named(MainMenu, "Continue"), hasSave);
        if (PauseMenu is not null && Named(PauseMenu, "Load Game")?.GetComponent<UiButton>() is { } load) load.Interactable = hasSave;
        _canvas?.Focus(null); // the new screen's first button gets focus

        if (screen == Screen.Playing)
        {
            _resumeNextFrame = true;
            _played = true;
        }
        else SetGameplay(false);
    }

    void Continue()
    {
        if (!Save.Load()) return;
        Show(Screen.Playing);
    }

    void NewGame()
    {
        Save.New();
        if (!_played)
        {
            Show(Screen.Playing); // the town on screen is still untouched
            return;
        }
        // Reload everything, the hero and this menu included, from the scene file.
        _skipTitle = true;
        SetActive(MainMenu, false);
        Game.Scenes.Change(Game.StartScene, keepPersistent: false);
    }

    void WriteSave()
    {
        Save.Write();
        ShowNotice("Game saved");
        Show(_screen); // refreshes Load Game
    }

    void ShowNotice(string text)
    {
        if (Notice is null) return;
        if (Notice.GetComponent<UiText>() is { } label) label.Text = text;
        Notice.Active = true;
        _noticeTime = 0;
    }

    /// <summary>Volumes, zoom and the hero's name as the player left them last time.</summary>
    void ApplySettings()
    {
        if (Scene.Audio is { } audio)
        {
            audio.Bus("Music").Volume = Settings.Get("musicVolume", audio.Bus("Music").Volume);
            audio.Bus("Effects").Volume = Settings.Get("effectsVolume", audio.Bus("Effects").Volume);
        }
        if (Settings.Has("zoom"))
            foreach (var c in Scene.FindComponents<CameraController>()) c.Zoom = Settings.Get("zoom", c.Zoom);
        if (Settings.Get("heroName", "") is { Length: > 0 } heroName && NameTag?.GetComponent<TextRenderer>() is { } tag) tag.Text = heroName;
    }

    void OpenOptions(Screen from)
    {
        _optionsReturn = from;
        if (Options is not null && Named(Options, "Zoom")?.GetComponent<UiSlider>() is { } zoom &&
            Scene.FindComponents<CameraController>().FirstOrDefault() is { } cam)
            zoom.Value = cam.Zoom;
        if (Options is not null && Named(Options, "Name")?.GetComponent<UiInputField>() is { } name &&
            NameTag?.GetComponent<TextRenderer>() is { } tag)
            name.Text = tag.Text;
        Show(Screen.Options);
    }

    // ---------------------------------------------------------------- controls

    /// <summary>Waits for the player to press the new control for an action.</summary>
    void Listen(string action, bool pad, int part = -1)
    {
        _listening = action;
        _listeningPart = part;
        _listeningForPad = pad;
        _listenNextFrame = true; // the press that chose the button isn't the answer
        if (_canvas is not null) _canvas.Interactive = false; // arrows and Enter are answers now, not menu keys
        RefreshControls(pad ? "Press a gamepad button (Esc to cancel)" : "Press a key or mouse button (Esc to cancel)");
    }

    void ListenForControl()
    {
        if (_listenNextFrame)
        {
            _listenNextFrame = false;
            return;
        }
        if (Input.ListenForControl() is not { } control) return;
        var action = Input.Action(_listening!);
        if (control == "Key/Escape")
        {
            StopListening("");
            return;
        }
        // Sticks are directions, and a key can't go in the gamepad column (or the other way round).
        if (control.EndsWith("Stick") || InputActionSet.IsGamepad(control) != _listeningForPad) return;
        if (Input.Actions.FindByControl(control, except: action) is { } other)
        {
            StopListening($"{NameOf(control)} is already used by {other.Name}");
            return;
        }
        // Both are saved in the player's settings.
        if (_listeningPart >= 0) Input.Actions.ReplacePart(action, _listeningPart, control);
        else Input.Actions.ReplaceControl(action, control);
        StopListening("");
    }

    void StopListening(string hint)
    {
        _listening = null;
        _wakeCanvas = true;
        RefreshControls(hint);
    }

    /// <summary>Puts the current controls on the buttons, and a message under them.</summary>
    void RefreshControls(string hint)
    {
        RefreshHudHint();
        if (Controls is null) return;
        foreach (var action in Rebindable)
            foreach (var pad in new[] { false, true })
            {
                var control = Input.Action(action).ActiveBindings.FirstOrDefault(b => InputActionSet.IsGamepad(b) == pad);
                bool waiting = _listening == action && _listeningForPad == pad;
                ShowControl(action + (pad ? " Pad" : " Key"), control, waiting);
            }
        var keys = Input.Actions.Parts(Input.Action("Move"));
        for (int i = 0; i < MoveParts.Length; i++)
            ShowControl(MoveParts[i], i < keys.Count ? keys[i] : null, _listening == "Move" && _listeningPart == i);
        if (Named(Controls, "Hint")?.GetComponent<UiText>() is { } text) text.Text = hint;
    }

    /// <summary>A control on a button of the controls screen: as an icon where the button has one, else by name.</summary>
    void ShowControl(string button, string? control, bool waiting)
    {
        if (Controls is null || Named(Controls, button) is not { } e || Named(e, "Label") is not { } label) return;
        var icon = label.GetComponent<UiControlIcon>();
        if (icon is not null) icon.Binding = waiting ? "" : control ?? "";
        if (label.GetComponent<UiText>() is { } text)
            text.Text = waiting ? "..." : control is null ? "-" : icon is null ? NameOf(control) : "";
    }

    /// <summary>The line of keys in the HUD, with the player's own choices, for the device in their hands.</summary>
    void RefreshHudHint()
    {
        bool pad = _hintForGamepad = Input.UsingGamepad;
        string Key(string action) => Input.Action(action).ActiveBindings.FirstOrDefault(b => InputActionSet.IsGamepad(b) == pad) is { } b ? NameOf(b) : "-";
        var keys = Input.Actions.Parts(Input.Action("Move")).Select(NameOf).ToArray();
        // Up, left, down, right reads as "WASD".
        var move = pad || keys.Length != 4 ? Key("Move")
            : string.Join(keys.All(k => k.Length == 1) ? "" : "/", keys[0], keys[2], keys[1], keys[3]);
        if (Hud is not null && Named(Hud, "Hint")?.GetComponent<UiText>() is { } hint)
            hint.Text = $"{move} move · {Key("Jump")} jump · {Key("TurnLeft")}/{Key("TurnRight")} rotate · {Key("Build")} build · {Key("Demolish")} demolish · {Key("Pause")} pause";
    }

    /// <summary>"Key/Space" → "Space", "Gamepad/LeftBumper" → "LB", or "L1" on a PlayStation pad.</summary>
    string NameOf(string control) => ControlNames.Of(control, Input.LastGamepad?.Style ?? GamepadStyle.Xbox);

    /// <summary>A slider in the options that sets a mixer bus's volume.</summary>
    void BindVolume(string slider, string bus)
    {
        if (Options is null || Named(Options, slider)?.GetComponent<UiSlider>() is not { } s || Scene.Audio is not { } audio) return;
        s.Value = audio.Bus(bus).Volume;
        s.ValueChanged += v =>
        {
            audio.Bus(bus).Volume = v;
            Settings.Set(bus.ToLowerInvariant() + "Volume", v);
        };
    }

    /// <summary>The hero and the builder only listen to input while playing.</summary>
    void SetGameplay(bool on)
    {
        foreach (var hero in Scene.FindComponents<HeroController>()) hero.Enabled = on;
        foreach (var builder in Scene.FindComponents<BlockBuilder>()) builder.Enabled = on;
    }

    void Quit()
    {
        if (Scene.Game is { Overlay: null } game) game.Exit();
        else Log.Info("Quit pressed (ignored in the editor: press Stop instead).");
    }

    void OnClick(string name, Action action)
    {
        if (Named(Entity, name)?.GetComponent<UiButton>() is { } button) button.Clicked += action;
        else Log.Warn($"GameMenu: no button named '{name}'.");
    }

    static void SetActive(Entity? e, bool active)
    {
        if (e is not null) e.Active = active;
    }

    static Entity? Named(Entity root, string name)
    {
        foreach (var child in root.Children)
        {
            if (child.Name == name) return child;
            if (Named(child, name) is { } found) return found;
        }
        return null;
    }
}
