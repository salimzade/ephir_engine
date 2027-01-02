using System.Numerics;
using Ephir.Editor.Panels;
using Ephir.Editor.Ui;
using Ephir.Graphics;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;
using Ephir.Scenes.Ui;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

/// <summary>
/// Editing for <see cref="SceneGame"/>s: selection, undo, play mode, saving, the scene-view camera and
/// viewport picking. The hierarchy and inspector live in the other partial files.
/// </summary>
sealed partial class SceneEditor : IDisposable
{
    readonly SceneGame _game;
    readonly EditorSettings _settings;
    readonly Toasts _toasts;
    UndoStack _undo = new();

    string? _playSnapshot, _pathBeforePlay, _nameBeforePlay;
    bool _dirtyBeforePlay, _sceneViewBeforePlay;

    readonly Camera _viewCamera = Camera.Isometric(Vector3.Zero, 12f);
    bool _cameraReady;
    float _targetYaw;

    // Viewport mouse interaction.
    bool _pressed, _dragging, _pressHitSelected, _pressedLight;
    Vector2 _pressPos;
    Vector3 _dragOffset;
    Vector3 _dragFrom;

    // A pending action that waits for "save changes?".
    Action? _afterSavePrompt;
    bool _openSavePrompt;

    public SceneEditor(SceneGame game, EditorSettings settings, Toasts toasts)
    {
        _game = game;
        _settings = settings;
        _toasts = toasts;
        _game.AfterSceneRender += DrawOverlay;
        AssetDatabase.Moved += OnAssetMoved;
        InitScripts();
    }

    /// <summary>An asset was renamed or moved: what the open scene uses follows it (the saved file finds it by its id anyway).</summary>
    void OnAssetMoved(string from, string to)
    {
        int changed = AssetReferences.Rename(Scene, from, to);
        Materials.Rename(from, to);
        if (_prefabPath is { } prefab && string.Equals(prefab, from, StringComparison.OrdinalIgnoreCase)) _prefabPath = to;
        if (_stash is { } stash && string.Equals(stash.Path, from, StringComparison.OrdinalIgnoreCase)) _stash = stash with { Path = to };
        if (changed > 0) Log.Info($"Scene '{Scene.Name}': {changed} reference(s) to {from} now use {to}");
    }

    public Scene Scene => _game.Scene;
    public bool IsPlaying => Scene.IsPlaying;
    public bool Dirty { get; private set; }

    /// <summary>Scene view: the editor's own camera. Game view: the scene's main camera.</summary>
    public bool SceneView { get; set; } = true;

    /// <summary>True when keyboard and mouse over the viewport should reach the game.</summary>
    public bool GameGetsInput => IsPlaying && !SceneView;

    public Guid? SelectedId { get; private set; }
    public Entity? Selected => SelectedId is { } id ? Scene.FindById(id) : null;

    /// <summary>Raised when something is selected, so the editor can show the inspector.</summary>
    public event Action? SelectionChanged;

    /// <summary>
    /// The sprite animator a selected entity stands for: its own, the only one among its children (a character with a
    /// "Sprite" child), or that of the character it's a part of. Null when there's none or it isn't clear which.
    /// </summary>
    public static SpriteAnimator? AnimatorOf(Entity? entity)
    {
        for (var e = entity; e is not null; e = e.Parent)
        {
            if (e.GetComponent<SpriteAnimator>() is { } own) return own;
            var below = e.SelfAndDescendants().Select(c => c.GetComponent<SpriteAnimator>()).OfType<SpriteAnimator>().Take(2).ToArray();
            if (below.Length > 0) return below.Length == 1 ? below[0] : null;
        }
        return null;
    }

    public void Select(Entity? entity)
    {
        SelectedId = entity?.Id;
        _alsoSelected.Clear();
        if (entity is not null) Reveal(entity);
        SelectionChanged?.Invoke();
    }

    /// <summary>Records an undo step and marks the scene unsaved. Changes in play mode are temporary and skip both.</summary>
    public void RecordChange()
    {
        if (IsPlaying) return;
        if (_pose is { } pose) pose.Suspend(() => _undo.Changing(Scene));
        else _undo.Changing(Scene);
        Dirty = true;
    }

    // ---------------------------------------------------------------- frame

    /// <summary>Before the game renders: chooses the camera.</summary>
    public void PrepareFrame(bool viewportVisible, float dt)
    {
        UpdateScripts();
        FinishBake();
        FinishNavBake();
        EnsureCamera();
        EaseView(dt);
        _game.EditorCamera = viewportVisible && SceneView ? _viewCamera : null;
        UpdateTimeline(dt);
        using (PoseTimeline()) PreviewSelection(dt);
        PreviewUi();
    }

    UiCanvas? _shownCanvas;

    /// <summary>The scene view leaves the game's UI out, except the canvas being edited.</summary>
    void PreviewUi()
    {
        UiCanvas? canvas = null;
        for (var e = Selected; e is not null && canvas is null; e = e.Parent) canvas = e.GetComponent<UiCanvas>();
        if (canvas == _shownCanvas) return;
        if (_shownCanvas is not null) _shownCanvas.ShowInSceneView = false;
        if (canvas is not null) canvas.ShowInSceneView = true;
        _shownCanvas = canvas;
    }

    HashSet<IEditorPreview> _previewing = [], _previewNext = [];

    /// <summary>
    /// In edit mode, the selected entity's previewable components (and its children's) play so effects can be tuned:
    /// particles emit, sprite animations run.
    /// </summary>
    void PreviewSelection(float dt)
    {
        _previewNext.Clear();
        if (!IsPlaying && Selected is { ActiveInHierarchy: true } selected)
            foreach (var e in selected.SelfAndDescendants())
            foreach (var c in e.Components)
                if (c is IEditorPreview p && c.IsActive) _previewNext.Add(p);

        foreach (var p in _previewing)
            if (!_previewNext.Contains(p)) Scene.SafeCall((Component)p, p.StopPreview, "StopPreview");
        (_previewing, _previewNext) = (_previewNext, _previewing);
        foreach (var p in _previewing) Scene.SafeCall((Component)p, () => p.Preview(dt), "Preview");
    }

    public void EndFrame() => _undo.EndFrame();

    void EnsureCamera()
    {
        if (_cameraReady) return;
        _cameraReady = true;
        var from = Scene.MainCamera?.Camera ?? Camera.ForStyle(GameSettings.Current.Style);
        (_viewCamera.Target, _viewCamera.Projection, _viewCamera.Yaw, _viewCamera.Pitch) = (from.Target, from.Projection, from.Yaw, from.Pitch);
        (_viewCamera.OrthoSize, _viewCamera.Distance, _viewCamera.FieldOfView) = (from.OrthoSize, from.Distance, from.FieldOfView);
        (_viewCamera.Near, _viewCamera.Far) = (from.Near, from.Far);
        _viewCamera.Distance = _viewCamera.Projection == CameraProjection.Orthographic ? 200f : _viewCamera.Distance;
        _targetYaw = _viewCamera.Yaw;
    }

    // ---------------------------------------------------------------- play mode

    public void Play()
    {
        if (IsPlaying) return;
        if (InPrefabMode)
        {
            _toasts.Push("Go back to the scene to play", "A prefab on its own can't be played.", ToastKind.Info, 4);
            return;
        }
        _playSnapshot = SceneSerializer.ToJson(Scene);
        _pathBeforePlay = Scene.Path;
        _nameBeforePlay = Scene.Name;
        _dirtyBeforePlay = Dirty;
        _sceneViewBeforePlay = SceneView;
        SceneView = false;
        _game.TimeScale = 1f;
        Scene.IsPlaying = true;
        Log.Info("Play mode: changes made now are undone when you stop.");
    }

    public void Stop()
    {
        if (!IsPlaying || _playSnapshot is null) return;
        _game.TimeScale = 1f; // a paused game shouldn't stay frozen for the next run
        _game.Audio.StopAll(); // sounds of the run end with it
        foreach (var bus in _game.Audio.Mixer.Buses) bus.Paused = false;
        _game.Scenes.Cancel(); // a fade or scene change of the run ends with it
        // The run may have changed scenes: go back to the one that was open before Play.
        var scene = SceneSerializer.FromJson(_playSnapshot, _pathBeforePlay);
        Replace(scene);
        Materials.Reload(); // what scripts changed in shared materials ends with the run
        scene.Name = _nameBeforePlay ?? scene.Name;
        _playSnapshot = null;
        Dirty = _dirtyBeforePlay;
        SceneView = _sceneViewBeforePlay;
    }

    void Replace(Scene scene)
    {
        var old = Scene;
        scene.Name = old.Name;
        old.Unload();
        _game.Scene = scene;
    }

    // ---------------------------------------------------------------- undo, save, open

    public void Undo() => ApplyHistory(_undo.Undo(Scene), "Nothing to undo.");
    public void Redo() => ApplyHistory(_undo.Redo(Scene), "Nothing to redo.");

    void ApplyHistory(string? json, string emptyMessage)
    {
        if (IsPlaying)
        {
            _toasts.Push("Undo is off in play mode", "Stop the game to undo or redo scene edits.", ToastKind.Info, 3);
            return;
        }
        if (json is null)
        {
            _toasts.Push(emptyMessage, "", ToastKind.Info, 2);
            return;
        }
        Replace(SceneSerializer.FromJson(json, Scene.Path));
        Dirty = true;
    }

    /// <summary>Saves the scene, or the prefab being edited. False (with a message on screen) when it couldn't be.</summary>
    public bool Save()
    {
        if (IsPlaying)
        {
            _toasts.Push("Stop the game to save", "Changes made in play mode are temporary.", ToastKind.Warning, 4);
            return false;
        }
        if (InPrefabMode) return SavePrefab();
        try
        {
            _game.SaveScene();
            Dirty = false;
            _toasts.Push("Scene saved", Scene.Path ?? Scene.Name, ToastKind.Success, 3);
            return true;
        }
        catch (Exception e)
        {
            _toasts.Push("Could not save the scene", e.Message, ToastKind.Error, 8);
            return false;
        }
    }

    /// <summary>Opens a scene file from the asset browser. Asks to save unsaved changes first.</summary>
    public bool OpenSceneAsset(string fullPath)
    {
        if (!fullPath.EndsWith(".scene", StringComparison.OrdinalIgnoreCase)) return false;
        if (InPrefabMode)
        {
            LeavePrefabMode(() => OpenSceneAsset(fullPath));
            return true;
        }
        var relative = Path.GetRelativePath(Assets.Root, fullPath).Replace('\\', '/');
        WhenSaved(() =>
        {
            if (IsPlaying) Stop();
            try
            {
                _game.LoadScene(relative);
                AfterSceneSwitch();
            }
            catch (Exception e)
            {
                _toasts.Push("Could not open the scene", e.Message, ToastKind.Error, 8);
            }
        });
        return true;
    }

    /// <summary>
    /// Creates a scene with a camera in <paramref name="folder"/> (full path), saves it and opens it (after asking to
    /// save the current one). Returns the file it will be written to; throws <see cref="IOException"/> if it exists.
    /// </summary>
    public string CreateSceneAsset(string folder, string name)
    {
        if (name.EndsWith(".scene", StringComparison.OrdinalIgnoreCase)) name = name[..^".scene".Length];
        var full = Path.Combine(folder, name + ".scene");
        if (File.Exists(full)) throw new IOException("A scene with that name already exists.");
        NewScene(name, Path.GetRelativePath(Assets.Root, folder).Replace('\\', '/'), toast: false);
        return full;
    }

    /// <param name="style">What its camera starts as; null for the project's style (Assets/Game.json).</param>
    public void NewScene(string name, string folder = "Scenes", bool toast = true, GameStyle? style = null)
    {
        if (InPrefabMode)
        {
            LeavePrefabMode(() => NewScene(name, folder, toast, style));
            return;
        }
        WhenSaved(() =>
        {
            if (IsPlaying) Stop();
            var path = folder is "" or "." ? $"{name}.scene" : $"{folder}/{name}.scene";
            if (File.Exists(Assets.Path(path)))
            {
                _toasts.Push("A scene with that name exists", path, ToastKind.Warning, 5);
                return;
            }
            var scene = new Scene(name) { Path = path };
            var cam = scene.CreateEntity("Main Camera");
            cam.AddComponent<SceneCamera>().ApplyStyle(style ?? GameSettings.Current.Style);
            if ((style ?? GameSettings.Current.Style) == GameStyle.ThreeD)
            {
                Light.CreateSun(scene);
                SceneEnvironment.Create(scene);
                PostProcessing.Create(scene);
            }
            Replace(scene);
            Scene.Name = name;
            _game.SaveScene(path);
            AfterSceneSwitch();
            if (toast) _toasts.Push("Scene created", path, ToastKind.Success, 4);
        });
    }

    void AfterSceneSwitch()
    {
        _undo.Clear();
        Dirty = false;
        SelectedId = null;
        _alsoSelected.Clear();
        _expanded.Clear();
        _cameraReady = false;
    }

    /// <summary>The scene, or the prefab being edited, differs from its file. Changes made by a running game don't count.</summary>
    public bool HasUnsavedChanges => (IsPlaying ? _dirtyBeforePlay : Dirty) || _stash is { Dirty: true };

    /// <summary>Like <see cref="WhenSaved"/>, also for the scene waiting behind an open prefab.</summary>
    public void WhenAllSaved(Action action)
    {
        if (InPrefabMode) LeavePrefabMode(() => WhenSaved(action));
        else WhenSaved(action);
    }

    /// <summary>
    /// Runs an action once the scene has no unsaved changes: asks to save them first. "Don't save" runs it too. A running
    /// game is stopped for that, since only the scene from before Play can be saved.
    /// </summary>
    public void WhenSaved(Action action)
    {
        if (IsPlaying && _dirtyBeforePlay) Stop();
        if (!Dirty || IsPlaying)
        {
            action();
            return;
        }
        _afterSavePrompt = action;
        _openSavePrompt = true;
    }

    /// <summary>Modal dialogs owned by the scene editor. Call once per frame from the window root.</summary>
    public void DrawDialogs()
    {
        if (_openSavePrompt)
        {
            ImGui.OpenPopup("##savescene");
            _openSavePrompt = false;
        }
        if (Dialog.Begin("##savescene"))
        {
            W.Text("Save changes?", Theme.Text, Theme.Title);
            W.Wrapped($"'{Scene.Name}' has unsaved changes. They are lost if you don't save them.", Theme.TextMuted, Theme.S(380));
            W.Spacing(10);
            var choice = Dialog.Buttons(["Don't save", "Cancel", "Save"]);
            if (choice >= 0)
            {
                ImGui.CloseCurrentPopup();
                AnswerSavePrompt((SaveAnswer)choice);
            }
            Dialog.End();
        }
        DrawNewSceneDialog();
        DrawNewScriptDialog();
    }

    /// <summary>The buttons of the "Save changes?" dialog, in order.</summary>
    internal enum SaveAnswer { DontSave, Cancel, Save }

    internal bool IsAskingToSave => _afterSavePrompt is not null;

    /// <summary>Goes on with what was waiting for the answer, unless it was called off or saving failed.</summary>
    internal void AnswerSavePrompt(SaveAnswer answer)
    {
        var action = _afterSavePrompt;
        _afterSavePrompt = null;
        if (answer == SaveAnswer.Cancel || (answer == SaveAnswer.Save && !Save())) return;
        action?.Invoke();
    }

    // ---------------------------------------------------------------- entity operations

    public void CreateEntity(string kind, Entity? parent)
    {
        RecordChange();
        bool shape = Ephir.Graphics.PrimitiveMeshes.Names.Contains(kind);
        var e = Scene.CreateEntity(kind switch { "sprite" => "Sprite", "camera" => "Camera", _ when shape => kind, _ => "Entity" }, parent);
        if (parent is null) e.Transform.Position = SpawnPoint;
        switch (kind)
        {
            case "sprite":
                e.AddComponent<SpriteRenderer>();
                break;
            case "camera":
                e.AddComponent<SceneCamera>().ApplyStyle(GameSettings.Current.Style);
                break;
            case not null when shape:
                e.AddComponent<MeshRenderer>().Mesh = kind;
                if (parent is null && kind != "Plane" && !LooksAtXY(_viewCamera)) e.Transform.Position += new Vector3(0, 0.5f, 0); // resting on the ground
                break;
        }
        Select(e);
    }

    public void CreateLight(LightType type, Entity? parent)
    {
        RecordChange();
        Entity e;
        if (type == LightType.Directional)
        {
            e = Light.CreateSun(Scene).Entity;
            e.SetParent(parent, keepWorldPosition: parent is null);
        }
        else
        {
            e = Scene.CreateEntity($"{type} Light", parent);
            e.AddComponent<Light>().Type = type;
            if (type == LightType.Spot) e.Transform.LocalEulerAngles = new Vector3(-90, 0, 0); // down
        }
        if (parent is null) e.Transform.Position = SpawnPoint + new Vector3(0, LooksAtXY(_viewCamera) ? 0 : type == LightType.Point ? 2 : 4, 0);
        Select(e);
    }

    /// <summary>A whole fire: flames, smoke, embers and a flickering light.</summary>
    public void CreateFire(FireKind kind, Entity? parent)
    {
        RecordChange();
        var e = ParticlePresets.CreateFire(Scene, kind, parent);
        if (parent is null) e.Transform.Position = SpawnPoint + new Vector3(0, LooksAtXY(_viewCamera) ? 0 : kind == FireKind.Campfire ? 0 : 1, 0);
        Select(e);
    }

    /// <summary>A particle system with a ready look.</summary>
    public void CreateParticles(ParticlePreset preset, Entity? parent)
    {
        RecordChange();
        var e = Scene.CreateEntity(preset.Name, parent);
        preset.Apply(e.AddComponent<ParticleSystem>());
        if (parent is null) e.Transform.Position = SpawnPoint + new Vector3(0, LooksAtXY(_viewCamera) ? 0 : 1, 0);
        Select(e);
    }

    /// <summary>Selects the scene's environment, and adds one first if there is none: only one counts.</summary>
    public void CreateEnvironment(Entity? parent) => CreateOnly<SceneEnvironment>(parent, SceneEnvironment.Create);

    /// <summary>Selects the scene's post-processing, and adds it first if there is none.</summary>
    public void CreatePostProcessing(Entity? parent) => CreateOnly<PostProcessing>(parent, PostProcessing.Create);

    void CreateOnly<T>(Entity? parent, Func<Scene, T> create) where T : Component
    {
        if (Scene.All().FirstOrDefault(e => e.GetComponent<T>() is not null) is { } existing)
        {
            Select(existing);
            return;
        }
        RecordChange();
        var created = create(Scene).Entity;
        if (parent is not null) created.SetParent(parent, keepWorldPosition: false);
        Select(created);
    }

    public void Duplicate(Entity e)
    {
        RecordChange();
        var copy = Scene.Instantiate(e, e.Parent);
        copy.SetParent(e.Parent, keepWorldPosition: false, e.SiblingIndex + 1);
        copy.Name = e.Name;
        Select(copy);
    }

    public void Delete(Entity e)
    {
        RecordChange();
        if (SelectedId == e.Id) Select(null);
        Scene.Destroy(e);
    }

    public void Reparent(Entity e, Entity? parent, int index = -1)
    {
        if (parent is not null && parent.IsSelfOrDescendantOf(e)) return;
        RecordChange();
        KeepTimelineTargets(() => e.SetParent(parent, keepWorldPosition: true, index));
        if (parent is not null) _expanded.Add(parent.Id);
    }

    /// <summary>Centers the scene camera on an entity.</summary>
    public void Frame(Entity e)
    {
        var bounds = BoundsOf(e);
        _viewCamera.Target = bounds?.Center ?? e.Transform.Position;
        if (bounds is { } b)
        {
            float size = MathF.Max(b.Size.Length() * 1.6f, 3f);
            if (_viewCamera.Projection == CameraProjection.Orthographic) _viewCamera.OrthoSize = size;
            else _viewCamera.Distance = size * 1.3f;
        }
        SceneView = true;
    }

    static Bounds? BoundsOf(Entity e)
    {
        Bounds? total = null;
        foreach (var x in e.SelfAndDescendants())
        {
            if (!x.ActiveInHierarchy) continue;
            foreach (var c in x.Components)
                if (c is IHasBounds hb && c.Enabled && hb.GetBounds() is { } b)
                    total = total is { } t ? t.Encapsulate(b) : b;
        }
        return total;
    }

    // ---------------------------------------------------------------- viewport

    Entity? _pressEntity;

    Camera? ViewCamera => SceneView ? _viewCamera : Scene.MainCamera?.Camera;

    /// <summary>Mouse handling over the game image: camera navigation (scene view), picking and drag-to-move.</summary>
    public void HandleViewportInput(Vector2 origin, Vector2 size, bool hovered)
    {
        if (GameGetsInput || ViewCamera is not { } cam || size.X < 2 || size.Y < 2) return;
        using var pose = PoseTimeline(capture: true);
        var io = ImGui.GetIO();
        var mouse = io.MousePos - origin;
        var ray = cam.ScreenPointToRay(mouse, (int)size.X, (int)size.Y);

        if (SceneView)
        {
            Navigate(io, origin, size, hovered);
            if (_navigating) return; // the mouse steers the camera
            if (UpdateViewAxes(origin, size, hovered)) return;
        }

        // Handles on the selection come first: a press on one never selects what's behind it.
        if (!_pressed && UpdateGizmo(cam, origin, size, hovered, ray)) return;

        // Press: pick. Dragging moves the entity only if it was already selected (so clicks never move things by accident).
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !io.KeyAlt)
        {
            _pressed = true;
            _dragging = false;
            _pressPos = io.MousePos;
            var lamp = PickLight(cam, origin, size, io.MousePos);
            _pressedLight = lamp is not null;
            if (_pressedLight)
            {
                _pressHitSelected = false;
                Select(lamp);
                return;
            }
            var hit = Scene.Raycast(ray);
            _pressEntity = hit?.Entity;
            _pressHitSelected = hit is { } h && Selection.Any(sel => h.Entity == sel || h.Entity.IsSelfOrDescendantOf(sel));
            if (_pressHitSelected)
            {
                var sel2 = Selected!;
                _dragFrom = sel2.Transform.Position;
                if (DragPoint(cam, ray, _dragFrom) is { } p) _dragOffset = _dragFrom - p;
            }
            else if (SceneView) _pendingPick = (true, hit?.Entity); // a click selects it; a drag moves the camera instead
            else if (hit is { } h2) { if (io.KeyCtrl) ToggleSelect(h2.Entity); else Select(h2.Entity); }
        }

        // As in Unreal: dragging with the left button away from the selection flies the camera.
        if (_pressed && _pendingPick.Active && ImGui.IsMouseDown(ImGuiMouseButton.Left) && Vector2.Distance(io.MousePos, _pressPos) > 4f)
        {
            _pressed = false;
            _pendingPick = default;
            StartNavigating();
            return;
        }

        if (_pressed && ImGui.IsMouseDown(ImGuiMouseButton.Left) && _pressHitSelected && Selected is { } target)
        {
            if (!_dragging && Vector2.Distance(io.MousePos, _pressPos) > 4f)
            {
                _dragging = true;
                RecordChange();
                BeginFollowing(target);
            }
            if (_dragging && DragPoint(cam, ray, _dragFrom) is { } p)
            {
                var pos = p + _dragOffset;
                if (Snapping) pos = MathUtil.Snap(pos, _settings.MoveSnap);
                target.Transform.Position = LooksAtXY(cam) ? pos with { Z = _dragFrom.Z } : pos with { Y = _dragFrom.Y };
                Follow(_dragFrom, target.Transform.Rotation, target.Transform.LocalScale, target.Transform);
            }
        }

        if (_pressed && ImGui.IsMouseReleased(ImGuiMouseButton.Left))
        {
            if (_pendingPick.Active)
            {
                if (io.KeyCtrl) { if (_pendingPick.Entity is { } picked) ToggleSelect(picked); }
                else Select(_pendingPick.Entity);
            }
            else if (!_dragging && _pressHitSelected && io.KeyCtrl && _pressEntity is { } pressed)
                ToggleSelect(Selection.FirstOrDefault(sel => pressed == sel || pressed.IsSelfOrDescendantOf(sel)) ?? pressed);
            else if (!_dragging && hovered && !_pressedLight && Scene.Raycast(ray) is null) Select(null);
            _pressed = _dragging = false;
            _pendingPick = default;
        }

        if (hovered && _dragging && Selected is { } moved) W.Tooltip(GizmoReadout(moved));
    }

    /// <summary>A 2D scene seen from the front: things move in the XY plane instead of along the ground.</summary>
    static bool LooksAtXY(Camera cam) => MathF.Abs(cam.Pitch) < 1f;

    /// <summary>New entities appear where the view is looking: on the ground, or in the XY plane of a 2D scene.</summary>
    Vector3 SpawnPoint => (SceneView ? _viewCamera : Scene.MainCamera?.Camera) is not { } cam ? Vector3.Zero
        : LooksAtXY(cam) ? cam.Target with { Z = 0 } : cam.Target with { Y = 0 };

    /// <summary>Where the mouse ray meets the plane that <paramref name="point"/> is dragged in.</summary>
    static Vector3? DragPoint(Camera cam, Ray ray, Vector3 point)
    {
        if (!LooksAtXY(cam)) return ray.IntersectPlaneY(point.Y);
        float facing = Vector3.Dot(ray.Direction, cam.Forward);
        return facing < 1e-4f ? null : ray.Origin + ray.Direction * (Vector3.Dot(point - ray.Origin, cam.Forward) / facing);
    }

    // ---------------------------------------------------------------- overlay drawing (inside the game image)

    static Color Linear(Vector4 srgb, float alpha) =>
        Color.FromSrgb((byte)(srgb.X * 255), (byte)(srgb.Y * 255), (byte)(srgb.Z * 255), (byte)(alpha * 255));

    void DrawOverlay(RenderContext ctx)
    {
        if (ctx.IsEditorView && _settings.ShowGrid) DrawGrid(ctx);
        if (_settings.ShowColliders && (ctx.IsEditorView || !IsPlaying)) DrawColliders(ctx);
        DrawDropHighlight(ctx);
        if (!GameGetsInput)
            foreach (var other in Selection.Skip(1))
                if (other.ActiveInHierarchy && BoundsOf(other) is { } ob)
                    ctx.DrawBox(new Bounds(ob.Min - new Vector3(0.02f), ob.Max + new Vector3(0.02f)), Linear(Theme.Accent, 0.55f), overlay: true);
        if (Selected is not { } e || !e.ActiveInHierarchy) return;
        // Also while the game plays, so collider settings can be tuned against the moving game.
        if (!GameGetsInput || _settings.ShowColliders) DrawColliders(ctx, e);
        if (GameGetsInput) return;
        DrawJoints(ctx, e);
        if (ctx.IsEditorView && e.GetComponent<SceneCamera>() is { Enabled: true } camera) DrawCameraView(ctx, camera.Camera);
        if (ctx.IsEditorView)
            foreach (var light in e.GetComponents<Light>())
                if (light.Enabled) DrawLightShape(ctx, light);

        var accent = Linear(Theme.Accent, 1f);
        if (ctx.IsEditorView)
            foreach (var probe in e.GetComponents<ReflectionProbe>())
                if (probe.Enabled) ctx.DrawBox(new Bounds(e.Transform.Position - Vector3.Abs(probe.Size) * 0.5f, e.Transform.Position + Vector3.Abs(probe.Size) * 0.5f), TriggerColor, overlay: true);
        if (BoundsOf(e) is { } b)
        {
            const float pad = 0.02f;
            ctx.DrawBox(new Bounds(b.Min - new Vector3(pad), b.Max + new Vector3(pad)), accent, overlay: true);
        }
        else
        {
            var p = e.Transform.Position;
            const float s = 0.35f;
            ctx.DrawOverlayLine(p - Vector3.UnitX * s, p + Vector3.UnitX * s, accent);
            ctx.DrawOverlayLine(p - Vector3.UnitY * s, p + Vector3.UnitY * s, accent);
            ctx.DrawOverlayLine(p - Vector3.UnitZ * s, p + Vector3.UnitZ * s, accent);
        }
    }

    static readonly Color ColliderColor = new(0.45f, 1f, 0.55f, 0.45f);
    static readonly Color TriggerColor = new(1f, 0.75f, 0.3f, 0.45f);

    /// <summary>Lines from each jointed body to its joint, and from there to the other body.</summary>
    void DrawJoints(RenderContext ctx, Entity entity)
    {
        foreach (var joint in entity.SelfAndDescendants().SelectMany(e => e.GetComponents<Ephir.Physics.Joint>()))
        {
            if (!joint.IsActive) continue;
            var anchor = joint.WorldAnchor;
            ctx.DrawOverlayLine(joint.Transform.Position, anchor, JointColor);
            if (joint is Ephir.Physics.DistanceJoint d)
                ctx.DrawOverlayLine(anchor, joint.ConnectedTo is { IsDestroyed: false } o ? Vector3.Transform(d.ConnectedAnchor, o.Transform.WorldMatrix) : d.ConnectedAnchor, JointColor);
            else if (joint.ConnectedTo is { IsDestroyed: false } other) ctx.DrawOverlayLine(anchor, other.Transform.Position, JointColor);
            Vector3? axis = joint switch
            {
                Ephir.Physics.HingeJoint h => h.Axis,
                Ephir.Physics.SliderJoint s => s.Axis,
                _ => null,
            };
            if (axis is { } a && a.LengthSquared() > 1e-8f)
            {
                var along = Vector3.Transform(Vector3.Normalize(a), joint.Transform.Rotation) * 0.5f;
                ctx.DrawOverlayLine(anchor - along, anchor + along, JointColor with { R = 1f });
            }
        }
    }

    static readonly Color JointColor = new(0.4f, 0.8f, 1f, 1f);

    /// <summary>Wireframes of every collider (faint, hidden behind geometry), or of one entity's (bright, on top).</summary>
    void DrawColliders(RenderContext ctx, Entity? only = null)
    {
        var entities = only is null ? Scene.All() : only.SelfAndDescendants();
        foreach (var e in entities)
        {
            if (!e.ActiveInHierarchy) continue;
            foreach (var c in e.GetComponents<Ephir.Physics.Collider>())
            {
                if (!c.Enabled) continue;
                var color = c.IsTrigger ? TriggerColor : ColliderColor;
                if (only is null) c.DrawOutline((a, b) => ctx.DrawLine(a, b, color));
                else
                {
                    var bright = color with { A = 1f };
                    c.DrawOutline((a, b) => ctx.DrawOverlayLine(a, b, bright));
                }
            }
            foreach (var c in e.GetComponents<Ephir.Physics.Collider2D>())
            {
                if (!c.Enabled) continue;
                var color = c.IsTrigger ? TriggerColor : ColliderColor;
                if (only is null) c.DrawOutline((a, b) => ctx.DrawLine(a, b, color));
                else c.DrawOutline((a, b) => ctx.DrawOverlayLine(a, b, color with { A = 1f }));
            }
        }
    }

    /// <summary>What a camera sees: its frame at the point it looks at, and the lines from the eye for a perspective one.</summary>
    static void DrawCameraView(RenderContext ctx, Camera camera)
    {
        var color = new Color(1f, 1f, 1f, 0.8f);
        float halfHeight = camera.Projection == CameraProjection.Orthographic
            ? camera.OrthoSize / 2
            : camera.Distance * MathF.Tan(camera.FieldOfView * MathF.PI / 360f);
        var right = camera.Right * (halfHeight * ctx.AspectRatio);
        var up = camera.Up * halfHeight;
        Span<Vector3> corners = [camera.Target - right - up, camera.Target + right - up, camera.Target + right + up, camera.Target - right + up];
        for (int i = 0; i < 4; i++)
        {
            ctx.DrawOverlayLine(corners[i], corners[(i + 1) % 4], color);
            if (camera.Projection == CameraProjection.Perspective) ctx.DrawOverlayLine(camera.Position, corners[i], color);
        }
    }

    /// <summary>One unit squares, every fifth line brighter: on the ground (XZ), or in the XY plane for a flat 2D view.</summary>
    static void DrawGrid(RenderContext ctx)
    {
        var center = ctx.Camera.Target;
        if (LooksAtXY(ctx.Camera))
        {
            int gx = (int)MathF.Round(center.X), gy = (int)MathF.Round(center.Y);
            int gr = (int)Math.Clamp(ctx.Camera.OrthoSize * 1.5f, 12f, 120f);
            const float z = -0.01f; // just behind sprites at z = 0
            for (int i = -gr; i <= gr; i++)
            {
                ctx.DrawLine(new Vector3(gx + i, gy - gr, z), new Vector3(gx + i, gy + gr, z), new Color(1f, 1f, 1f, (gx + i) % 5 == 0 ? 0.14f : 0.06f));
                ctx.DrawLine(new Vector3(gx - gr, gy + i, z), new Vector3(gx + gr, gy + i, z), new Color(1f, 1f, 1f, (gy + i) % 5 == 0 ? 0.14f : 0.06f));
            }
            return;
        }
        int cx = (int)MathF.Round(center.X), cz = (int)MathF.Round(center.Z);
        int r = (int)Math.Clamp(ctx.Camera.OrthoSize * 1.5f, 12f, 120f);
        var minor = new Color(1f, 1f, 1f, 0.06f);
        var major = new Color(1f, 1f, 1f, 0.14f);
        const float y = 0.003f;
        for (int i = -r; i <= r; i++)
        {
            var colX = (cx + i) % 5 == 0 ? major : minor;
            ctx.DrawLine(new Vector3(cx + i, y, cz - r), new Vector3(cx + i, y, cz + r), colX);
            var colZ = (cz + i) % 5 == 0 ? major : minor;
            ctx.DrawLine(new Vector3(cx - r, y, cz + i), new Vector3(cx + r, y, cz + i), colZ);
        }
    }

    public void Dispose()
    {
        _game.AfterSceneRender -= DrawOverlay;
        AssetDatabase.Moved -= OnAssetMoved;
        _game.EditorCamera = null;
        _scripts?.Dispose();
        StopBake();
        StopNavBake();
    }
}
