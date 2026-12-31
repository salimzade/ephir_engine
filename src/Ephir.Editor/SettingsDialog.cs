using System.Numerics;
using Ephir.Editor.Panels;
using Ephir.Editor.Ui;
using ImGuiNET;

namespace Ephir.Editor;

/// <summary>The editor's settings dialog: side menu with search, pages of grouped settings.</summary>
sealed class SettingsDialog
{
    public enum Page { General, Appearance, Viewport, Notifications, Shortcuts, Game, Window, Physics, Assets, About }

    static readonly (string Section, (Page Page, Icon Icon, string Name)[] Items)[] Menu =
    [
        ("Preferences", [(Page.General, Icon.Gear, "General"), (Page.Appearance, Icon.Palette, "Appearance"),
                         (Page.Viewport, Icon.Monitor, "Viewport"), (Page.Notifications, Icon.Bell, "Notifications"),
                         (Page.Shortcuts, Icon.Keyboard, "Keyboard Shortcuts")]),
        ("Project", [(Page.Game, Icon.Sliders, "Game"), (Page.Window, Icon.Maximize, "Window"),
                     (Page.Physics, Icon.Collider, "Physics & Layers"), (Page.Assets, Icon.Folder, "Assets")]),
    ];

    static string EngineVersion => Build.Engine.Version;

    readonly EditorSettings _settings;
    readonly Toasts _toasts;
    readonly ProjectSettings _project;
    readonly Action _onStyleChanged, _onScaleChanged, _onLayoutReset;
    Page _page;
    string _search = "";
    bool _requestOpen, _wasOpen;

    public bool IsOpen { get; private set; }

    public SettingsDialog(EditorSettings settings, Toasts toasts, ProjectSettings project, Action onStyleChanged, Action onScaleChanged, Action onLayoutReset)
    {
        _settings = settings;
        _toasts = toasts;
        _project = project;
        _onStyleChanged = onStyleChanged;
        _onScaleChanged = onScaleChanged;
        _onLayoutReset = onLayoutReset;
    }

    public void Open() => _requestOpen = true;

    /// <summary>Opens the dialog at <paramref name="page"/>.</summary>
    public void Open(Page page)
    {
        _page = page;
        _requestOpen = true;
    }

    void Changed()
    {
        _settings.Save();
        _onStyleChanged();
    }

    public void Draw(EphirGame game, string assetsRoot)
    {
        if (_requestOpen)
        {
            ImGui.OpenPopup("##settings");
            _requestOpen = false;
        }

        var display = ImGui.GetIO().DisplaySize;
        var size = new Vector2(MathF.Min(Theme.S(1020), display.X - Theme.S(60)), MathF.Min(Theme.S(820), display.Y - Theme.S(60)));
        ImGui.SetNextWindowPos(display / 2, ImGuiCond.Always, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Theme.S(16));
        ImGui.PushStyleColor(ImGuiCol.PopupBg, Theme.Canvas);
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.BorderSubtle);
        bool open = true;
        IsOpen = ImGui.BeginPopupModal("##settings", ref open,
            ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoScrollbar);
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(2);
        if (!IsOpen)
        {
            if (_wasOpen) _project.Flush(); // closed while a field was still being typed in
            _wasOpen = false;
            return;
        }
        _wasOpen = true;

        var dl = ImGui.GetWindowDrawList();
        var origin = ImGui.GetWindowPos();
        float sideWidth = Theme.S(224);
        dl.AddRectFilled(origin, origin + new Vector2(sideWidth, size.Y), Theme.U32(Theme.Chrome), Theme.S(16), ImDrawFlags.RoundCornersLeft);
        dl.AddLine(origin + new Vector2(sideWidth, 0), origin + new Vector2(sideWidth, size.Y), Theme.U32(Theme.BorderSubtle));

        DrawSideMenu(game, sideWidth, size.Y);
        ImGui.SameLine(0, 0);
        DrawContent(game, assetsRoot, size.X - sideWidth, size.Y);

        if (ImGui.IsKeyPressed(ImGuiKey.Escape) && !ImGui.GetIO().WantTextInput) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    void DrawSideMenu(EphirGame game, float width, float height)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(10), Theme.S(12)));
        ImGui.BeginChild("##side", new Vector2(width, height), ImGuiChildFlags.AlwaysUseWindowPadding, ImGuiWindowFlags.NoScrollbar);
        W.SearchField("##settingssearch", "Search settings", ref _search);
        W.Spacing(6);

        foreach (var (section, items) in Menu)
        {
            var visible = items.Where(i => (_search.Length == 0 || i.Name.Contains(_search, StringComparison.OrdinalIgnoreCase)) &&
                                           (i.Page != Page.Physics || _project.HasScenes)).ToArray();
            if (visible.Length == 0) continue;
            W.Caption(section);
            foreach (var (page, icon, name) in visible)
                if (W.NavItem($"##nav{page}", icon, name, _page == page, dimUnselected: true)) _page = page;
            W.Spacing(6);
        }

        // Footer: About + the running game.
        float footer = Theme.S(96);
        ImGui.SetCursorPosY(height - footer);
        if (W.NavItem("##navabout", Icon.Info, "About Ephir", _page == Page.About, dimUnselected: true)) _page = Page.About;
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos() + new Vector2(0, Theme.S(6));
        dl.AddLine(p, p + new Vector2(width - Theme.S(20), 0), Theme.U32(Theme.BorderSubtle));
        ImGui.SetCursorScreenPos(p + new Vector2(Theme.S(8), Theme.S(12)));
        var avatar = ImGui.GetCursorScreenPos();
        dl.AddCircleFilled(avatar + new Vector2(Theme.S(15), Theme.S(15)), Theme.S(15), Theme.U32(Theme.Mix(Theme.Raised, Theme.Accent, 0.35f)));
        Icons.Draw(dl, Icon.Logo, avatar + new Vector2(Theme.S(15), Theme.S(15)), Theme.S(14), Theme.U32(Theme.Text));
        ImGui.SetCursorScreenPos(avatar + new Vector2(Theme.S(40), 0));
        ImGui.BeginGroup();
        W.Text(GameSettings.Current.Name, Theme.Text, Theme.Regular);
        W.Text($"Ephir {EngineVersion}", Theme.TextMuted, Theme.Small);
        ImGui.EndGroup();
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    public static string GameName(EphirGame game)
    {
        var name = game.GetType().Name;
        return name.EndsWith("Game") && name.Length > 4 ? name[..^4] : name;
    }

    void DrawContent(EphirGame game, string assetsRoot, float width, float height)
    {
        float padX = Theme.S(44);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(padX, Theme.S(28)));
        ImGui.BeginChild("##content", new Vector2(width, height), ImGuiChildFlags.AlwaysUseWindowPadding);

        // Close button, top-right.
        var cursor = ImGui.GetCursorPos();
        ImGui.SetCursorPos(new Vector2(width - Theme.S(52), Theme.S(16)));
        if (W.IconButton("##closesettings", Icon.Close, "Close (Esc)")) ImGui.CloseCurrentPopup();
        ImGui.SetCursorPos(cursor);

        float maxWidth = MathF.Min(ImGui.GetContentRegionAvail().X - Theme.S(30), Theme.S(640));
        ImGui.BeginGroup();
        ImGui.PushItemWidth(maxWidth);
        ImGui.BeginChild("##page", new Vector2(maxWidth, 0), ImGuiChildFlags.AutoResizeY, ImGuiWindowFlags.NoScrollbar);
        switch (_page)
        {
            case Page.General: General(game); break;
            case Page.Appearance: Appearance(); break;
            case Page.Viewport: Viewport(); break;
            case Page.Notifications: Notifications(); break;
            case Page.Shortcuts: Shortcuts(); break;
            case Page.Game: _project.Game(assetsRoot); break;
            case Page.Window: _project.Window(); break;
            case Page.Physics: _project.Physics(); break;
            case Page.Assets: AssetsPage(assetsRoot); break;
            case Page.About: About(game); break;
        }
        ImGui.EndChild();
        ImGui.PopItemWidth();
        ImGui.EndGroup();
        W.Spacing(20);

        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    // ---------------------------------------------------------------- pages

    void General(EphirGame game)
    {
        W.PageHeader("General", "Configure the editor's layout, startup behavior and defaults.");
        W.Spacing(8);

        W.SectionTitle("Interface Layout");
        W.Spacing(4);
        float w = (ImGui.GetContentRegionAvail().X - Theme.S(12)) / 2;
        var cardSize = new Vector2(w, Theme.S(112));
        if (W.ChoiceCard("##comfortable", Icon.Layout, "Comfortable", "Roomy spacing for everyday editing and reviewing.", !_settings.Compact, cardSize))
        {
            _settings.Compact = false;
            Changed();
        }
        ImGui.SameLine(0, Theme.S(12));
        if (W.ChoiceCard("##compact", Icon.Compact, "Compact", "Tighter spacing to fit more panels and assets on screen.", _settings.Compact, cardSize))
        {
            _settings.Compact = true;
            Changed();
        }

        W.SectionTitle("Panels", "Drag the gaps between panels to resize them. Right-click an icon at the window's edge to move its panel.");
        W.Spacing(4);
        W.BeginRows();
        SwitchRow("Full-height side panels", "The hierarchy and inspector reach the bottom; assets and console fit between them.",
            () => _settings.Layout.TallSides, v => _settings.Layout.TallSides = v);
        W.Row("Panel layout", "Put every panel back where it was at first.", new Vector2(W.PillWidth("Reset"), Theme.S(28)), () =>
        {
            if (!W.Pill("##resetlayout", "Reset", primary: false, height: Theme.S(28))) return;
            _settings.Layout = new ToolLayout();
            _onLayoutReset();
            _settings.Save();
        });
        W.EndRows();

        W.SectionTitle("Startup");
        W.Spacing(4);
        W.BeginRows();
        SwitchRow("Show editor on launch", "Open games inside the editor. When off, press F1 to bring it up.", () => _settings.ShowEditorOnLaunch, v => _settings.ShowEditorOnLaunch = v);
        SwitchRow("Start game paused", "Begin with the game paused so you can inspect the first frame.", () => _settings.StartPaused, v => _settings.StartPaused = v);
        W.EndRows();

        W.SectionTitle("Version");
        W.Spacing(4);
        W.BeginRows();
        ValueRow("Ephir engine", EngineVersion);
        ValueRow(".NET runtime", Environment.Version.ToString());
        ValueRow("Graphics", game.Graphics.AdapterName);
        W.EndRows();
    }

    void Appearance()
    {
        W.PageHeader("Appearance", "Choose an accent color and how large the interface is drawn.");
        W.Spacing(8);

        W.SectionTitle("Accent color", "Used for primary buttons, switches, selection and graphs.");
        W.Spacing(6);
        var dl = ImGui.GetWindowDrawList();
        for (int i = 0; i < Theme.Accents.Length; i++)
        {
            if (i > 0) ImGui.SameLine(0, Theme.S(14));
            var (name, color) = Theme.Accents[i];
            ImGui.BeginGroup();
            var pos = ImGui.GetCursorScreenPos();
            float d = Theme.S(40);
            if (ImGui.InvisibleButton($"##accent{i}", new Vector2(d, d)))
            {
                _settings.Accent = i;
                Changed();
            }
            var center = pos + new Vector2(d / 2, d / 2);
            if (_settings.Accent == i) dl.AddCircle(center, d / 2, Theme.U32(Theme.Text), 32, 2f);
            dl.AddCircleFilled(center, d / 2 - Theme.S(5), Theme.U32(color), 32);
            ImGui.PushFont(Theme.Small);
            float tw = ImGui.CalcTextSize(name).X;
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (d - tw) / 2);
            W.Text(name, _settings.Accent == i ? Theme.Text : Theme.TextMuted);
            ImGui.PopFont();
            ImGui.EndGroup();
        }

        W.SectionTitle("Interface");
        W.Spacing(4);
        W.BeginRows();
        string[] scales = ["90%", "100%", "110%", "125%"];
        SegmentedRow("Interface scale", "Size of text and controls.", scales, () => _settings.UiScale, v =>
        {
            _settings.UiScale = v;
            _settings.Save();
            _onScaleChanged();
        });
        W.EndRows();
    }

    void Viewport()
    {
        W.PageHeader("Viewport", "How the running game is shown inside the editor.");
        W.Spacing(8);
        W.SectionTitle("Display");
        W.Spacing(4);
        W.BeginRows();
        SwitchRow("Paused badge", "Show a PAUSED label over the game while it is paused.", () => _settings.ShowPausedBadge, v => _settings.ShowPausedBadge = v);
        SwitchRow("Input outline", "Outline the viewport while the game receives keyboard and mouse.", () => _settings.ShowInputOutline, v => _settings.ShowInputOutline = v);
        SwitchRow("Frame rate in status bar", "Show FPS and the GPU name at the bottom of the window.", () => _settings.ShowFpsInTopBar, v => _settings.ShowFpsInTopBar = v);
        W.EndRows();
    }

    void Notifications()
    {
        W.PageHeader("Notifications", "Choose which events show a card in the corner of the editor.");
        W.Spacing(8);
        W.SectionTitle("Toasts");
        W.Spacing(4);
        W.BeginRows();
        string[] levels = ["All", "Important", "Off"];
        SegmentedRow("Show notifications for", "Important: asset changes, warnings and errors. All: every log message too.", levels,
            () => _settings.Toasts, v => { _settings.Toasts = v; _settings.Save(); });
        W.Row("Preview", "Show a sample notification.", new Vector2(W.PillWidth("Show"), Theme.S(28)), () =>
        {
            if (W.Pill("##testtoast", "Show", primary: false, height: Theme.S(28)))
                _toasts.Push("Notifications are on", "This is how editor notifications look.", ToastKind.Info);
        });
        W.EndRows();
    }

    static void Shortcuts()
    {
        W.PageHeader("Keyboard Shortcuts", "Editor shortcuts. While the viewport has input, other keys go to the game.");
        W.Spacing(8);
        W.SectionTitle("Editor");
        W.Spacing(4);
        W.BeginRows();
        ShortcutRow("Show or hide the editor", "F1");
        ShortcutRow("Open settings", "Ctrl", ",");
        ShortcutRow("Play / stop (scene games) · play / pause", "Ctrl", "P");
        ShortcutRow("Pause while playing · step (other games)", "Ctrl", "Shift", "P");
        ShortcutRow("Show or hide a panel (in the order Hierarchy, Inspector, Assets, …)", "Ctrl", "1–7");
        ShortcutRow("Hide or bring back all panels", "Ctrl", "Shift", "M");
        ShortcutRow("Close dialog", "Esc");
        W.EndRows();

        W.SectionTitle("Scene");
        W.Spacing(4);
        W.BeginRows();
        ShortcutRow("Save scene", "Ctrl", "S");
        ShortcutRow("Undo · redo", "Ctrl", "Z");
        ShortcutRow("Redo", "Ctrl", "Y");
        ShortcutRow("Duplicate selected", "Ctrl", "D");
        ShortcutRow("Delete selected", "Del");
        ShortcutRow("Frame selected in scene view", "F");
        ShortcutRow("Move · rotate · scale tool", "W", "E", "R");
        ShortcutRow("Local / world axes", "X");
        ShortcutRow("Snap while dragging (or free, when snapping is on)", "Ctrl");
        ShortcutRow("Turn scene camera 90°", "Shift", "Q / E");
        W.EndRows();
    }

    void AssetsPage(string assetsRoot)
    {
        W.PageHeader("Assets", "How the asset browser shows and manages this game's files.");
        W.Spacing(8);
        W.SectionTitle("Browser");
        W.Spacing(4);
        W.BeginRows();
        SegmentedRow("Default view", null, ["List", "Grid"], () => _settings.AssetView, v => { _settings.AssetView = v; _settings.Save(); });
        SegmentedRow("Thumbnail size", "Used by the grid view.", ["Small", "Medium", "Large"], () => _settings.ThumbnailSize, v => { _settings.ThumbnailSize = v; _settings.Save(); });
        SwitchRow("Confirm before removing", "Ask before moving assets to the trash.", () => _settings.ConfirmTrash, v => _settings.ConfirmTrash = v);
        W.EndRows();

        W.SectionTitle("Location");
        W.Spacing(4);
        W.BeginRows();
        W.Row("Assets folder", assetsRoot, new Vector2(W.PillWidth("Open"), Theme.S(28)), () =>
        {
            if (W.Pill("##openassets", "Open", primary: false, height: Theme.S(28))) AssetBrowser.OpenExternally(assetsRoot);
        });
        W.EndRows();
    }

    static void About(EphirGame game)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        float s = Theme.S(56);
        dl.AddRectFilled(pos, pos + new Vector2(s, s), Theme.U32(Theme.Mix(Theme.Raised, Theme.Accent, 0.3f)), Theme.S(14));
        Icons.Draw(dl, Icon.Logo, pos + new Vector2(s, s) / 2, Theme.S(30), Theme.U32(Theme.Text));
        ImGui.Dummy(new Vector2(s, s));
        W.Spacing(6);
        W.PageHeader("Ephir Engine", $"Version {EngineVersion} · a C# engine for 2D, 3D and isometric games.");
        W.Spacing(10);
        W.BeginRows();
        ValueRow("Running game", GameName(game));
        ValueRow("Renderer", "WebGPU (wgpu-native) via Silk.NET");
        ValueRow("Interface", "Dear ImGui");
        ValueRow("Icons", "Solar by 480 Design, CC BY 4.0");
        W.EndRows();
    }

    // ---------------------------------------------------------------- row helpers

    void SwitchRow(string title, string? description, Func<bool> get, Action<bool> set)
    {
        W.Row(title, description, W.SwitchSize, () =>
        {
            bool v = get();
            if (W.Switch($"##{title}", ref v))
            {
                set(v);
                Changed();
            }
        });
    }

    static void SegmentedRow(string title, string? description, string[] options, Func<int> get, Action<int> set)
    {
        W.Row(title, description, new Vector2(W.SegmentedWidth(options), Theme.D(32)), () =>
        {
            int v = get();
            if (W.Segmented($"##{title}", options, ref v)) set(v);
        });
    }

    static void ValueRow(string title, string value)
    {
        ImGui.PushFont(Theme.Regular);
        var size = ImGui.CalcTextSize(value);
        ImGui.PopFont();
        W.Row(title, null, new Vector2(size.X, size.Y), () => W.Text(value, Theme.TextMuted, Theme.Regular));
    }

    static void ShortcutRow(string title, params string[] keys)
    {
        ImGui.PushFont(Theme.Small);
        float width = keys.Sum(k => MathF.Max(ImGui.CalcTextSize(k).X + Theme.S(14), Theme.S(24))) + (keys.Length - 1) * Theme.S(6);
        ImGui.PopFont();
        W.Row(title, null, new Vector2(width, Theme.S(24)), () =>
        {
            for (int i = 0; i < keys.Length; i++)
            {
                if (i > 0) ImGui.SameLine(0, Theme.S(6));
                W.KeyCap(keys[i]);
            }
        });
    }
}
