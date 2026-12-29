using System.Numerics;
using Ephir.Editor.ImGuiBackend;
using Ephir.Editor.Panels;
using Ephir.Editor.SceneEditing;
using Ephir.Editor.Ui;
using Ephir.Graphics;
using Ephir.Scenes;
using ImGuiNET;

namespace Ephir.Editor;

/// <summary>
/// The Ephir editor: a sidebar app around the running game. Pages for the viewport, assets, console and stats;
/// a settings dialog; notifications in the corner. F1 shows or hides the editor.
/// </summary>
/// <example><code>
/// using var game = new MyGame { Overlay = new EditorOverlay() };
/// game.Run();
/// </code></example>
public sealed unsafe class EditorOverlay : IGameOverlay
{
    enum Page { Viewport, Assets, Console, Stats, Input }

    static readonly (Page Page, Icon Icon, string Name)[] Pages =
    [
        (Page.Viewport, Icon.Monitor, "Viewport"), (Page.Assets, Icon.Folder, "Assets"), (Page.Input, Icon.Keyboard, "Input"),
        (Page.Console, Icon.Terminal, "Console"), (Page.Stats, Icon.Chart, "Stats"),
    ];

    EphirGame _game = null!;
    EditorSettings _settings = null!;
    ImGuiRenderer _renderer = null!;
    ImGuiInput _input = null!;
    Toasts _toasts = null!;
    AssetBrowser _assets = null!;
    ConsolePanel _console = null!;
    StatsPanel _stats = null!;
    SettingsDialog _settingsDialog = null!;
    InputPanel _inputPage = null!;
    SceneEditor? _scene;
    Action<string[]> _onDrop = null!;

    RenderTarget? _viewportTarget;
    nint _viewportTextureId;
    Vector2 _viewportPos, _viewportSize = new(960, 540);
    bool _viewportHovered, _gameHasInput;

    Page _page;
    bool _visible = true, _paused, _stepRequested, _fontRebuildPending;

    public void Attach(EphirGame game)
    {
        _game = game;
        _settings = EditorSettings.Load();
        _visible = _settings.ShowEditorOnLaunch;
        _paused = _settings.StartPaused;
        _page = (Page)Math.Clamp(_settings.LastPage, 0, Pages.Length - 1);

        ImGui.CreateContext();
        var io = ImGui.GetIO();
        io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset;
        io.NativePtr->IniFilename = null; // the layout is fixed; preferences live in EditorSettings

        Theme.LoadFonts(ScaleSetting);
        Theme.Apply(_settings);

        _renderer = new ImGuiRenderer(game.Graphics);
        _renderer.RebuildFontAtlas();
        _input = new ImGuiInput(game.Input.Raw);
        _toasts = new Toasts { Muted = _settings.Toasts == 2 };
        _inputPage = new InputPanel(game.Input, _toasts);
        _assets = new AssetBrowser(game.Graphics, _renderer, _settings, _toasts, Assets.Root) { Audio = game.Audio };
        _console = new ConsolePanel();
        _stats = new StatsPanel();
        _settingsDialog = new SettingsDialog(_settings, _toasts,
            onStyleChanged: () => Theme.Apply(_settings),
            onScaleChanged: () => _fontRebuildPending = true);

        _onDrop = paths =>
        {
            _assets.Import(paths);
            GoTo(Page.Assets);
        };
        game.Window.FilesDropped += _onDrop;

        if (game is SceneGame sceneGame)
        {
            _scene = new SceneEditor(sceneGame, _settings, _toasts);
            _paused = false; // scene games start in edit mode; Play decides
            _scene.SelectionChanged += () =>
            {
                if (_scene.Selected is not null) _settings.SidePanelTab = 0;
            };
            RegisterCreateItems(_scene);
            _assets.PlacePrefabHandler = path =>
            {
                _scene.PlacePrefab(Path.GetRelativePath(Assets.Root, path).Replace('\\', '/'));
                GoTo(Page.Viewport);
            };
            _assets.OpenHandler = path =>
            {
                if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) { _scene.OpenScript(path); return true; }
                if (_scene.OpenPrefabAsset(path)) { GoTo(Page.Viewport); return true; }
                if (!_scene.OpenSceneAsset(path)) return false;
                GoTo(Page.Viewport);
                return true;
            };
        }
        Log.Logged += OnLogged;

        Log.Info(_scene is null
            ? "Editor ready. F1 hides/shows the editor; click the game to control it."
            : "Editor ready. Press Play (Ctrl+P) to run the scene; edit it in the Hierarchy and Inspector.");
    }

    /// <summary>Scripts, scenes and prefabs in the Assets page's right-click › New menu (inserted before the built-in shader).</summary>
    void RegisterCreateItems(SceneEditor scene)
    {
        var items = new List<AssetBrowser.CreateItem>();
        if (scene.ScriptsEnabled)
            items.Add(new("Script", Icon.Shader, Theme.Hex(0x4fbf8a), "NewScript",
                f => scene.ScriptFolderFor(f) == Path.GetFullPath(f).TrimEnd(Path.DirectorySeparatorChar)
                    ? "A C# component. It opens in your code editor; saving reloads it here."
                    : "A C# component. Scripts compile from Assets/Scripts, so it is saved there.",
                scene.CreateScriptAsset));
        items.Add(new("Scene", Icon.Cube, Theme.Hex(0x4f8ef7), "NewScene",
            _ => "An empty scene with a camera. It opens in the viewport (you'll be asked to save the current one).",
            (folder, name) =>
            {
                var path = scene.CreateSceneAsset(folder, name);
                GoTo(Page.Viewport);
                return path;
            }));
        items.Add(new("Prefab", Icon.Cube, SceneEditor.PrefabColor, "NewPrefab",
            _ => "A reusable entity, opened for editing. Add components to it, save, then place copies from + › Prefab. " +
                 "You can also right-click an entity in the Hierarchy › Create prefab.",
            (folder, name) =>
            {
                var path = scene.CreateEmptyPrefab(folder, name);
                GoTo(Page.Viewport);
                return path;
            }));
        _assets.CreateItems.InsertRange(0, items);
    }

    float ScaleSetting => EditorSettings.UiScales[Math.Clamp(_settings.UiScale, 0, EditorSettings.UiScales.Length - 1)];

    void OnLogged(LogLevel level, string message, DateTime time)
    {
        bool show = _settings.Toasts switch
        {
            0 => level != LogLevel.Trace,
            1 => level is LogLevel.Warn or LogLevel.Error,
            _ => false,
        };
        if (!show) return;
        var (title, kind) = level switch
        {
            LogLevel.Error => ("Error", ToastKind.Error),
            LogLevel.Warn => ("Warning", ToastKind.Warning),
            _ => ("Info", ToastKind.Info),
        };
        _toasts.Push(title, message, kind, level == LogLevel.Error ? 10 : 6);
    }

    void GoTo(Page page)
    {
        if (_page == page) return;
        _page = page;
        _settings.LastPage = (int)page;
        _settings.Save();
    }

    // ---------------------------------------------------------------- frame hooks

    public void BeginFrame(GameTime time)
    {
        if (_input.ConsumeToggle()) _visible = !_visible;
        _stats.Record(time);
        _toasts.Muted = _settings.Toasts == 2;

        var input = _game.Input;
        if (_visible)
        {
            // The game sees the mouse only over its image, and the keyboard only after it was clicked.
            bool modal = _settingsDialog.IsOpen;
            bool gameView = _scene is null || _scene.GameGetsInput;
            input.BlockMouse = !gameView || !_viewportHovered || modal;
            input.BlockKeyboard = !gameView || !_gameHasInput || modal || ImGui.GetIO().WantTextInput;
            _game.Viewport = new GameViewport(_viewportPos, _viewportSize);
        }
        else
        {
            input.BlockMouse = input.BlockKeyboard = false;
        }
        _scene?.PrepareFrame(_visible && _page == Page.Viewport, time.DeltaTime);
    }

    public bool ShouldUpdateGame()
    {
        if (!_visible || !_paused) return true;
        if (!_stepRequested) return false;
        _stepRequested = false;
        return true;
    }

    public void Render(Frame frame, Action<Frame> renderGame)
    {
        if (_fontRebuildPending)
        {
            _fontRebuildPending = false;
            Theme.LoadFonts(ScaleSetting);
            _renderer.RebuildFontAtlas();
            Theme.Apply(_settings);
        }

        var io = ImGui.GetIO();
        var (ww, wh) = _game.Window.Size;
        var (fw, fh) = _game.Window.FramebufferSize;
        io.DisplaySize = new Vector2(ww, wh);
        io.DisplayFramebufferScale = ww > 0 && wh > 0 ? new Vector2((float)fw / ww, (float)fh / wh) : Vector2.One;
        io.DeltaTime = MathF.Max(_game.Time.DeltaTime, 1e-4f);

        if (!_visible)
        {
            ImGui.NewFrame();
            ImGui.EndFrame();
            renderGame(frame);
            return;
        }

        // 1. The game, into the viewport's offscreen target (sized from last frame's layout). Skipped on other pages.
        int tw = (int)(_viewportSize.X * io.DisplayFramebufferScale.X);
        int th = (int)(_viewportSize.Y * io.DisplayFramebufferScale.Y);
        if (_page == Page.Viewport && tw > 0 && th > 0)
        {
            EnsureViewportTarget(tw, th);
            frame.SetTarget(_viewportTarget);
            renderGame(frame);
            frame.SetTarget(null);
        }

        // 2. The editor, onto the window.
        ImGui.NewFrame();
        DrawEditor();
        ImGui.Render();
        using var pass = frame.BeginPass(Color.FromSrgb(0x18, 0x18, 0x1b));
        _renderer.Render(pass, ImGui.GetDrawData(), fw, fh);
    }

    void EnsureViewportTarget(int width, int height)
    {
        if (_viewportTarget is { } t && t.Width == width && t.Height == height) return;
        if (_viewportTarget is not null)
        {
            _renderer.Unregister(_viewportTarget.Color);
            _viewportTarget.Dispose();
        }
        _viewportTarget = new RenderTarget(_game.Graphics, width, height, "editor viewport");
        _viewportTextureId = _renderer.GetTextureId(_viewportTarget.Color);
    }

    // ---------------------------------------------------------------- shell

    float TopBarHeight => Theme.S(48);
    float SidebarWidth => _settings.SidebarCollapsed ? Theme.S(60) : Theme.S(248);

    void DrawEditor()
    {
        _assets.Update();
        HandleShortcuts();

        var display = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(Vector2.Zero);
        ImGui.SetNextWindowSize(display);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Theme.Chrome);
        ImGui.Begin("##shell", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings |
                               ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoNav);
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(3);

        DrawTopBar(display.X);
        DrawSidebar(display.Y);
        DrawCanvas(display);
        _settingsDialog.Draw(_game, _assets.Root);
        _scene?.DrawDialogs();

        // A click anywhere outside the game image gives the keyboard back to the editor.
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !_viewportHovered) _gameHasInput = false;
        ImGui.End();

        _toasts.Draw(display - new Vector2(Theme.S(20), Theme.S(20)));
        _scene?.EndFrame();
    }

    void HandleShortcuts()
    {
        var io = ImGui.GetIO();
        if (io.WantTextInput || _settingsDialog.IsOpen || ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId)) return;
        if (_scene is { } se && !(se.GameGetsInput && _gameHasInput)) HandleSceneShortcuts(se, io);
        if (!io.KeyCtrl) return;
        if (ImGui.IsKeyPressed(ImGuiKey.Comma, false)) _settingsDialog.Open();
        if (ImGui.IsKeyPressed(ImGuiKey.P, false))
        {
            if (_scene is { } s2)
            {
                // Scene games: Ctrl+P enters/leaves play mode, Ctrl+Shift+P pauses.
                if (io.KeyShift) { if (s2.IsPlaying) _paused = !_paused; }
                else TogglePlay(s2);
            }
            else if (io.KeyShift) { _paused = true; _stepRequested = true; }
            else _paused = !_paused;
        }
        for (int i = 0; i < Pages.Length; i++)
            if (ImGui.IsKeyPressed(ImGuiKey._1 + i, false)) GoTo(Pages[i].Page);
    }

    void HandleSceneShortcuts(SceneEditor se, ImGuiIOPtr io)
    {
        if (io.KeyCtrl)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.S, false)) se.Save();
            if (ImGui.IsKeyPressed(ImGuiKey.Z, false)) { if (io.KeyShift) se.Redo(); else se.Undo(); }
            if (ImGui.IsKeyPressed(ImGuiKey.Y, false)) se.Redo();
            if (ImGui.IsKeyPressed(ImGuiKey.D, false) && _page == Page.Viewport && se.Selected is { } d) se.Duplicate(d);
            return;
        }
        if (_page != Page.Viewport || se.GizmoDragging) return;
        if (!io.KeyShift && !io.KeyAlt && se.SceneView)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.W, false)) se.SetTool(0);
            if (ImGui.IsKeyPressed(ImGuiKey.E, false)) se.SetTool(1);
            if (ImGui.IsKeyPressed(ImGuiKey.R, false)) se.SetTool(2);
            if (ImGui.IsKeyPressed(ImGuiKey.X, false)) { _settings.GizmoLocal = !_settings.GizmoLocal; _settings.Save(); }
        }
        if (se.Selected is not { } e) return;
        if (ImGui.IsKeyPressed(ImGuiKey.Delete, false)) se.Delete(e);
        if (ImGui.IsKeyPressed(ImGuiKey.F, false)) se.Frame(e);
    }

    void TogglePlay(SceneEditor se)
    {
        if (se.IsPlaying)
        {
            se.Stop();
            _paused = false;
            _gameHasInput = false;
        }
        else
        {
            se.Play();
            _paused = _settings.StartPaused;
            _gameHasInput = true;
            GoTo(Page.Viewport);
        }
    }

    void DrawTopBar(float width)
    {
        var dl = ImGui.GetWindowDrawList();
        float h = TopBarHeight;
        float cy = h / 2;

        // Logo and title.
        Icons.Draw(dl, Icon.Cube, new Vector2(Theme.S(28), cy), Theme.S(18), Theme.U32(Theme.Text));
        ImGui.PushFont(Theme.Medium);
        float th = ImGui.GetTextLineHeight();
        dl.AddText(new Vector2(Theme.S(46), cy - th / 2), Theme.U32(Theme.Text), "Ephir");
        float x = Theme.S(46) + ImGui.CalcTextSize("Ephir").X + Theme.S(8);
        ImGui.PopFont();
        ImGui.PushFont(Theme.Regular);
        var gameLabel = "/  " + SettingsDialog.GameName(_game);
        dl.AddText(new Vector2(x, cy - ImGui.GetTextLineHeight() / 2), Theme.U32(Theme.TextMuted), gameLabel);
        x += ImGui.CalcTextSize(gameLabel).X + Theme.S(10);
        ImGui.PopFont();

        ImGui.SetCursorPos(new Vector2(x, cy - Theme.S(14)));
        if (W.IconButton("##togglesidebar", Icon.Sidebar, _settings.SidebarCollapsed ? "Expand sidebar" : "Collapse sidebar"))
        {
            _settings.SidebarCollapsed = !_settings.SidebarCollapsed;
            _settings.Save();
        }

        // Right side, laid out from the right edge: settings, play/pause, step, status.
        float right = width - Theme.S(14);
        right -= Theme.S(28);
        ImGui.SetCursorPos(new Vector2(right, cy - Theme.S(14)));
        if (W.IconButton("##settings", Icon.Gear, "Settings (Ctrl+,)")) _settingsDialog.Open();

        if (_scene is { } se)
        {
            // Scene games: Play enters play mode; while playing, Stop restores the scene and a separate button pauses.
            var label = se.IsPlaying ? "Stop" : "Play";
            right -= PillWidth(label, icon: true) + Theme.S(10);
            ImGui.SetCursorPos(new Vector2(right, cy - Theme.S(14)));
            if (W.Pill("##play", label, se.IsPlaying ? Icon.Stop : Icon.Play, primary: true, height: Theme.S(28),
                    fill: se.IsPlaying ? Theme.Mix(Theme.Danger, Theme.Chrome, 0.15f) : null))
                TogglePlay(se);
            if (ImGui.IsItemHovered()) W.Tooltip(se.IsPlaying ? "Stop and restore the scene (Ctrl+P)" : "Play the scene (Ctrl+P)");
            if (se.IsPlaying)
            {
                right -= Theme.S(28) + Theme.S(6);
                ImGui.SetCursorPos(new Vector2(right, cy - Theme.S(14)));
                if (W.IconButton("##pause", _paused ? Icon.Play : Icon.Pause, _paused ? "Resume (Ctrl+Shift+P)" : "Pause (Ctrl+Shift+P)", active: _paused))
                    _paused = !_paused;
            }
        }
        else
        {
            var playLabel = _paused ? "Play" : "Pause";
            right -= PillWidth(playLabel, icon: true) + Theme.S(10);
            ImGui.SetCursorPos(new Vector2(right, cy - Theme.S(14)));
            if (W.Pill("##play", playLabel, _paused ? Icon.Play : Icon.Pause, primary: true, height: Theme.S(28))) _paused = !_paused;
            if (ImGui.IsItemHovered()) W.Tooltip("Ctrl+P");
        }

        if (_paused)
        {
            right -= Theme.S(28) + Theme.S(6);
            ImGui.SetCursorPos(new Vector2(right, cy - Theme.S(14)));
            if (W.IconButton("##step", Icon.Step, "Step one frame (Ctrl+Shift+P)")) _stepRequested = true;
        }

        if (_settings.ShowFpsInTopBar)
        {
            var status = $"{_game.Time.Fps:0} fps  ·  {_game.Graphics.AdapterName}";
            ImGui.PushFont(Theme.Small);
            right -= ImGui.CalcTextSize(status).X + Theme.S(24) + Theme.S(10);
            ImGui.PopFont();
            ImGui.SetCursorPos(new Vector2(right, cy - Theme.S(13)));
            W.StatusPill(status);
        }
    }

    static float PillWidth(string label, bool icon)
    {
        ImGui.PushFont(Theme.Small);
        float w = ImGui.CalcTextSize(label).X + (icon ? Theme.S(18) : 0) + Theme.S(26);
        ImGui.PopFont();
        return w;
    }

    void DrawSidebar(float height)
    {
        float top = TopBarHeight;
        float width = SidebarWidth;
        ImGui.SetCursorPos(new Vector2(0, top));
        float pad = Theme.S(10);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(pad, Theme.S(4)));
        ImGui.BeginChild("##sidebar", new Vector2(width, height - top), ImGuiChildFlags.AlwaysUseWindowPadding,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (_settings.SidebarCollapsed) DrawRail(height - top);
        else DrawFullSidebar(height - top);
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    void DrawFullSidebar(float height)
    {
        if (W.OutlineButton("##import", Icon.Import, "Import assets", ImGui.GetContentRegionAvail().X))
        {
            GoTo(Page.Assets);
            _toasts.Push("Import assets", $"Drag files or folders from your file manager onto this window. They are copied into {_assets.Relative(_assets.CurrentFolder)}.");
        }
        W.Spacing(10);

        var (warnings, errors) = _console.Counts();
        foreach (var (page, icon, name) in Pages)
        {
            if (W.NavItem($"##page{page}", icon, name, _page == page)) GoTo(page);
            if (page == Page.Console && warnings + errors > 0)
            {
                var min = ImGui.GetItemRectMin();
                var max = ImGui.GetItemRectMax();
                var label = errors > 0 ? errors.ToString() : warnings.ToString();
                ImGui.PushFont(Theme.Small);
                var ts = ImGui.CalcTextSize(label);
                var size = new Vector2(MathF.Max(ts.X + Theme.S(12), Theme.S(20)), Theme.S(18));
                var p = new Vector2(max.X - size.X - Theme.S(8), (min.Y + max.Y - size.Y) / 2);
                var color = errors > 0 ? Theme.Danger : Theme.Warning;
                var dl = ImGui.GetWindowDrawList();
                dl.AddRectFilled(p, p + size, Theme.U32(color with { W = 0.18f }), size.Y / 2);
                dl.AddText(p + (size - ts) / 2, Theme.U32(color), label);
                ImGui.PopFont();
            }
        }

        W.Spacing(10);
        W.Caption("Asset folders");
        W.Spacing(2);
        float footer = Theme.S(48);
        float treeHeight = height - ImGui.GetCursorPosY() - footer;
        if (treeHeight > Theme.S(40))
        {
            ImGui.BeginChild("##tree", new Vector2(0, treeHeight));
            if (_assets.DrawSidebarTree()) GoTo(Page.Assets);
            ImGui.EndChild();
        }

        ImGui.SetCursorPosY(height - footer + Theme.S(6));
        if (W.NavItem("##opensettings", Icon.Gear, "Settings", false, dimUnselected: true)) _settingsDialog.Open();
    }

    void DrawRail(float height)
    {
        float s = Theme.S(36);
        float x = (SidebarWidth - s) / 2 - Theme.S(10);
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + x);
        if (W.IconButton("##import", Icon.Import, "Import assets", s))
        {
            GoTo(Page.Assets);
            _toasts.Push("Import assets", "Drag files or folders from your file manager onto this window.");
        }
        W.Spacing(10);
        foreach (var (page, icon, name) in Pages)
        {
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + x);
            if (W.IconButton($"##page{page}", icon, name, s, active: _page == page)) GoTo(page);
        }
        ImGui.SetCursorPos(new Vector2(ImGui.GetCursorPosX() + x, height - s - Theme.S(12)));
        if (W.IconButton("##opensettings", Icon.Gear, "Settings", s)) _settingsDialog.Open();
    }

    void DrawCanvas(Vector2 display)
    {
        var min = new Vector2(SidebarWidth, TopBarHeight);
        var size = display - min - new Vector2(Theme.S(8), Theme.S(8));
        if (size.X < 50 || size.Y < 50)
        {
            _viewportHovered = false;
            return;
        }

        bool viewport = _page == Page.Viewport;
        var pad = viewport ? new Vector2(Theme.D(16), Theme.D(14)) : new Vector2(Theme.D(32), Theme.D(26));
        ImGui.SetCursorPos(min);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, pad);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, Theme.S(12));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Canvas);
        ImGui.PushStyleColor(ImGuiCol.Border, _scene is { IsPlaying: true } ? Theme.Accent with { W = 0.55f } : Theme.BorderSubtle);
        ImGui.BeginChild("##canvas", size, ImGuiChildFlags.Borders | ImGuiChildFlags.AlwaysUseWindowPadding,
            viewport ? ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse : ImGuiWindowFlags.None);
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(2);

        if (!viewport)
        {
            _viewportHovered = false;
            _gameHasInput = false;
        }

        switch (_page)
        {
            case Page.Viewport: DrawViewportPage(); break;
            case Page.Assets: _assets.DrawPage(); break;
            case Page.Console: _console.DrawPage(); break;
            case Page.Input: _inputPage.DrawPage(); break;
            case Page.Stats: _stats.DrawPage(_game, _viewportSize * ImGui.GetIO().DisplayFramebufferScale); break;
        }
        ImGui.EndChild();
    }

    // ---------------------------------------------------------------- viewport page

    void DrawViewportPage()
    {
        _scene?.DrawToolbar();
        if (_scene is not null) W.Spacing(4);

        float total = ImGui.GetContentRegionAvail().X;
        bool rail = _settings.ShowSidePanel && total > Theme.S(700);
        bool hierarchy = _scene is not null && _settings.ShowHierarchy && total > Theme.S(900);
        float railWidth = rail ? Theme.S(330) : 0;
        float treeWidth = hierarchy ? Theme.S(250) : 0;
        float gap = Theme.S(12);
        float height = ImGui.GetContentRegionAvail().Y;

        if (hierarchy)
        {
            BeginPanel("##hierarchy", new Vector2(treeWidth, height));
            _scene!.DrawHierarchy();
            EndPanel();
            ImGui.SameLine(0, gap);
        }

        // The game image. An invisible button owns the area so clicks and drags go to the game (or the scene editor).
        var pos = ImGui.GetCursorScreenPos();
        var avail = Vector2.Max(new Vector2(total - railWidth - treeWidth - (rail ? gap : 0) - (hierarchy ? gap : 0), height), Vector2.One);
        ImGui.InvisibleButton("##game", avail,
            ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        _viewportHovered = ImGui.IsItemHovered();
        if (ImGui.IsItemActivated() && (_scene is null || _scene.GameGetsInput)) _gameHasInput = true;
        _viewportPos = pos;
        _viewportSize = avail;
        var after = ImGui.GetCursorScreenPos();
        _scene?.HandleViewportInput(pos, avail, _viewportHovered);
        ImGui.SetCursorScreenPos(after);

        var dl = ImGui.GetWindowDrawList();
        float r = Theme.S(10);
        if (_viewportTarget is not null)
            dl.AddImageRounded(_viewportTextureId, pos, pos + avail, Vector2.Zero, Vector2.One, 0xFFFFFFFF, r);
        _scene?.DrawGizmo(pos, avail);
        bool gameInput = _gameHasInput && (_scene is null || _scene.GameGetsInput);
        bool outline = gameInput && _settings.ShowInputOutline;
        dl.AddRect(pos, pos + avail, Theme.U32(outline ? Theme.Accent : Theme.Border), r, ImDrawFlags.None, outline ? 1.5f : 1f);

        // Overlays: resolution and input hint at the bottom-left, paused badge at the top-right.
        ImGui.PushFont(Theme.Small);
        var res = _viewportTarget is null ? "" : $"{_viewportTarget.Width} × {_viewportTarget.Height}";
        string hint;
        if (_scene is { } se && !se.GameGetsInput)
            hint = se.SceneView
                ? $"{res}  ·  Scene view  ·  W move · E rotate · R scale · right-drag pan · wheel zoom"
                : $"{res}  ·  Game view  ·  {(se.IsPlaying ? "switch to Game to play" : "press Play to run")}";
        else hint = gameInput ? $"{res}  ·  game has input" : $"{res}  ·  click to control the game";
        OverlayChip(dl, pos + new Vector2(Theme.S(12), avail.Y - Theme.S(12)), hint, Theme.TextSecondary, anchorBottom: true);
        bool showPaused = _paused && (_scene is null || _scene.IsPlaying);
        if (showPaused && _settings.ShowPausedBadge)
        {
            var ts = ImGui.CalcTextSize("Paused");
            OverlayChip(dl, pos + new Vector2(avail.X - ts.X - Theme.S(40), Theme.S(12)), "Paused", Theme.Warning, anchorBottom: false, dot: true);
        }
        ImGui.PopFont();

        if (!rail) return;
        ImGui.SameLine(0, gap);
        BeginPanel("##rail", new Vector2(railWidth, height));
        var tabs = RailTabs();
        int tab = Math.Clamp(_settings.SidePanelTab, 0, tabs.Length - 1);
        if (W.Segmented("##railtabs", tabs.Select(t => t.Name).ToArray(), ref tab))
        {
            _settings.SidePanelTab = tab;
            _settings.Save();
        }
        W.Spacing(10);
        ImGui.BeginChild("##railbody", Vector2.Zero);
        tabs[tab].Draw();
        ImGui.EndChild();
        EndPanel();
    }

    (string Name, Action Draw)[] RailTabs()
    {
        var game = ("Game", (Action)DrawGamePanel);
        var asset = (_scene is null ? "Inspector" : "Asset", (Action)(() => _assets.DrawInspector(showClose: false)));
        var stats = ("Stats", (Action)(() => _stats.DrawCompact(_game, _viewportSize * ImGui.GetIO().DisplayFramebufferScale)));
        if (_scene is null) return [game, asset, stats];
        var inspector = ("Inspector", (Action)_scene.DrawInspector);
        return _game is IEditorPanel ? [inspector, asset, stats, game] : [inspector, asset, stats];
    }

    void DrawGamePanel()
    {
        if (_game is IEditorPanel panel)
        {
            ImGui.PushFont(Theme.Regular);
            ImGui.PushItemWidth(-Theme.S(110));
            panel.DrawEditorPanel();
            ImGui.PopItemWidth();
            ImGui.PopFont();
        }
        else
        {
            W.Text("No game settings", Theme.Text, Theme.Medium);
            W.Wrapped("Implement IEditorPanel on your game to show its controls here.", Theme.TextMuted, ImGui.GetContentRegionAvail().X);
        }
    }

    static void BeginPanel(string id, Vector2 size)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Surface);
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.Border);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.D(12), Theme.D(12)));
        ImGui.BeginChild(id, size, ImGuiChildFlags.Borders | ImGuiChildFlags.AlwaysUseWindowPadding, ImGuiWindowFlags.NoScrollbar);
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(2);
    }

    static void EndPanel() => ImGui.EndChild();

    static void OverlayChip(ImDrawListPtr dl, Vector2 at, string text, Vector4 color, bool anchorBottom, bool dot = false)
    {
        var ts = ImGui.CalcTextSize(text);
        float dotSpace = dot ? Theme.S(14) : 0;
        var size = new Vector2(ts.X + dotSpace + Theme.S(20), ts.Y + Theme.S(10));
        var min = anchorBottom ? at - new Vector2(0, size.Y) : at;
        dl.AddRectFilled(min, min + size, Theme.U32(new Vector4(0.06f, 0.06f, 0.07f, 0.78f)), size.Y / 2);
        if (dot) dl.AddCircleFilled(min + new Vector2(Theme.S(14), size.Y / 2), Theme.S(3.5f), Theme.U32(color));
        dl.AddText(min + new Vector2(Theme.S(10) + dotSpace, Theme.S(5)), Theme.U32(color), text);
    }

    public void Dispose()
    {
        if (_renderer is null) return;
        Log.Logged -= OnLogged;
        _game.Window.FilesDropped -= _onDrop;
        _game.Input.BlockMouse = _game.Input.BlockKeyboard = false;
        _scene?.Dispose();
        _assets.Dispose();
        _console.Dispose();
        _input.Dispose();
        if (_viewportTarget is not null)
        {
            _renderer.Unregister(_viewportTarget.Color);
            _viewportTarget.Dispose();
        }
        _renderer.Dispose();
        ImGui.DestroyContext();
        _renderer = null!;
    }
}
