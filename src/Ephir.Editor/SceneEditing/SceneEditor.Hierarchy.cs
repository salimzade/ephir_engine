using System.Numerics;
using Ephir.Editor.Ui;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

sealed partial class SceneEditor
{
    internal const string EntityPayload = "EPHIR_ENTITY";

    readonly HashSet<Guid> _expanded = [];
    Guid? _draggedEntity;
    Entity? _menuEntity;
    bool _openEntityMenu, _openNewScene;
    string _newSceneName = "";
    GameStyle _newSceneStyle;
    string _hierarchySearch = "";

    /// <summary>The entity being dragged from the hierarchy (for drops onto entity fields).</summary>
    internal Entity? DraggedEntity => _draggedEntity is { } id ? Scene.FindById(id) : null;

    void Reveal(Entity e)
    {
        for (var p = e.Parent; p is not null; p = p.Parent) _expanded.Add(p.Id);
    }

    // ---------------------------------------------------------------- toolbar

    /// <summary>The row above the game image: scene name, Scene/Game view switch, state.</summary>
    public void DrawToolbar()
    {
        var start = ImGui.GetCursorPos();
        float avail = ImGui.GetContentRegionAvail().X;
        if (!DrawPrefabModeToolbar(ImGui.GetCursorPos()))
        {
            ImGui.SetCursorPosY(start.Y + (Theme.S(28) - ImGui.GetTextLineHeight()) / 2);
            W.Text(Scene.Name, Theme.Text, Theme.Medium);
            if (Dirty && !IsPlaying)
            {
                ImGui.SameLine(0, Theme.S(6));
                W.Text("•", Theme.TextMuted, Theme.Medium);
                if (ImGui.IsItemHovered()) W.Tooltip("Unsaved changes (Ctrl+S)");
            }
            ImGui.SameLine(0, Theme.S(10));
            W.Text(IsPlaying ? "Playing · changes are temporary" : $"{Scene.EntityCount} entities", IsPlaying ? Theme.Accent : Theme.TextMuted, Theme.Small);
        }
        DrawScriptStatus();

        // Right side: transform tools, grid toggle, then the view switch.
        string[] views = ["Scene", "Game"];
        float x = start.X + avail - W.SegmentedWidth(views);
        float toolsWidth = Theme.S(28) * 6 + Theme.S(2) * 4 + Theme.S(8);
        if (avail > Theme.S(552) && SceneView)
        {
            ImGui.SetCursorPos(new Vector2(x - Theme.S(100) - Theme.S(18) - toolsWidth, start.Y));
            DrawToolButtons();
        }
        _game.Renderer.EffectsInEditorView = _settings.ShowEffects;
        if (SceneView)
        {
            ImGui.SetCursorPos(new Vector2(x - Theme.S(100), start.Y));
            if (W.IconButton("##effects", Icon.Effects, _settings.ShowEffects ? "Hide post-processing here" : "Show post-processing here", active: _settings.ShowEffects))
            {
                _settings.ShowEffects = !_settings.ShowEffects;
                _settings.Save();
            }
        }
        ImGui.SetCursorPos(new Vector2(x - Theme.S(68), start.Y));
        if (W.IconButton("##colliders", Icon.Collider, _settings.ShowColliders ? "Hide colliders" : "Show colliders", active: _settings.ShowColliders))
        {
            _settings.ShowColliders = !_settings.ShowColliders;
            _settings.Save();
        }
        ImGui.SetCursorPos(new Vector2(x - Theme.S(36), start.Y));
        if (W.IconButton("##grid", Icon.Grid, _settings.ShowGrid ? "Hide grid" : "Show grid", active: _settings.ShowGrid))
        {
            _settings.ShowGrid = !_settings.ShowGrid;
            _settings.Save();
        }
        ImGui.SetCursorPos(new Vector2(x, start.Y - Theme.S(2)));
        int view = SceneView ? 0 : 1;
        if (W.Segmented("##view", views, ref view)) SceneView = view == 0;
        if (ImGui.IsItemHovered()) W.Tooltip("Scene: free editor camera (as in Unreal: right-drag look and WASD/QE fly while held, left-drag move forward and turn, left+right or middle-drag pan, Alt+left orbit, Alt+right dolly, wheel zoom, F focus; numpad 1/3/7/5 and the axes in the corner pick a view). Game: the main camera.");
        ImGui.SetCursorPos(start + new Vector2(0, Theme.S(32)));
    }

    // ---------------------------------------------------------------- hierarchy

    /// <summary>The panel header's buttons: create an entity, scene menu.</summary>
    public void DrawHierarchyActions()
    {
        if (W.IconButton("##create", Icon.Plus, "Create entity")) ImGui.OpenPopup("##createmenu");
        ImGui.SameLine(0, 0);
        if (W.IconButton("##scenemenu", Icon.More, "Scene")) ImGui.OpenPopup("##scenemenu");
        DrawCreateMenu("##createmenu", null);
        DrawSceneMenu();
    }

    public void DrawHierarchy()
    {
        W.SearchField("##hsearch", "Filter", ref _hierarchySearch);
        W.Spacing(4);

        // Tree.
        _rowOrder.Clear();
        _rowOrder.AddRange(_rowsDrawn);
        _rowsDrawn.Clear();
        ImGui.BeginChild("##tree", Vector2.Zero);
        bool filtering = _hierarchySearch.Length > 0;
        foreach (var root in Scene.Roots.ToArray())
        {
            if (filtering) DrawFiltered(root);
            else DrawNode(root, 0);
        }

        // The empty space below the rows: drop here to move an entity to the root; click to deselect.
        var rest = ImGui.GetContentRegionAvail();
        ImGui.InvisibleButton("##treeempty", Vector2.Max(rest, new Vector2(1, Theme.S(40))));
        if (ImGui.IsItemClicked()) Select(null);
        if (ImGui.BeginDragDropTarget())
        {
            if (AcceptEntity() is { } dropped) Reparent(dropped, null);
            if (AcceptPrefab() is { } prefab) PlacePrefab(prefab);
            ImGui.EndDragDropTarget();
        }
        if (ImGui.BeginPopupContextItem("##emptymenu"))
        {
            CreateMenuItems(null);
            ImGui.EndPopup();
        }
        ImGui.EndChild();

        DrawEntityMenu();
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left)) _draggedEntity = null;
    }

    void DrawFiltered(Entity e)
    {
        if (e.Name.Contains(_hierarchySearch, StringComparison.OrdinalIgnoreCase)) DrawRow(e, 0, hasChildren: false, expanded: false);
        foreach (var child in e.Children.ToArray()) DrawFiltered(child);
    }

    void DrawNode(Entity e, int depth)
    {
        bool hasChildren = e.Children.Count > 0;
        bool expanded = hasChildren && _expanded.Contains(e.Id);
        DrawRow(e, depth, hasChildren, expanded);
        if (expanded)
            foreach (var child in e.Children.ToArray())
                DrawNode(child, depth + 1);
    }

    void DrawRow(Entity e, int depth, bool hasChildren, bool expanded)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, Theme.D(26));
        float indent = Theme.S(6) + depth * Theme.S(14);
        bool selected = IsSelected(e);
        _rowsDrawn.Add(e.Id);

        ImGui.PushID(e.Id.ToString());
        bool clicked = ImGui.InvisibleButton("##row", size);
        bool hovered = ImGui.IsItemHovered();
        var chevron = new Vector2(pos.X + indent + Theme.S(6), pos.Y + size.Y / 2);
        bool onChevron = hasChildren && ImGui.GetMousePos().X < chevron.X + Theme.S(8);

        if (clicked)
        {
            if (onChevron)
            {
                if (!_expanded.Remove(e.Id)) _expanded.Add(e.Id);
            }
            else if (ImGui.GetIO().KeyCtrl) ToggleSelect(e);
            else if (ImGui.GetIO().KeyShift) SelectRange(e);
            else Select(e);
        }
        if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && !onChevron) Frame(e);
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            if (!IsSelected(e)) Select(e);
            _menuEntity = e;
            _openEntityMenu = true;
        }

        if (ImGui.BeginDragDropSource())
        {
            _draggedEntity = e.Id;
            ImGui.SetDragDropPayload(EntityPayload, IntPtr.Zero, 0);
            W.Text(e.Name, Theme.Text, Theme.Regular);
            W.Text("Drop on an entity to parent it, on a reference field, or on Assets to make a prefab", Theme.TextMuted, Theme.Small);
            ImGui.EndDragDropSource();
        }
        bool dropHover = false;
        if (ImGui.BeginDragDropTarget())
        {
            dropHover = true;
            if (AcceptEntity() is { } dropped && dropped != e) Reparent(dropped, e);
            if (AcceptPrefab() is { } prefab) PlacePrefab(prefab, e.Transform.Position, e);
            ImGui.EndDragDropTarget();
        }

        if (selected) dl.AddRectFilled(pos, pos + size, Theme.U32(Theme.Selected), Theme.S(6));
        else if (hovered) dl.AddRectFilled(pos, pos + size, Theme.U32(Theme.Hover), Theme.S(6));
        if (dropHover) dl.AddRect(pos, pos + size, Theme.U32(Theme.Accent), Theme.S(6), ImDrawFlags.None, 1.5f);

        if (hasChildren)
            Icons.Draw(dl, expanded ? Icon.ChevronDown : Icon.ChevronRight, chevron, Theme.S(9), Theme.U32(Theme.TextMuted));

        var textColor = e.ActiveInHierarchy ? (selected ? Theme.Text : Theme.TextSecondary) : Theme.TextMuted with { W = 0.6f };
        if (e.PrefabRoot is not null) textColor = Theme.Mix(textColor, PrefabColor, e.ActiveInHierarchy ? 0.75f : 0.35f);
        var icon = Prefabs.PathOf(e) is not null ? Icon.Prefab
            : e.GetComponent<SceneCamera>() is not null ? Icon.Monitor
            : e.GetComponent<Light>() is not null ? Icon.Light
            : e.GetComponent<SceneEnvironment>() is not null ? Icon.Globe
            : e.GetComponent<PostProcessing>() is not null || e.GetComponent<ScreenEffect>() is not null ? Icon.Effects
            : e.GetComponent<SpriteRenderer>() is not null ? Icon.Image
            : e.Components.Count > 1 ? Icon.Cube
            : hasChildren ? Icon.Folder : Icon.Cube;
        Icons.Draw(dl, icon, new Vector2(pos.X + indent + Theme.S(22), pos.Y + size.Y / 2), Theme.S(15), Theme.U32(textColor));
        ImGui.PushFont(Theme.Regular);
        dl.AddText(new Vector2(pos.X + indent + Theme.S(36), pos.Y + (size.Y - ImGui.GetTextLineHeight()) / 2), Theme.U32(textColor), e.Name);
        ImGui.PopFont();
        ImGui.PopID();
    }

    internal Entity? AcceptEntity()
    {
        var payload = ImGui.AcceptDragDropPayload(EntityPayload);
        unsafe
        {
            if (payload.NativePtr == null) return null;
        }
        return DraggedEntity;
    }

    // ---------------------------------------------------------------- menus

    void DrawCreateMenu(string id, Entity? parent)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(6), Theme.S(6)));
        if (ImGui.BeginPopup(id))
        {
            CreateMenuItems(parent);
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    void CreateMenuItems(Entity? parent)
    {
        if (MenuRow(Icon.Cube, parent is null ? "Empty entity" : "Empty child")) CreateEntity("empty", parent);
        if (MenuRow(Icon.Image, "Sprite")) CreateEntity("sprite", parent);
        if (MenuRow(Icon.Monitor, "Camera")) CreateEntity("camera", parent);
        if (ImGui.BeginMenu("Light"))
        {
            foreach (var type in Enum.GetValues<LightType>())
                if (MenuRow(Icon.Light, type.ToString())) CreateLight(type, parent);
            ImGui.EndMenu();
        }
        if (MenuRow(Icon.Globe, "Environment")) CreateEnvironment(parent);
        if (MenuRow(Icon.Effects, "Post-processing")) CreatePostProcessing(parent);
        if (ImGui.BeginMenu("Effects"))
        {
            foreach (var kind in Enum.GetValues<FireKind>())
                if (MenuRow(Icon.Light, kind == FireKind.Torch ? "Torch fire" : kind == FireKind.Campfire ? "Campfire" : "Candle flame")) CreateFire(kind, parent);
            ImGui.Separator();
            foreach (var preset in ParticlePresets.All)
            {
                if (MenuRow(Icon.Effects, preset.Name)) CreateParticles(preset, parent);
                if (ImGui.IsItemHovered()) W.Tooltip(preset.Description);
            }
            ImGui.EndMenu();
        }
        if (ImGui.BeginMenu("3D shape"))
        {
            foreach (var shape in Ephir.Graphics.PrimitiveMeshes.Names)
                if (MenuRow(Icon.Cube, shape)) CreateEntity(shape, parent);
            ImGui.EndMenu();
        }
        PlacePrefabMenu(parent);
    }

    void DrawSceneMenu()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(6), Theme.S(6)));
        if (ImGui.BeginPopup("##scenemenu"))
        {
            if (MenuRow(Icon.Import, "Save scene", "Ctrl+S")) Save();
            if (MenuRow(Icon.Plus, "New scene…"))
            {
                _newSceneName = "New Scene";
                _newSceneStyle = GameSettings.Current.Style;
                _openNewScene = true;
            }
            if (MenuRow(Icon.External, "Show scene file")) Panels.AssetBrowser.OpenExternally(Path.GetDirectoryName(Assets.Path(Scene.Path ?? "Scenes"))!);
            ImGui.Separator();
            if (MenuRow(Icon.Folder, "Show save folder"))
            {
                Directory.CreateDirectory(_game.Saves.Folder);
                Panels.AssetBrowser.OpenExternally(_game.Saves.Folder);
            }
            if (MenuRow(Icon.Trash, "Delete saves and settings")) DeleteSaves();
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    /// <summary>Removes the game's save slots and settings.json, so the next run starts fresh.</summary>
    void DeleteSaves()
    {
        int count = 0;
        foreach (var slot in _game.Saves.Slots())
        {
            _game.Saves.Delete(slot.Name);
            count++;
        }
        var settings = Ephir.Scenes.Saving.Settings.FilePath;
        if (File.Exists(settings))
        {
            File.Delete(settings);
            count++;
        }
        _game.Input.Actions.ResetPlayerBindings();
        Ephir.Scenes.Saving.Settings.Reload(); // forget the values in memory too
        _toasts.Push(count == 0 ? "No saves to delete" : "Saves deleted", _game.Saves.Folder, ToastKind.Success, 3);
    }

    void DrawEntityMenu()
    {
        if (_openEntityMenu)
        {
            ImGui.OpenPopup("##entitymenu");
            _openEntityMenu = false;
        }
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(6), Theme.S(6)));
        if (ImGui.BeginPopup("##entitymenu"))
        {
            if (_menuEntity is { IsDestroyed: false } many && Selection.Count > 1 && IsSelected(many))
            {
                W.Caption($"{Selection.Count} selected");
                if (MenuRow(Icon.Search, "Frame in scene view", "F")) Frame(many);
                if (MenuRow(Icon.File, "Copy", "Ctrl+C")) CopySelection();
                if (MenuRow(Icon.File, "Paste", "Ctrl+V")) Paste();
                if (MenuRow(Icon.Plus, "Duplicate", "Ctrl+D")) DuplicateSelection();
                ImGui.Separator();
                AlignMenu();
                ImGui.Separator();
                if (MenuRow(Icon.Trash, "Delete", "Del", Theme.Danger)) DeleteSelection();
            }
            else if (_menuEntity is { IsDestroyed: false } e)
            {
                W.Caption(e.Name);
                CreateMenuItems(e);
                ImGui.Separator();
                PrefabMenuItems(e);
                ImGui.Separator();
                if (MenuRow(Icon.Search, "Frame in scene view", "F")) Frame(e);
                if (MenuRow(Icon.Plus, "Duplicate", "Ctrl+D")) Duplicate(e);
                if (MenuRow(Icon.File, "Copy", "Ctrl+C")) CopySelection();
                if (MenuRow(Icon.File, "Paste", "Ctrl+V")) Paste();
                if (MenuRow(Icon.ChevronDown, "Drop to ground")) DropToGround();
                if (MenuRow(Icon.Up, "Move up") && e.SiblingIndex > 0) Reparent(e, e.Parent, e.SiblingIndex - 1);
                if (MenuRow(Icon.ChevronDown, "Move down")) Reparent(e, e.Parent, e.SiblingIndex + 2);
                if (e.Parent is not null && MenuRow(Icon.External, "Move to root")) Reparent(e, null);
                if (MenuRow(Icon.Trash, "Delete", "Del", Theme.Danger)) Delete(e);
            }
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    void DrawNewSceneDialog()
    {
        if (_openNewScene)
        {
            ImGui.OpenPopup("##newscene");
            _openNewScene = false;
        }
        if (!Dialog.Begin("##newscene")) return;
        W.Text("New scene", Theme.Text, Theme.Title);
        W.Text("Saved in Assets/Scenes with a camera to start from.", Theme.TextMuted);
        W.Spacing(8);
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(Theme.S(372));
        ImGui.PushFont(Theme.Regular);
        bool submit = ImGui.InputText("##scenename", ref _newSceneName, 64, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.PopFont();
        W.Spacing(8);
        W.Text("Camera", Theme.TextSecondary, Theme.Small);
        W.Spacing(2);
        StylePicker("##scenestyle", ref _newSceneStyle, Theme.S(372), compact: true);
        W.Spacing(6);
        int choice = Dialog.Buttons(["Cancel", "Create"]);
        if (submit) choice = 1;
        if (choice >= 0)
        {
            ImGui.CloseCurrentPopup();
            var name = string.Join("_", _newSceneName.Trim().Split(Path.GetInvalidFileNameChars()));
            if (choice == 1 && name.Length > 0) NewScene(name, style: _newSceneStyle);
        }
        Dialog.End();
    }

    /// <summary>
    /// The four game styles as cards, two in a row. True when the choice changed. <paramref name="compact"/> cards show
    /// only their names, and the chosen style's description goes below them.
    /// </summary>
    internal static bool StylePicker(string id, ref GameStyle style, float width, float height = 0, bool compact = false)
    {
        float gap = Theme.S(8), w = (width - gap) / 2, h = height > 0 ? height : Theme.S(compact ? 64 : 88);
        bool changed = false;
        for (int i = 0; i < GameStyles.All.Length; i++)
        {
            var s = GameStyles.All[i];
            if (i % 2 == 1) ImGui.SameLine(0, gap);
            if (W.ChoiceCard($"{id}{i}", StyleIcon(s), s.Title(), compact ? "" : s.Description(), style == s, new Vector2(w, h)) && style != s)
            {
                style = s;
                changed = true;
            }
            if (i % 2 == 0 && i + 1 < GameStyles.All.Length) continue;
            if (i + 1 < GameStyles.All.Length) ImGui.Dummy(new Vector2(0, gap - ImGui.GetStyle().ItemSpacing.Y));
        }
        if (compact) W.Wrapped(style.Description(), Theme.TextMuted, width, Theme.Small);
        return changed;
    }

    internal static Icon StyleIcon(GameStyle style) => style switch
    {
        GameStyle.SideView => Icon.Image,
        GameStyle.TopDown => Icon.Grid,
        GameStyle.Isometric => Icon.Tiles,
        _ => Icon.Cube,
    };

    internal static bool MenuRow(Icon icon, string label, string? shortcut = null, Vector4? color = null)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(Theme.S(230), Theme.S(30));
        bool clicked = ImGui.InvisibleButton(label, size);
        if (ImGui.IsItemHovered()) dl.AddRectFilled(pos, pos + size, Theme.U32(Theme.Hover), Theme.S(7));
        var fg = Theme.U32(color ?? Theme.Text);
        Icons.Draw(dl, icon, pos + new Vector2(Theme.S(17), size.Y / 2), Theme.S(12), fg);
        ImGui.PushFont(Theme.Regular);
        dl.AddText(pos + new Vector2(Theme.S(34), (size.Y - ImGui.GetTextLineHeight()) / 2), fg, label);
        if (shortcut is not null)
        {
            var ts = ImGui.CalcTextSize(shortcut);
            dl.AddText(pos + new Vector2(size.X - ts.X - Theme.S(10), (size.Y - ts.Y) / 2), Theme.U32(Theme.TextMuted), shortcut);
        }
        ImGui.PopFont();
        if (clicked) ImGui.CloseCurrentPopup();
        return clicked;
    }
}
