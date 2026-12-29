using Ephir;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Saving;
using Ephir.Scenes.Ui;

namespace Ephir.Sandbox;

/// <summary>
/// Main menu, pause menu (Esc / gamepad Start), options and the HUD block counter. Lives on the UI canvas entity;
/// the screens are its children, and buttons are found by name. Continue / Save Game / Load Game use the save slot,
/// and the options (volumes, zoom, name) are kept in the player's settings.
/// </summary>
[ComponentMenu("Town/Game Menu")]
public sealed class GameMenu : Component
{
    public Entity? MainMenu;
    public Entity? PauseMenu;
    public Entity? Options;
    public Entity? Hud;
    [Tooltip("The hero's floating name, renamed from the options screen.")]
    public Entity? NameTag;
    [Tooltip("Start on the main menu. Off: straight into the game (handy while editing).")]
    public bool ShowMainMenuOnStart = true;
    [Tooltip("A text shown for a moment on top of everything (\"Game saved\").")]
    public Entity? Notice;

    enum Screen { Main, Playing, Paused, Options }

    Screen _screen;
    Screen _optionsReturn;
    bool _resumeNextFrame;
    UiCanvas? _canvas;
    UiText? _counter;
    int _shownBlocks = -1;
    bool _played;
    float _noticeTime;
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

        ApplySettings();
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

        if (Input.Action("Pause").Pressed)
        {
            switch (_screen)
            {
                case Screen.Playing: Show(Screen.Paused); break;
                case Screen.Paused: Show(Screen.Playing); break;
                case Screen.Options: Show(_optionsReturn); break;
            }
        }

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
        SetActive(Hud, screen == Screen.Playing);
        bool paused = screen is Screen.Paused || (screen == Screen.Options && _optionsReturn == Screen.Paused);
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
