using System.Numerics;
using Ephir.Render2D.Text;
using Ephir.Scenes;
using Ephir.Scenes.Ui;

namespace Ephir.TinySwords;

/// <summary>Builds the first version of the game's screens (see <see cref="TinySwordsGame"/>).</summary>
sealed class Interface(Scene scene)
{
    static readonly Color Ink = Color.FromSrgb(62, 44, 52), Paper = Color.FromSrgb(255, 250, 232);

    public void Build()
    {
        var root = scene.CreateEntity("Interface");
        var canvas = root.AddComponent<UiCanvas>();
        (canvas.ClickSound, canvas.FocusSound, canvas.SoundVolume) = ("Sounds/ui_click.wav", "Sounds/ui_focus.wav", 0.5f);

        var hud = Box("Hud", root, UiAnchor.Fill, default, default);
        var status = Panel("Status", hud, UiAnchor.TopLeft, new(16, 14), new(306, 124), "Ui/carved.png", 20, 1);
        status.GetComponent<UiPanel>()!.BlockClicks = false; // a swing with the mouse up here still counts
        Bar("Hero Bar", "Knight", status, 16, Color.FromSrgb(98, 176, 92));
        Bar("Castle Bar", "Castle", status, 48, Color.FromSrgb(72, 148, 190));
        Image("Gold Icon", status, UiAnchor.TopLeft, new(20, 80), new(32, 32), "Ui/gold.png");
        Label("Gold Text", status, UiAnchor.TopLeft, new(60, 80), new(120, 32), "0", 25, Ink, TextAlign.Left);
        Label("Wave Text", hud, UiAnchor.Top, new(0, 16), new(600, 30), "", 21, Paper, outline: 3);
        Label("Hint", hud, UiAnchor.Bottom, new(0, -12), new(1000, 26), "WASD move  ·  left click or Space attack  ·  Shift dash  ·  E build a tower  ·  Esc pause", 16, Paper, outline: 2.5f);
        Label("Respawn", hud, UiAnchor.Center, new(0, 60), new(500, 50), "", 32, Paper, outline: 4);
        var ribbon = Panel("Ribbon", hud, UiAnchor.Top, new(0, 74), new(580, 80), "Ui/ribbon_blue.png");
        ribbon.GetComponent<UiPanel>()!.BlockClicks = false;
        ribbon.GetComponent<UiTransform>()!.Opacity = 0;
        Label("Ribbon Text", ribbon, UiAnchor.Center, new(0, -8), new(400, 50), "", 30, Paper, outline: 3);

        var title = Box("Title", root, UiAnchor.Fill, default, default);
        var banner = Panel("Title Ribbon", title, UiAnchor.Center, new(0, -190), new(800, 110), "Ui/ribbon_blue.png");
        Label("Title Text", banner, UiAnchor.Center, new(0, -10), new(700, 80), "Tiny Swords", 56, Paper, outline: 5);
        var menu = Panel("Title Menu", title, UiAnchor.Center, new(0, 50), new(470, 320), "Ui/banner.png", 34, 1.4f);
        Label("Story", menu, UiAnchor.Top, new(0, 50), new(340, 60), "Goblins are coming over the bridges.\nKeep them from burning the castle.", 18, Ink);
        Button("Play", menu, 128, "Play");
        Button("Quit", menu, 206, "Quit", red: true);
        Label("Credit", title, UiAnchor.Bottom, new(0, -14), new(600, 24), "Art: Tiny Swords by Pixel Frog", 16, Paper, outline: 2.5f);

        var pause = Panel("Pause", root, UiAnchor.Fill, default, default, "");
        pause.GetComponent<UiPanel>()!.Color = new(0.02f, 0.03f, 0.05f, 0.55f);
        var paper = Panel("Pause Menu", pause, UiAnchor.Center, default, new(470, 390), "Ui/banner.png", 34, 1.4f);
        Label("Pause Text", paper, UiAnchor.Top, new(0, 50), new(300, 40), "Paused", 34, Ink);
        Button("Resume", paper, 106, "Resume");
        Button("Restart", paper, 184, "Start over");
        Button("Quit Game", paper, 262, "Quit", red: true);

        var end = Panel("End", root, UiAnchor.Fill, default, default, "");
        end.GetComponent<UiPanel>()!.Color = new(0.02f, 0.03f, 0.05f, 0.45f);
        var result = Panel("End Menu", end, UiAnchor.Center, new(0, 50), new(470, 310), "Ui/banner.png", 34, 1.4f);
        Label("End Text", result, UiAnchor.Top, new(0, 56), new(380, 40), "", 20, Ink);
        Button("Play Again", result, 112, "Play again");
        Button("Quit End", result, 190, "Quit", red: true);
        var endRibbon = Panel("End Ribbon", end, UiAnchor.Center, new(0, -170), new(800, 110), "Ui/ribbon_yellow.png");
        Label("End Title", endRibbon, UiAnchor.Center, new(0, -10), new(560, 80), "", 42, Paper, outline: 4);

        // What the game shows first; GameUi switches between them.
        hud.Active = pause.Active = end.Active = false;
        root.AddComponent<GameUi>();
    }

    Entity Box(string name, Entity parent, UiAnchor anchor, Vector2 offset, Vector2 size)
    {
        var e = scene.CreateEntity(name, parent);
        var t = e.AddComponent<UiTransform>();
        (t.Anchor, t.Offset, t.Size) = (anchor, offset, size);
        return e;
    }

    Entity Panel(string name, Entity parent, UiAnchor anchor, Vector2 offset, Vector2 size, string texture, int border = 0, float scale = 1)
    {
        var e = Box(name, parent, anchor, offset, size);
        var panel = e.AddComponent<UiPanel>();
        (panel.Color, panel.Texture, panel.Border, panel.BorderScale) = (Color.White, texture, border, scale);
        return e;
    }

    void Image(string name, Entity parent, UiAnchor anchor, Vector2 offset, Vector2 size, string texture) =>
        Box(name, parent, anchor, offset, size).AddComponent<UiImage>().Texture = texture;

    void Label(string name, Entity parent, UiAnchor anchor, Vector2 offset, Vector2 size, string text, float fontSize, Color color,
        TextAlign align = TextAlign.Center, float outline = 0)
    {
        var label = Box(name, parent, anchor, offset, size).AddComponent<UiText>();
        (label.Text, label.FontSize, label.Color, label.Align) = (text, fontSize, color, align);
        (label.OutlineWidth, label.OutlineColor) = (outline, Ink);
    }

    void Bar(string name, string title, Entity parent, float y, Color color)
    {
        Label(name + " Title", parent, UiAnchor.TopLeft, new(20, y), new(80, 24), title, 17, Ink, TextAlign.Left);
        var bar = Box(name, parent, UiAnchor.TopLeft, new(100, y + 2), new(186, 20)).AddComponent<UiProgressBar>();
        (bar.Value, bar.FillColor, bar.BackgroundColor, bar.Padding) = (1, color, Ink, 3);
    }

    void Button(string name, Entity parent, float y, string text, bool red = false)
    {
        var e = Panel(name, parent, UiAnchor.Top, new(0, y), new(250, 68), red ? "Ui/button_red.png" : "Ui/button_blue.png", 26, 1);
        var button = e.AddComponent<UiButton>();
        (button.HighlightColor, button.PressedColor) = (new(1.25f, 1.2f, 1.05f), new(0.7f, 0.7f, 0.7f));
        Label(name + " Text", e, UiAnchor.Center, new(0, -4), new(230, 50), text, 24, Ink);
    }
}
