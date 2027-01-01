using System.Numerics;
using System.Text.Json.Nodes;
using Ephir.Editor.Ui;
using Ephir.Scenes;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

/// <summary>
/// Prefabs in the editor: creating them from entities, placing them, editing a prefab in its own mode,
/// and applying or reverting an instance's changes.
/// </summary>
sealed partial class SceneEditor
{
    public static readonly Vector4 PrefabColor = Theme.Hex(0x6aa6ff);

    /// <summary>The scene we came from while a prefab is open for editing.</summary>
    sealed record SceneStash(string Json, string? Path, string Name, bool Dirty, UndoStack Undo, Guid? Selected, Vector3 CameraTarget, float OrthoSize, float Distance);

    SceneStash? _stash;
    string? _prefabPath;

    public bool InPrefabMode => _stash is not null;
    public string? EditedPrefab => _prefabPath;

    public static IReadOnlyList<string> PrefabAssets() => !Directory.Exists(Assets.Root) ? [] :
        Directory.EnumerateFiles(Assets.Root, "*" + Prefabs.Extension, SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Assets.Root, f).Replace('\\', '/'))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

    bool CanEditPrefabs(string action)
    {
        if (!IsPlaying) return true;
        _toasts.Push($"Stop the game to {action}", "Prefab files can't change in play mode.", ToastKind.Warning, 4);
        return false;
    }

    /// <param name="folder">Asset-relative folder to save it in.</param>
    public void CreatePrefab(Entity e, string folder = "Prefabs")
    {
        if (!CanEditPrefabs("create a prefab")) return;
        var name = string.Join("_", e.Name.Trim().Split(Path.GetInvalidFileNameChars())).Trim();
        if (name.Length == 0) name = "Prefab";
        var prefix = folder is "" or "." ? "" : folder.TrimEnd('/') + "/";
        // From an instance comes a variant, which goes on following the instance's prefab.
        var origin = e.PrefabPath;
        if (origin is not null) name += " Variant";
        var path = $"{prefix}{name}{Prefabs.Extension}";
        for (int i = 2; File.Exists(Assets.Path(path)); i++) path = $"{prefix}{name} {i}{Prefabs.Extension}";
        RecordChange();
        try
        {
            Prefabs.Create(e, path);
            if (origin is null) _toasts.Push("Prefab created", $"{path} · place copies from + › Prefab; edits to it reach every copy.", ToastKind.Success, 5);
            else _toasts.Push("Variant created", $"{path} · follows {origin}, except for what you change in it.", ToastKind.Success, 5);
        }
        catch (Exception ex)
        {
            _toasts.Push("Could not create the prefab", ex.Message, ToastKind.Error, 8);
        }
    }

    /// <summary>
    /// Creates a prefab with a single empty root entity in <paramref name="folder"/> (full path) and opens it for editing.
    /// Throws <see cref="IOException"/> with a readable message.
    /// </summary>
    public string CreateEmptyPrefab(string folder, string name)
    {
        if (IsPlaying) throw new IOException("Stop the game first: prefab files can't change in play mode.");
        if (name.EndsWith(Prefabs.Extension, StringComparison.OrdinalIgnoreCase)) name = name[..^Prefabs.Extension.Length];
        var full = Path.Combine(folder, name + Prefabs.Extension);
        if (File.Exists(full)) throw new IOException("A prefab with that name already exists.");
        var path = Path.GetRelativePath(Assets.Root, full).Replace('\\', '/');
        var root = new Scene(name).CreateEntity(name);
        Prefabs.Save(root, path);
        OpenPrefabAsset(path);
        return full;
    }

    /// <summary>Makes a variant of a prefab file next to it and opens it for editing.</summary>
    public void CreateVariant(string path)
    {
        if (!CanEditPrefabs("create a variant")) return;
        var stem = path[..^Prefabs.Extension.Length] + " Variant";
        var variant = stem + Prefabs.Extension;
        for (int i = 2; File.Exists(Assets.Path(variant)); i++) variant = $"{stem} {i}{Prefabs.Extension}";
        try
        {
            Prefabs.CreateVariant(path, variant);
            OpenPrefabAsset(variant);
        }
        catch (Exception ex)
        {
            _toasts.Push("Could not create the variant", ex.Message, ToastKind.Error, 8);
        }
    }

    /// <summary>
    /// Places a copy of a prefab, or a model as a tree of entities (at the scene view's center unless given), and selects it.
    /// </summary>
    public Entity? PlacePrefab(string path, Vector3? position = null, Entity? parent = null)
    {
        if (Models.IsModel(path)) return PlaceModel(path, position, parent);
        if (_prefabPath is { } edited && Prefabs.Contains(path, edited))
        {
            _toasts.Push("A prefab can't contain itself", $"{path} has {edited} inside.", ToastKind.Warning, 5);
            return null;
        }
        try
        {
            var at = position ?? MathUtil.Snap(LooksAtXY(_viewCamera) ? _viewCamera.Target with { Z = 0 } : _viewCamera.Target with { Y = 0 }, _settings.MoveSnap);
            if (parent is not null) at = Vector3.Transform(at, Matrix4x4.Invert(parent.Transform.WorldMatrix, out var inv) ? inv : Matrix4x4.Identity);
            RecordChange();
            var e = Prefabs.Instantiate(Scene, path, parent, at);
            Select(e);
            return e;
        }
        catch (Exception ex)
        {
            _toasts.Push("Could not place the prefab", ex.Message, ToastKind.Error, 6);
            return null;
        }
    }

    Entity? PlaceModel(string path, Vector3? position, Entity? parent)
    {
        try
        {
            var at = position ?? MathUtil.Snap(LooksAtXY(_viewCamera) ? _viewCamera.Target with { Z = 0 } : _viewCamera.Target with { Y = 0 }, _settings.MoveSnap);
            if (parent is not null) at = Vector3.Transform(at, Matrix4x4.Invert(parent.Transform.WorldMatrix, out var inv) ? inv : Matrix4x4.Identity);
            if (Models.Get(path) is null) throw new InvalidDataException("The file can't be read; the log says why.");
            RecordChange();
            var e = Models.Instantiate(Scene, path, parent, at);
            Select(e);
            return e;
        }
        catch (Exception ex)
        {
            _toasts.Push("Could not place the model", ex.Message, ToastKind.Error, 6);
            return null;
        }
    }

    public void ApplyPrefab(Entity e)
    {
        if (e.PrefabRoot is not { } root || !CanEditPrefabs("apply to a prefab")) return;
        RecordChange();
        int others = Prefabs.InstancesOf(Scene, root.PrefabPath!).Count() - 1;
        try { Prefabs.Apply(root); }
        catch (Exception ex)
        {
            _toasts.Push("Could not update the prefab", ex.Message, ToastKind.Error, 8);
            return;
        }
        _toasts.Push("Prefab updated", $"{root.PrefabPath} · {others} other cop{(others == 1 ? "y" : "ies")} in this scene updated", ToastKind.Success, 4);
    }

    public void RevertPrefab(Entity e)
    {
        if (e.PrefabRoot is not { } root) return;
        RecordChange();
        Prefabs.Revert(root);
    }

    public void UnpackPrefab(Entity e)
    {
        if (e.PrefabRoot is not { } root) return;
        RecordChange();
        Prefabs.Unpack(root);
    }

    void RevertMember(Component c, ComponentMember m)
    {
        RecordChange();
        Prefabs.RevertMember(c, m);
        Scene.SafeCall(c, c.OnValidate, "OnValidate");
    }

    // ---------------------------------------------------------------- prefab mode

    /// <summary>Opens a prefab file for editing (from the asset browser or an instance).</summary>
    public bool OpenPrefabAsset(string fullPath)
    {
        if (!fullPath.EndsWith(Prefabs.Extension, StringComparison.OrdinalIgnoreCase)) return false;
        var path = Path.IsPathRooted(fullPath) ? Path.GetRelativePath(Assets.Root, fullPath).Replace('\\', '/') : fullPath;
        if (path == _prefabPath) return true;
        if (InPrefabMode) LeavePrefabMode(() => EnterPrefabMode(path));
        else EnterPrefabMode(path);
        return true;
    }

    void EnterPrefabMode(string path)
    {
        Prefabs.Forget(path); // edit what's on disk
        if (Prefabs.Get(path) is not { } data)
        {
            _toasts.Push("Could not open the prefab", path, ToastKind.Error, 6);
            return;
        }
        if (IsPlaying) Stop();
        _stash = new SceneStash(SceneSerializer.ToJson(Scene), Scene.Path, Scene.Name, Dirty, _undo, SelectedId,
            _viewCamera.Target, _viewCamera.OrthoSize, _viewCamera.Distance);
        _undo = new UndoStack();

        var scene = new Scene(data.Name) { Path = path };
        var root = SceneSerializer.DeserializeEntities(scene, (JsonArray)data.Entities.DeepClone(), null, newIds: false)[0];
        Replace(scene);
        Scene.Name = data.Name;
        _prefabPath = path;
        Dirty = false;
        SceneView = true;
        Select(root);
        _expanded.Add(root.Id);
        Frame(root);
    }

    /// <summary>Goes back to the scene (asking to save the prefab first). Copies in the scene pick up the saved prefab.</summary>
    public void LeavePrefabMode(Action? then = null)
    {
        if (_stash is null) return;
        WhenSaved(() =>
        {
            var stash = _stash!;
            _stash = null;
            _prefabPath = null;
            Replace(SceneSerializer.FromJson(stash.Json, stash.Path));
            Scene.Name = stash.Name;
            _undo = stash.Undo;
            Dirty = stash.Dirty;
            SelectedId = stash.Selected;
            _viewCamera.Target = stash.CameraTarget;
            _viewCamera.OrthoSize = stash.OrthoSize;
            _viewCamera.Distance = stash.Distance;
            then?.Invoke();
        });
    }

    bool SavePrefab()
    {
        if (Scene.Roots.Count != 1)
        {
            _toasts.Push("A prefab has one root", "Put everything under a single entity, then save.", ToastKind.Warning, 6);
            return false;
        }
        try
        {
            Prefabs.Save(Scene.Roots[0], _prefabPath!);
            Dirty = false;
            _toasts.Push("Prefab saved", $"{_prefabPath} · copies update when you go back to the scene", ToastKind.Success, 4);
            return true;
        }
        catch (Exception e)
        {
            _toasts.Push("Could not save the prefab", e.Message, ToastKind.Error, 8);
            return false;
        }
    }

    // ---------------------------------------------------------------- UI pieces

    /// <summary>The prefab strip at the top of the Inspector for entities that belong to an instance.</summary>
    void DrawPrefabBar(Entity e)
    {
        if (e.PrefabRoot is not { } root) return;
        var data = Prefabs.Get(root.PrefabPath!);
        int overrides = data is null ? 0 : Prefabs.Overrides(root, data).Count;
        var dl = ImGui.GetWindowDrawList();
        float width = ImGui.GetContentRegionAvail().X;
        var pos = ImGui.GetCursorScreenPos();
        float height = Theme.S(58);
        dl.AddRectFilled(pos, pos + new Vector2(width, height), Theme.U32(Theme.Mix(Theme.Surface, PrefabColor, 0.10f)), Theme.S(8));
        dl.AddRect(pos, pos + new Vector2(width, height), Theme.U32(PrefabColor with { W = 0.35f }), Theme.S(8));
        Icons.Draw(dl, Icon.Prefab, pos + new Vector2(Theme.S(16), Theme.S(17)), Theme.S(12), Theme.U32(PrefabColor));

        var start = ImGui.GetCursorPos();
        ImGui.SetCursorPos(start + new Vector2(Theme.S(30), Theme.S(8)));
        var title = data is null ? $"{Path.GetFileNameWithoutExtension(root.PrefabPath)} (missing)" : data.Name;
        var kind = data?.Base is null ? "Prefab" : "Variant";
        W.Text(e == root ? $"{kind} · {title}" : $"Part of prefab · {title}", PrefabColor, Theme.Medium);
        if (data?.Base is { } origin && ImGui.IsItemHovered()) W.Tooltip($"Follows {origin}, except for its own changes.");
        ImGui.SameLine(0, Theme.S(8));
        W.Text(overrides == 0 ? "matches prefab" : $"{overrides} override{(overrides == 1 ? "" : "s")}", Theme.TextMuted, Theme.Small);

        ImGui.SetCursorPos(start + new Vector2(Theme.S(28), Theme.S(30)));
        ImGui.PushFont(Theme.Small);
        if (ImGui.SmallButton("Open")) OpenPrefabAsset(root.PrefabPath!);
        if (ImGui.IsItemHovered()) W.Tooltip("Edit the prefab itself; every copy follows.");
        ImGui.SameLine();
        ImGui.BeginDisabled(overrides == 0 || data is null || IsPlaying);
        if (ImGui.SmallButton("Apply")) ApplyPrefab(root);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) W.Tooltip("Write this copy's changes into the prefab.");
        ImGui.SameLine();
        if (ImGui.SmallButton("Revert")) RevertPrefab(root);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) W.Tooltip("Throw away this copy's changes.");
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.SmallButton("Unpack")) UnpackPrefab(root);
        if (ImGui.IsItemHovered()) W.Tooltip("Keep the entities but stop following the prefab.");
        ImGui.PopFont();
        ImGui.SetCursorPos(start + new Vector2(0, height + Theme.S(8)));
    }

    /// <summary>Menu rows for the hierarchy's right-click menu.</summary>
    void PrefabMenuItems(Entity e)
    {
        if (e.PrefabRoot is { } root)
        {
            if (MenuRow(Icon.External, "Open prefab")) OpenPrefabAsset(root.PrefabPath!);
            if (MenuRow(Icon.Up, "Apply to prefab")) ApplyPrefab(root);
            if (MenuRow(Icon.Pencil, "Revert to prefab")) RevertPrefab(root);
            if (e == root && MenuRow(Icon.Prefab, "Create variant", null, PrefabColor)) CreatePrefab(e);
            if (e != root && Prefabs.PathOf(e) is { } inner && MenuRow(Icon.External, $"Open {Path.GetFileNameWithoutExtension(inner)}")) OpenPrefabAsset(inner);
            if (MenuRow(Icon.Close, "Unpack prefab")) UnpackPrefab(root);
        }
        else if (!InPrefabMode && MenuRow(Icon.Prefab, "Create prefab", null, PrefabColor)) CreatePrefab(e);
    }

    /// <summary>A "Prefab" submenu listing prefabs to place.</summary>
    void PlacePrefabMenu(Entity? parent)
    {
        var prefabs = PrefabAssets();
        if (!ImGui.BeginMenu("Prefab")) return;
        if (prefabs.Count == 0) W.Text("No prefabs yet. Right-click an entity › Create prefab.", Theme.TextMuted, Theme.Small);
        foreach (var p in prefabs)
            if ((_prefabPath is null || !Prefabs.Contains(p, _prefabPath)) && MenuRow(Icon.Prefab, Path.GetFileNameWithoutExtension(p), null, PrefabColor))
                PlacePrefab(p, parent is null ? null : Vector3.Zero, parent);
        ImGui.EndMenu();
    }

    /// <summary>Toolbar part shown while a prefab is open: a back button and the prefab's name.</summary>
    bool DrawPrefabModeToolbar(Vector2 start)
    {
        if (!InPrefabMode) return false;
        ImGui.SetCursorPos(start);
        if (W.Pill("##backtoscene", _stash!.Name, Icon.ChevronRight, primary: false, height: Theme.S(28))) LeavePrefabMode();
        if (ImGui.IsItemHovered()) W.Tooltip("Back to the scene (copies there pick up the saved prefab)");
        ImGui.SameLine(0, Theme.S(10));
        ImGui.SetCursorPosY(start.Y + (Theme.S(28) - ImGui.GetTextLineHeight()) / 2);
        W.Text($"{(Prefabs.Get(_prefabPath!)?.Base is null ? "Prefab" : "Variant")} · {Scene.Name}", PrefabColor, Theme.Medium);
        if (Dirty)
        {
            ImGui.SameLine(0, Theme.S(6));
            W.Text("•", Theme.TextMuted, Theme.Medium);
        }
        return true;
    }
}
