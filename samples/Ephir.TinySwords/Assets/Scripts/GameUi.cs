using Ephir;
using Ephir.Scenes;
using Ephir.Scenes.Saving;
using Ephir.Scenes.Ui;

namespace Ephir.TinySwords;

/// <summary>The title, pause and end screens and the HUD. Sits on the canvas; finds its parts by name.</summary>
[ComponentMenu("Tiny Swords/Game UI")]
public sealed class GameUi : Component
{
    [Tooltip("Start on the title screen. Off: straight into the game (handy while editing).")] public bool ShowTitle = true;

    enum Page { Title, Playing, Paused, End }

    static bool _again; // "Play again" reloads the scene and skips the title

    Page _page;
    float _ribbonTime = 10f, _endWait;
    bool _begin;
    WaveDirector? _director;
    Hero? _hero;
    Castle? _castle;
    readonly Dictionary<string, Entity> _parts = [];

    protected override void Start()
    {
        foreach (var e in Entity.SelfAndDescendants()) _parts.TryAdd(e.Name, e);
        _director = Scene.FindComponent<WaveDirector>();
        _hero = Scene.FindComponent<Hero>();
        _castle = Scene.FindComponent<Castle>();
        if (_director is not null) _director.Announce += text =>
        {
            SetText("Ribbon Text", text);
            _ribbonTime = 0;
        };

        OnClick("Play", () => Show(Page.Playing));
        OnClick("Resume", () => Show(Page.Playing));
        OnClick("Restart", Restart);
        OnClick("Play Again", Restart);
        OnClick("Quit", Quit);
        OnClick("Quit Game", Quit);
        OnClick("Quit End", Quit);
        Show(ShowTitle && !_again ? Page.Title : Page.Playing);
        _again = false;
    }

    protected override void Update(GameTime time)
    {
        if (_director is null) return;
        if (_begin)
        {
            // A frame late, so the click on Play isn't also a sword swing.
            _begin = false;
            _director.Begin();
            if (_hero is not null) _hero.Controllable = true;
        }
        if (Input.Action("Pause").Pressed)
        {
            if (_page == Page.Playing) Show(Page.Paused);
            else if (_page == Page.Paused) Show(Page.Playing);
        }
        if (_page == Page.Playing && _director.Phase is Phase.Won or Phase.Lost)
        {
            if (_hero is not null) _hero.Controllable = false;
            _endWait += time.DeltaTime;
            if (_endWait > 1.8f) Show(Page.End);
        }

        if (_hero?.GetComponent<Health>() is { } hero) SetBar("Hero Bar", hero);
        if (_castle?.GetComponent<Health>() is { } castle) SetBar("Castle Bar", castle);
        SetText("Gold Text", _director.Gold.ToString());
        SetText("Wave Text", _director.Phase switch
        {
            Phase.Break => $"Wave {_director.Wave + 1} in {MathF.Ceiling(_director.TimeToWave)}  ·  {(Input.UsingGamepad ? "Y" : "N")}: start now",
            Phase.Fight => $"Wave {_director.Wave} / {_director.Waves.Count}  ·  {_director.GoblinsLeft} goblins left",
            _ => "",
        });
        SetText("Respawn", _hero is { RespawnIn: > 0 } h && _page == Page.Playing ? $"Back in {MathF.Ceiling(h.RespawnIn)}" : "");

        _ribbonTime += time.DeltaTime;
        if (Part("Ribbon")?.GetComponent<UiTransform>() is { } ribbon)
            ribbon.Opacity = _page == Page.Playing ? Math.Clamp(MathF.Min(_ribbonTime / 0.2f, (2.4f - _ribbonTime) / 0.5f), 0, 1) : 0;
    }

    void Show(Page page)
    {
        _page = page;
        SetActive("Title", page == Page.Title);
        SetActive("Pause", page == Page.Paused);
        SetActive("End", page == Page.End);
        SetActive("Hud", page is Page.Playing or Page.Paused);
        if (Scene.Game is { } game)
        {
            game.TimeScale = page == Page.Paused ? 0 : 1;
            game.Audio.Bus("Effects").Paused = page == Page.Paused;
        }
        if (_hero is not null) _hero.Controllable = false;
        _begin = page == Page.Playing;
        if (page != Page.End || _director is null) return;
        bool won = _director.Phase == Phase.Won;
        SetText("End Title", won ? "Victory!" : "The castle has fallen");
        SetText("End Text", won ? $"All {_director.Waves.Count} waves beaten" : $"You held out until wave {_director.Wave} of {_director.Waves.Count}");
        if (Part("End Ribbon")?.GetComponent<UiPanel>() is { } panel) panel.Texture = won ? "Ui/ribbon_yellow.png" : "Ui/ribbon_red.png";
    }

    void Restart()
    {
        _again = true;
        if (Scene.Game is { } game)
        {
            game.TimeScale = 1;
            game.Audio.Bus("Effects").Paused = false;
        }
        Save.New();
        Game.Scenes.Change(Scene.Path ?? Game.StartScene, keepPersistent: false);
    }

    void Quit()
    {
        if (Scene.Game is { Overlay: null } game) game.Exit();
        else Log.Info("Quit pressed (ignored in the editor: press Stop instead).");
    }

    void SetBar(string name, Health health)
    {
        if (Part(name)?.GetComponent<UiProgressBar>() is { } bar) bar.Value = health.Current / health.Max;
    }

    void SetText(string name, string text)
    {
        if (Part(name)?.GetComponent<UiText>() is { } label) label.Text = text;
    }

    void SetActive(string name, bool active)
    {
        if (Part(name) is { } e) e.Active = active;
    }

    void OnClick(string name, Action action)
    {
        if (Part(name)?.GetComponent<UiButton>() is { } button) button.Clicked += action;
        else Log.Warn($"GameUi: no button named '{name}'.");
    }

    Entity? Part(string name) => _parts.GetValueOrDefault(name);
}
