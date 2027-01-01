using System.Numerics;
using Ephir.Editor.ImGuiBackend;
using Ephir.Editor.Panels;
using Ephir.Editor.SceneEditing;
using Ephir.Editor.Ui;
using Ephir.Graphics;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using ImGuiNET;

namespace Ephir.Editor;

/// <summary>
/// The Ephir editor, laid out like an IDE: the running game in the middle and tool windows (hierarchy, inspector, assets,
/// console and more) docked around it, all visible at once. F1 shows or hides the editor.
/// </summary>
/// <example><code>
/// using var game = new MyGame { Overlay = new EditorOverlay() };
/// game.Run();
/// </code></example>
public sealed unsafe partial class EditorOverlay : IGameOverlay
{
    EphirGame _game = null!;
    readonly EditorSettings _settings = EditorSettings.Load();
    ImGuiRenderer _renderer = null!;
    ImGuiInput _input = null!;
    Toasts _toasts = null!;
    AssetBrowser _assets = null!;
    ConsolePanel _console = null!;
    StatsPanel _stats = null!;
    SettingsDialog _settingsDialog = null!;
    InputPanel _inputPage = null!;
    PhysicsPanel _physicsPage = null!;
    AnimationPanel _animation = null!;
    BuildPanel? _buildPage;
    SceneEditor? _scene;
    Action<string[]> _onDrop = null!;

    RenderTarget? _viewportTarget;
    nint _viewportTextureId;
    Vector2 _viewportPos, _viewportSize = new(960, 540);
    bool _viewportHovered, _gameHasInput;

    bool _visible = true, _paused, _stepRequested, _fontRebuildPending;

    public void Attach(EphirGame game)
    {
        _game = game;
        _visible = _settings.ShowEditorOnLaunch;
        _paused = _settings.StartPaused;
        CreateRenderer(game);
        _input = new ImGuiInput(game.Input.Raw);
        _toasts = new Toasts { Muted = _settings.Toasts == 2 };
        _inputPage = new InputPanel(game.Input, _toasts);
        _physicsPage = new PhysicsPanel(_toasts, settings =>
        {
            if (_scene is not { } s) return;
            settings.ApplyTo(s.Scene.Physics);
            settings.ApplyTo(s.Scene.Physics2D);
        });
        _assets = new AssetBrowser(game.Graphics, _renderer, _settings, _toasts, Assets.Root) { Audio = game.Audio };
        _console = new ConsolePanel();
        _stats = new StatsPanel();

        _onDrop = paths =>
        {
            _assets.Import(paths);
            OpenTool(AssetsTool);
        };
        game.Window.FilesDropped += _onDrop;

        if (game is SceneGame sceneGame)
        {
            _scene = new SceneEditor(sceneGame, _settings, _toasts);
            _scene.TimelineRequested += () => OpenTool(TimelineTool);
            _scene.AnimationRequested += path => OpenAnimation(Assets.Path(path));
            _scene.MaterialRequested += path => _assets.Select(Assets.Path(path));
            _assets.AssetField = (id, extensions, current) => _scene.AssetPicker(id, new AssetAttribute(extensions), ref current) ? current : null;
            _assets.ShaderError = sceneGame.Renderer.Materials.ErrorOf;
            _animation = new AnimationPanel(_assets.ImageFor, () => _scene.AssetFiles([".png", ".jpg", ".jpeg", ".bmp", ".tga"]))
            {
                LiveClip = path => _scene.IsPlaying && SceneEditor.AnimatorOf(_scene.Selected) is { } a && a.Animation == path ? a.CurrentClip : null,
                Selection = () =>
                {
                    if (_assets.Selected is { } file)
                        return (file, file.EndsWith(".anim", StringComparison.OrdinalIgnoreCase) ? file : null);
                    var animation = SceneEditor.AnimatorOf(_scene.Selected)?.Animation;
                    return ((_scene.SelectedId, animation), string.IsNullOrWhiteSpace(animation) ? null : Assets.Path(animation));
                },
            };
            _buildPage = new BuildPanel(_toasts, start =>
            {
                if (_scene.IsPlaying) _toasts.Push("Stop the game to build", "A build uses the scenes as they are saved.", ToastKind.Warning, 4);
                else _scene.WhenSaved(start);
            }, () => _settingsDialog.Open(SettingsDialog.Page.Game));
            _paused = false; // scene games start in edit mode; Play decides
            _scene.SelectionChanged += _assets.ClearSelection; // the inspector shows what was picked last
            RegisterCreateItems(_scene);
            _assets.EntityDropHandler = folder =>
            {
                if (_scene.AcceptEntity() is { } dropped) _scene.CreatePrefab(dropped, Path.GetRelativePath(Assets.Root, folder).Replace('\\', '/'));
            };
            _scene.DraggedAsset = () => _assets.Dragged is { } path ? Path.GetRelativePath(Assets.Root, path).Replace('\\', '/') : null;
            _assets.PlacePrefabHandler = path =>
            {
                _scene.PlacePrefab(Path.GetRelativePath(Assets.Root, path).Replace('\\', '/'));
                _focus = null;
            };
            _assets.PrefabVariantHandler = path =>
            {
                _scene.CreateVariant(Path.GetRelativePath(Assets.Root, path).Replace('\\', '/'));
                _focus = null;
            };
            _assets.OpenHandler = path =>
            {
                if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) { _scene.OpenScript(path); return true; }
                if (path.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)) { OpenAnimation(path); return true; }
                if (_scene.OpenPrefabAsset(path)) { _focus = null; return true; }
                if (!_scene.OpenSceneAsset(path)) return false;
                _focus = null;
                return true;
            };
        }
        var project = new ProjectSettings(_toasts, _scene is null ? null : _scene.AssetFiles, _scene is null ? null : _physicsPage);
        _settingsDialog = new SettingsDialog(_settings, _toasts, project,
            onStyleChanged: () => Theme.Apply(_settings),
            onScaleChanged: () => _fontRebuildPending = true,
            onLayoutReset: RegisterTools);
        CreateTools();
        Log.Logged += OnLogged;
        RememberProject();

        Log.Info(_scene is null
            ? "Editor ready. F1 hides/shows the editor; click the game to control it."
            : "Editor ready. Press Play (Ctrl+P) to run the scene; edit it in the Hierarchy and Inspector.");
    }

    /// <summary>Puts the game on the Project Hub's list, so projects opened with <c>dotnet run</c> show up there too.</summary>
    static void RememberProject()
    {
        if (!Assets.IsSourceFolder) return;
        var folder = Path.GetDirectoryName(Path.GetFullPath(Assets.Root));
        if (folder is null) return;
        Task.Run(() =>
        {
            try { new Build.ProjectList().Touch(Build.GameProject.Open(folder)); }
            catch (Exception e) when (e is Build.BuildException or IOException or UnauthorizedAccessException) { } // not a usual project: nothing to list
        });
    }

    /// <summary>ImGui and its fonts: at the first splash frame, or in <see cref="Attach"/> without a splash.</summary>
    void CreateRenderer(EphirGame game)
    {
        if (_renderer is not null) return;
        ImGui.CreateContext();
        var io = ImGui.GetIO();
        io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset;
        io.NativePtr->IniFilename = null; // the layout is fixed; preferences live in EditorSettings

        Theme.LoadFonts(ScaleSetting);
        Theme.Apply(_settings);

        _renderer = new ImGuiRenderer(game.Graphics);
        _renderer.RebuildFontAtlas();
    }

    void OpenAnimation(string path)
    {
        _animation.Open(path);
        OpenTool(AnimationTool);
    }

    /// <summary>Scripts, scenes and prefabs in the Assets panel's right-click › New menu (inserted before the built-in shader).</summary>
    void RegisterCreateItems(SceneEditor scene)
    {
        var items = new List<AssetBrowser.CreateItem>();
        if (scene.ScriptsEnabled)
            items.Add(new("Script", Icon.Script, Theme.Hex(0x4fbf8a), "NewScript",
                f => scene.ScriptFolderFor(f) == Path.GetFullPath(f).TrimEnd(Path.DirectorySeparatorChar)
                    ? "A C# component. It opens in your code editor; saving reloads it here."
                    : "A C# component. Scripts compile from Assets/Scripts, so it is saved there.",
                scene.CreateScriptAsset));
        items.Add(new("Scene", Icon.Scene, Theme.Hex(0x4f8ef7), "NewScene",
            _ => "An empty scene with a camera. It opens in the viewport (you'll be asked to save the current one).",
            (folder, name) =>
            {
                var path = scene.CreateSceneAsset(folder, name);
                _focus = null;
                return path;
            }));
        items.Add(new("Prefab", Icon.Prefab, SceneEditor.PrefabColor, "NewPrefab",
            _ => "A reusable entity, opened for editing. Add components to it, save, then place copies from + › Prefab. " +
                 "You can also right-click an entity in the Hierarchy › Create prefab.",
            (folder, name) =>
            {
                var path = scene.CreateEmptyPrefab(folder, name);
                _focus = null;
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

    // ---------------------------------------------------------------- splash

    SplashScreen? _splash;

    public (int Width, int Height)? SplashSize => _settings.ShowEditorOnLaunch ? SplashScreen.SizeFor(ScaleSetting) : null;
    public bool IsLoading { get; private set; }

    public void Loading(EphirGame game, string step, float progress)
    {
        CreateRenderer(game);
        _splash ??= new SplashScreen(game.Graphics, _renderer);
        IsLoading = true;
        game.Window.PollEvents(); // keeps the OS from calling the window unresponsive
        // The surface may need a second try right after the window opened.
        for (int i = 0; i < 3; i++)
        {
            if (!game.Graphics.TryBeginFrame(out var frame)) continue;
            _splash.Draw(frame, game.Window, step, progress, 0);
            game.Graphics.EndFrame();
            return;
        }
    }

    bool _closing;

    /// <summary>Asks about unsaved changes before the window closes.</summary>
    public bool AllowClose()
    {
        if (_closing || IsLoading || _scene is not { HasUnsavedChanges: true } scene) return true;
        _visible = true; // the question is drawn by the editor
        scene.WhenAllSaved(() =>
        {
            _closing = true;
            _game.Exit();
        });
        return false;
    }

    // ---------------------------------------------------------------- frame hooks

    public void BeginFrame(GameTime time)
    {
        if (IsLoading)
        {
            _input.ConsumeToggle();
            _scene?.PrepareFrame(true, time.DeltaTime); // compiles the scripts and swaps them in
            IsLoading = _scene is { ScriptStatus: Scripting.ScriptStatus.Compiling };
            if (IsLoading) return;
            _splash?.Dispose();
            _splash = null;
        }
        if (_input.ConsumeToggle()) _visible = !_visible;
        SyncWindows();
        _stats.Record(time);
        _toasts.Muted = _settings.Toasts == 2;
        _buildPage?.Finish();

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
        if (_scene is { } scene)
        {
            scene.TimelineOpen = _visible && Layout.IsOpen(TimelineTool);
            scene.PrepareFrame(_visible, time.DeltaTime);
        }
    }

    public bool ShouldUpdateGame()
    {
        if (IsLoading) return false;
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

        if (_splash is { } splash)
        {
            splash.Draw(frame, _game.Window, "Compiling scripts", 0.65f, _game.Time.UnscaledDeltaTime);
            return;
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

        // 1. The game, into the viewport's offscreen target (sized from last frame's layout).
        int tw = (int)(_viewportSize.X * io.DisplayFramebufferScale.X);
        int th = (int)(_viewportSize.Y * io.DisplayFramebufferScale.Y);
        if (tw > 0 && th > 0)
        {
            EnsureViewportTarget(tw, th);
            frame.SetTarget(_viewportTarget);
            using (_scene?.PoseTimeline()) renderGame(frame);
            frame.SetTarget(null);
        }

        // 2. The editor, onto the window.
        ImGui.NewFrame();
        DrawEditor();
        ImGui.Render();
        using (var pass = frame.BeginPass(Color.FromSrgb(0x07, 0x07, 0x08)))
            _renderer.Render(pass, ImGui.GetDrawData(), fw, fh);

        // 3. Tools in windows of their own, each a frame of its own.
        RenderWindows();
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

    float TopBarHeight => Theme.S(44);
    float StatusBarHeight => Theme.S(26);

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
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Theme.Canvas);
        ImGui.Begin("##shell", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings |
                               ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoNav);
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(3);

        DrawTopBar(display.X);
        DrawWorkspace(new Vector2(0, TopBarHeight), display - new Vector2(0, StatusBarHeight));
        DrawStatusBar(display);
        _assets.DrawPopups();
        _settingsDialog.Draw(_game, _assets.Root);
        _scene?.DrawDialogs();

        // A click anywhere outside the game image gives the keyboard back to the editor.
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !_viewportHovered) _gameHasInput = false;
        ImGui.End();

        _toasts.Draw(_viewportPos + _viewportSize - new Vector2(Theme.S(12), Theme.S(12))); // over the viewport, not the panels
        _scene?.EndFrame();
        _input.UpdateCursor(_scene is null ? _gameHasInput : _scene.GameGetsInput && _viewportHovered);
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
        if (io.KeyShift && ImGui.IsKeyPressed(ImGuiKey.M, false)) ToggleAllTools();
        for (int i = 0; i < Math.Min(_tools.Count, 9); i++) // Ctrl+1 … Ctrl+9
            if (ImGui.IsKeyPressed(ImGuiKey._1 + i, false)) ToggleTool(_tools[i].Id);
    }

    void HandleSceneShortcuts(SceneEditor se, ImGuiIOPtr io)
    {
        // Not while working in the assets, the console an inspected file or the input panel (which records key presses).
        bool sceneKeys = _focus is null or Hierarchy || _focus == Inspector && _assets.Selected is null;
        if (io.KeyCtrl)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.S, false)) se.Save();
            if (_focus == AnimationTool) // it edits a file with a history of its own
            {
                bool z = ImGui.IsKeyPressed(ImGuiKey.Z, false);
                if (z && !io.KeyShift) _animation.Undo();
                if (z && io.KeyShift || ImGui.IsKeyPressed(ImGuiKey.Y, false)) _animation.Redo();
                return;
            }
            if (_focus == Inspector && _assets.Selected is not null) // a material there has a history of its own too
            {
                bool z = ImGui.IsKeyPressed(ImGuiKey.Z, false), y = ImGui.IsKeyPressed(ImGuiKey.Y, false);
                if (z && !io.KeyShift && _assets.Undo() || (y || z && io.KeyShift) && _assets.Redo()) return;
            }
            if (ImGui.IsKeyPressed(ImGuiKey.Z, false)) { if (io.KeyShift) se.Redo(); else se.Undo(); }
            if (ImGui.IsKeyPressed(ImGuiKey.Y, false)) se.Redo();
            if (ImGui.IsKeyPressed(ImGuiKey.D, false) && sceneKeys && se.Selected is not null) se.DuplicateSelection();
            if (ImGui.IsKeyPressed(ImGuiKey.C, false) && sceneKeys && se.Selected is not null && !ImGui.GetIO().WantTextInput) se.CopySelection();
            if (ImGui.IsKeyPressed(ImGuiKey.V, false) && sceneKeys && !ImGui.GetIO().WantTextInput) se.Paste();
            return;
        }
        if (_focus == TimelineTool && ImGui.IsKeyPressed(ImGuiKey.Delete, false)) se.DeleteTimelineKey();
        if (!sceneKeys || se.GizmoDragging || se.Flying) return; // WASD/QE fly the camera while the right button is held
        if (!io.KeyShift && !io.KeyAlt && se.SceneView)
        {
            if (ImGui.IsKeyPressed(ImGuiKey.W, false)) se.SetTool(0);
            if (ImGui.IsKeyPressed(ImGuiKey.E, false)) se.SetTool(1);
            if (ImGui.IsKeyPressed(ImGuiKey.R, false)) se.SetTool(2);
            if (ImGui.IsKeyPressed(ImGuiKey.C, false)) se.SetTool(3);
            if (ImGui.IsKeyPressed(ImGuiKey.X, false)) { _settings.GizmoLocal = !_settings.GizmoLocal; _settings.Save(); }
        }
        if (se.Selected is not { } e) return;
        if (ImGui.IsKeyPressed(ImGuiKey.Delete, false)) se.DeleteSelection();
        if (ImGui.IsKeyPressed(ImGuiKey.F, false) || ImGui.IsKeyPressed(ImGuiKey.KeypadDecimal, false)) se.Frame(e);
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
            _focus = null;
        }
    }

    void DrawTopBar(float width)
    {
        var dl = ImGui.GetWindowDrawList();
        float h = TopBarHeight;
        float cy = h / 2;

        // Logo and title.
        Icons.Draw(dl, Icon.Logo, new Vector2(Theme.S(28), cy), Theme.S(18), Theme.U32(Theme.Text));
        ImGui.PushFont(Theme.Medium);
        float th = ImGui.GetTextLineHeight();
        dl.AddText(new Vector2(Theme.S(46), cy - th / 2), Theme.U32(Theme.Text), "Ephir");
        float x = Theme.S(46) + ImGui.CalcTextSize("Ephir").X + Theme.S(8);
        ImGui.PopFont();
        ImGui.PushFont(Theme.Regular);
        var gameLabel = "/  " + SettingsDialog.GameName(_game);
        dl.AddText(new Vector2(x, cy - ImGui.GetTextLineHeight() / 2), Theme.U32(Theme.TextMuted), gameLabel);
        ImGui.PopFont();

        // Right side, laid out from the right edge: settings, play/pause, step, status.
        float right = width - Theme.S(14);
        right -= Theme.S(28);
        ImGui.SetCursorPos(new Vector2(right, cy - Theme.S(14)));
        if (W.IconButton("##settings", Icon.Gear, "Settings (Ctrl+,)")) _settingsDialog.Open();

        if (_scene is { } se)
        {
            // Scene games: Play enters play mode; while playing, Stop restores the scene and a separate button pauses.
            var label = se.IsPlaying ? "Stop" : "Play";
            right -= W.PillWidth(label, icon: true) + Theme.S(10);
            ImGui.SetCursorPos(new Vector2(right, cy - Theme.S(14)));
            if (W.Pill("##play", label, se.IsPlaying ? Icon.Stop : Icon.Play, primary: true, height: Theme.S(28),
                    fill: se.IsPlaying ? Theme.Mix(Theme.Danger, Theme.Chrome, 0.15f) : null))
                TogglePlay(se);
            if (ImGui.IsItemHovered()) W.Tooltip(se.IsPlaying ? "Stop and restore the scene (Ctrl+P)" : "Play the scene (Ctrl+P)");
            right -= W.PillWidth("Build", icon: true) + Theme.S(6);
            ImGui.SetCursorPos(new Vector2(right, cy - Theme.S(14)));
            if (W.Pill("##buildgame", "Build", Icon.Build, primary: false, height: Theme.S(28))) OpenTool(BuildTool);
            if (ImGui.IsItemHovered()) W.Tooltip(_buildPage!.IsBuilding ? "Building the game…" : "Make a game to give to players");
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
            right -= W.PillWidth(playLabel, icon: true) + Theme.S(10);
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

        right -= Theme.S(28) + Theme.S(6);
        ImGui.SetCursorPos(new Vector2(right, cy - Theme.S(14)));
        bool hidden = Layout.OpenIn(Exists) is null;
        if (W.IconButton("##maximize", Icon.Maximize, hidden ? "Bring the panels back (Ctrl+Shift+M)" : "Hide all panels (Ctrl+Shift+M)", active: hidden))
            ToggleAllTools();
    }

    /// <summary>The bottom line: the latest message on the left (click for the console), frame rate and GPU on the right.</summary>
    void DrawStatusBar(Vector2 display)
    {
        var dl = ImGui.GetWindowDrawList();
        float y = display.Y - StatusBarHeight;
        ImGui.PushFont(Theme.Small);
        float ty = y + (StatusBarHeight - ImGui.GetTextLineHeight()) / 2;
        float right = display.X - Theme.S(14);
        if (_settings.ShowFpsInTopBar)
        {
            var status = $"{_game.Time.Fps:0} fps  ·  {_game.Graphics.AdapterName}";
            right -= ImGui.CalcTextSize(status).X;
            dl.AddText(new Vector2(right, ty), Theme.U32(Theme.TextMuted), status);
            right -= Theme.S(24);
        }
        if (_console.Latest is { } latest)
        {
            var color = latest.Level switch { LogLevel.Error => Theme.Danger, LogLevel.Warn => Theme.Warning, _ => Theme.TextMuted };
            var min = new Vector2(Theme.S(14), y);
            var size = new Vector2(MathF.Max(1, right - min.X), StatusBarHeight);
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton("##status", size)) OpenTool(Console);
            dl.PushClipRect(min, min + size, true);
            dl.AddText(new Vector2(min.X, ty), Theme.U32(ImGui.IsItemHovered() ? Theme.Text : color), latest.Text.Split('\n')[0]);
            dl.PopClipRect();
        }
        ImGui.PopFont();
    }

    // ---------------------------------------------------------------- viewport

    void DrawViewport(DockRect rect)
    {
        ImGui.SetCursorScreenPos(rect.Min);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(8), Theme.S(6)));
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, Theme.S(8));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Canvas);
        ImGui.PushStyleColor(ImGuiCol.Border, _scene is { IsPlaying: true } ? Theme.Accent with { W = 0.55f } : Theme.Border);
        ImGui.BeginChild("##canvas", rect.Size, ImGuiChildFlags.Borders | ImGuiChildFlags.AlwaysUseWindowPadding,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(2);
        _scene?.DrawToolbar();

        // The game image. An invisible button owns the area so clicks and drags go to the game (or the scene editor).
        var pos = ImGui.GetCursorScreenPos();
        var avail = Vector2.Max(ImGui.GetContentRegionAvail(), Vector2.One);
        ImGui.InvisibleButton("##game", avail,
            ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        _viewportHovered = ImGui.IsItemHovered();
        if (ImGui.IsItemActivated() && (_scene is null || _scene.GameGetsInput)) _gameHasInput = true;
        _viewportPos = pos;
        _viewportSize = avail;
        _scene?.HandleViewportDrop(pos, avail);
        _scene?.HandleViewportInput(pos, avail, _viewportHovered);
        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(avail); // ImGui wants an item after the cursor was moved

        var dl = ImGui.GetWindowDrawList();
        float r = Theme.S(6);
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
                ? $"{res}  ·  Scene view  ·  W move · E rotate · R scale · C colliders · right-drag look + WASD fly · left-drag move · left+right or middle-drag pan · Alt-drag orbit · wheel zoom · F focus"
                : $"{res}  ·  Game view  ·  {(se.IsPlaying ? "switch to Game to play" : "press Play to run")}";
        else hint = gameInput ? $"{res}  ·  game has input" : $"{res}  ·  click to control the game";
        if (ImGui.CalcTextSize(hint).X > avail.X - Theme.S(48)) hint = res;
        OverlayChip(dl, pos + new Vector2(Theme.S(12), avail.Y - Theme.S(12)), hint, Theme.TextSecondary, anchorBottom: true);
        bool showPaused = _paused && (_scene is null || _scene.IsPlaying);
        if (showPaused && _settings.ShowPausedBadge)
        {
            var ts = ImGui.CalcTextSize("Paused");
            OverlayChip(dl, pos + new Vector2(avail.X - ts.X - Theme.S(40), Theme.S(12)), "Paused", Theme.Warning, anchorBottom: false, dot: true);
        }
        ImGui.PopFont();

        ImGui.EndChild();
    }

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
        _splash?.Dispose();
        _splash = null;
        if (_game is null) // the game failed to load: only the splash was up
        {
            _renderer.Dispose();
            ImGui.DestroyContext();
            _renderer = null!;
            return;
        }
        Log.Logged -= OnLogged;
        _game.Window.FilesDropped -= _onDrop;
        _game.Input.BlockMouse = _game.Input.BlockKeyboard = false;
        _buildPage?.Dispose();
        _scene?.Dispose();
        _assets.Dispose();
        _console.Dispose();
        CloseAllWindows();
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
