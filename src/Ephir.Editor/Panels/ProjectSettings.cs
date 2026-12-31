using System.Numerics;
using Ephir.Editor.Ui;
using ImGuiNET;

namespace Ephir.Editor.Panels;

/// <summary>
/// The Project pages of the settings dialog: the game's name, version, icon and start scene, its window, and physics
/// layers. They edit Assets/Game.json and Assets/Physics.json, which the game and its builds read.
/// </summary>
/// <param name="assetFiles">Asset paths with the given extensions, or null when the game has no scenes.</param>
/// <param name="physics">The physics page, or null when the game has no scenes.</param>
sealed class ProjectSettings(Toasts toasts, Func<string[], IReadOnlyList<string>>? assetFiles, PhysicsPanel? physics)
{
    bool _dirty;

    public bool HasScenes => assetFiles is not null;

    /// <summary>Saves Game.json once nothing is being typed, so a name isn't written letter by letter.</summary>
    void SaveWhenDone()
    {
        if (!ImGui.IsAnyItemActive()) Flush();
    }

    /// <summary>Saves changes not saved yet.</summary>
    public void Flush()
    {
        if (!_dirty) return;
        _dirty = false;
        try { GameSettings.Current.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            toasts.Push("Project settings", $"Couldn't save {GameSettings.FileName}: {e.Message}", ToastKind.Error, 8);
        }
    }

    static Vector2 Field => new(Theme.S(280), ImGui.GetFrameHeight());

    public void Game(string assetsRoot)
    {
        var settings = GameSettings.Current;
        W.PageHeader("Game", $"What the game is called and where it starts. Saved in Assets/{GameSettings.FileName}; builds use it too.");
        W.Spacing(8);

        W.SectionTitle("Identity");
        W.Spacing(4);
        W.BeginRows();
        W.Row("Name", "The window's title and the program's name. Saves are kept in a folder of this name: changing it later hides the saves players already have.",
            Field, () =>
            {
                ImGui.SetNextItemWidth(Field.X);
                var name = settings.Name;
                if (ImGui.InputText("##name", ref name, 64) && name.Trim().Length > 0) (settings.Name, _dirty) = (name, true);
            });
        W.Row("Version", "Numbers with dots, such as 1.0.0.", Field, () =>
        {
            ImGui.SetNextItemWidth(Field.X);
            var version = settings.Version;
            if (ImGui.InputText("##version", ref version, 32)) (settings.Version, _dirty) = (version, true);
        });
        if (assetFiles is not null)
            W.Row("Icon", "A square PNG from Assets, 256 × 256 or larger.", Field, () =>
            {
                if (Choice("##icon", settings.Icon, "No icon", [".png"], allowNone: true) is { } icon) (settings.Icon, _dirty) = (icon, true);
            });
        W.EndRows();

        if (assetFiles is not null)
        {
            W.SectionTitle("Start");
            W.Spacing(4);
            W.BeginRows();
            W.Row("Start scene", "The scene the game opens with, in a build and when the editor starts.", Field, () =>
            {
                if (Choice("##scene", settings.StartScene, "Choose a scene", [".scene"], allowNone: false) is { } scene) (settings.StartScene, _dirty) = (scene, true);
            });
            W.Row("Kind of game", "What new scenes and cameras start as. Scenes made before keep their cameras; gravity is on the Physics page.",
                Field, () =>
                {
                    ImGui.SetNextItemWidth(Field.X);
                    if (!ImGui.BeginCombo("##style", settings.Style.Title())) return;
                    foreach (var style in GameStyles.All)
                        if (ImGui.Selectable(style.Title(), style == settings.Style)) (settings.Style, _dirty) = (style, true);
                    ImGui.EndCombo();
                });
            W.EndRows();
        }

        W.SectionTitle("Location");
        W.Spacing(4);
        W.BeginRows();
        var folder = Path.GetDirectoryName(Path.GetFullPath(assetsRoot)) ?? assetsRoot;
        W.Row("Project folder", folder, new Vector2(W.PillWidth("Open"), Theme.S(28)), () =>
        {
            if (W.Pill("##openproject", "Open", primary: false, height: Theme.S(28))) AssetBrowser.OpenExternally(folder);
        });
        W.EndRows();
        SaveWhenDone();
    }

    public void Window()
    {
        var settings = GameSettings.Current;
        W.PageHeader("Window", "How the game's window opens when it starts next. The editor always opens a window of its own.");
        W.Spacing(8);

        W.SectionTitle("Size");
        W.Spacing(4);
        W.BeginRows();
        W.Row("Resolution", "Width and height in pixels.", Field, () =>
        {
            ImGui.SetNextItemWidth(Field.X);
            int[] size = [settings.Width, settings.Height];
            if (ImGui.InputInt2("##size", ref size[0])) (settings.Width, settings.Height, _dirty) = (size[0], size[1], true);
            if (ImGui.IsItemDeactivatedAfterEdit())
                (settings.Width, settings.Height) = (Math.Clamp(settings.Width, 160, 16384), Math.Clamp(settings.Height, 120, 16384));
        });
        var presets = new (string Name, int W, int H)[] { ("1280 × 720", 1280, 720), ("1600 × 900", 1600, 900), ("1920 × 1080", 1920, 1080) };
        var labels = presets.Select(p => p.Name).ToArray();
        W.Row("Common sizes", null, new Vector2(W.SegmentedWidth(labels), Theme.D(32)), () =>
        {
            int current = Array.FindIndex(presets, p => p.W == settings.Width && p.H == settings.Height);
            int picked = current;
            if (W.Segmented("##presets", labels, ref picked) && picked != current)
                (settings.Width, settings.Height, _dirty) = (presets[picked].W, presets[picked].H, true);
        });
        W.EndRows();

        W.SectionTitle("Behavior");
        W.Spacing(4);
        W.BeginRows();
        Switch("Resizable", "Players can change the window's size.", settings.Resizable, v => settings.Resizable = v);
        Switch("Full screen", "The game covers the screen. Give players a way to quit: there is no window to close.", settings.Fullscreen, v => settings.Fullscreen = v);
        Switch("VSync", "Draw in step with the screen: no tearing, and no more frames than it can show.", settings.VSync, v => settings.VSync = v);
        W.EndRows();
        SaveWhenDone();
    }

    public void Physics()
    {
        W.PageHeader("Physics & Layers", "Gravity, layer names and which layers collide, for 3D and 2D physics in every scene.");
        W.Spacing(8);
        if (physics is null) W.Wrapped("This game has no scenes, so it has no physics settings.", Theme.TextMuted, ImGui.GetContentRegionAvail().X);
        else physics.DrawPanel();
    }

    void Switch(string title, string description, bool value, Action<bool> set)
    {
        W.Row(title, description, W.SwitchSize, () =>
        {
            if (!W.Switch($"##{title}", ref value)) return;
            set(value);
            _dirty = true;
        });
    }

    string? Choice(string id, string current, string empty, string[] extensions, bool allowNone)
    {
        string? picked = null;
        ImGui.SetNextItemWidth(Field.X);
        if (W.BeginCombo(id, current.Length == 0 ? empty : Path.GetFileName(current), ImGuiComboFlags.HeightLarge))
        {
            if (allowNone && ImGui.Selectable(empty, current.Length == 0)) picked = "";
            foreach (var file in assetFiles!(extensions))
                if (ImGui.Selectable(file, file == current)) picked = file;
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered() && current.Length > 0) W.Tooltip(current);
        return picked;
    }
}
