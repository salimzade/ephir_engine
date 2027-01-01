using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ephir.Editor.Ui;
using Ephir.Scenes;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

/// <summary>Whether align lines the selection up on its smallest, middle or largest coordinate.</summary>
public enum AlignTo { Min, Center, Max }

/// <summary>
/// More than one entity selected: <see cref="Selected"/> is the active one (the inspector and handles show it) and the
/// others come along when it is moved, rotated, scaled, edited, copied, duplicated or deleted. Also align and distribute.
/// </summary>
partial class SceneEditor
{
    /// <summary>Selected besides <see cref="Selected"/>, in the order they were picked.</summary>
    readonly List<Guid> _alsoSelected = [];

    /// <summary>What goes on the clipboard: entities with their children, as in a scene file.</summary>
    const string ClipboardMark = "ephirEntities";

    /// <summary>Everything selected, the active one first.</summary>
    public IReadOnlyList<Entity> Selection
    {
        get
        {
            if (Selected is not { } first) return [];
            var list = new List<Entity> { first };
            foreach (var id in _alsoSelected)
                if (Scene.FindById(id) is { IsDestroyed: false } e && e != first) list.Add(e);
            return list;
        }
    }

    /// <summary>The selection without entities whose parent (or grandparent…) is selected too: those move with it anyway.</summary>
    public IReadOnlyList<Entity> SelectionRoots
    {
        get
        {
            var all = Selection;
            return all.Where(e => !all.Any(other => other != e && e.IsSelfOrDescendantOf(other))).ToList();
        }
    }

    public bool IsSelected(Entity e) => SelectedId == e.Id || _alsoSelected.Contains(e.Id);

    /// <summary>Ctrl+click: adds an entity to the selection and makes it the active one, or takes it out.</summary>
    public void ToggleSelect(Entity e)
    {
        if (SelectedId is not { } active)
        {
            Select(e);
            return;
        }
        if (active == e.Id)
        {
            // The last one picked before it becomes the active one.
            var next = _alsoSelected.Select(id => Scene.FindById(id)).LastOrDefault(x => x is not null);
            if (next is not null) _alsoSelected.Remove(next.Id);
            SelectedId = next?.Id;
        }
        else if (!_alsoSelected.Remove(e.Id))
        {
            _alsoSelected.Add(active);
            SelectedId = e.Id;
            Reveal(e);
        }
        SelectionChanged?.Invoke();
    }

    /// <summary>Selects these, the first one active.</summary>
    public void SelectAll(IReadOnlyList<Entity> entities)
    {
        Select(entities.Count > 0 ? entities[0] : null);
        foreach (var e in entities.Skip(1))
            if (!_alsoSelected.Contains(e.Id)) _alsoSelected.Add(e.Id);
    }

    /// <summary>Shift+click in the hierarchy: everything between the active row and this one, as the rows are shown.</summary>
    void SelectRange(Entity to)
    {
        int a = Selected is { } from ? _rowOrder.IndexOf(from.Id) : -1, b = _rowOrder.IndexOf(to.Id);
        if (a < 0 || b < 0)
        {
            Select(to);
            return;
        }
        var keepActive = SelectedId!.Value;
        foreach (var id in _rowOrder.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1))
            if (id != keepActive && !_alsoSelected.Contains(id)) _alsoSelected.Add(id);
        SelectionChanged?.Invoke();
    }

    /// <summary>The hierarchy rows in the order they were last drawn, for Shift+click; and those of this frame so far.</summary>
    readonly List<Guid> _rowOrder = [], _rowsDrawn = [];

    // ---------------------------------------------------------------- acting on all of them

    public void DeleteSelection()
    {
        var roots = SelectionRoots;
        if (roots.Count == 0) return;
        RecordChange();
        Select(null);
        foreach (var e in roots) Scene.Destroy(e);
    }

    public void DuplicateSelection()
    {
        var roots = SelectionRoots;
        if (roots.Count <= 1)
        {
            if (roots.Count == 1) Duplicate(roots[0]);
            return;
        }
        RecordChange();
        var copies = new List<Entity>();
        foreach (var e in roots)
        {
            var copy = Scene.Instantiate(e, e.Parent);
            copy.SetParent(e.Parent, keepWorldPosition: false, e.SiblingIndex + 1);
            copy.Name = e.Name;
            copies.Add(copy);
        }
        SelectAll(copies);
    }

    /// <summary>Puts the selection (with children) on the system clipboard, as JSON. It pastes into any scene of the project.</summary>
    public void CopySelection()
    {
        var roots = SelectionRoots;
        if (roots.Count == 0) return;
        var data = new JsonObject
        {
            [ClipboardMark] = 1,
            ["parent"] = roots[0].Parent?.Id.ToString("N"),
            ["entities"] = SceneSerializer.SerializeEntities(roots),
        };
        ImGui.SetClipboardText(data.ToJsonString());
        _toasts.Push(roots.Count == 1 ? $"Copied {roots[0].Name}" : $"Copied {roots.Count} entities", "Ctrl+V pastes them, in this scene or another.",
            ToastKind.Info, 2);
    }

    /// <summary>Pastes entities copied with <see cref="CopySelection"/>: next to the same parent when it's in this scene, else at the root.</summary>
    public void Paste()
    {
        if (IsPlaying) return;
        JsonObject? data;
        try { data = JsonNode.Parse(ImGui.GetClipboardText() ?? "") as JsonObject; }
        catch (JsonException) { return; }
        if (data?[ClipboardMark] is null || data["entities"] is not JsonArray entities) return;
        Entity? parent = data["parent"]?.GetValue<string>() is { } id && Guid.TryParse(id, out var guid) ? Scene.FindById(guid) : null;
        if (Selected is { } active && SelectionRoots.Count == 1 && active.Parent == parent) parent = active.Parent; // as siblings
        RecordChange();
        var pasted = SceneSerializer.DeserializeEntities(Scene, (JsonArray)entities.DeepClone(), parent, newIds: true, awake: !IsPlaying);
        SelectAll(pasted);
    }

    // ---------------------------------------------------------------- align and distribute

    /// <summary>Lines the selection up along one world axis (0 X, 1 Y, 2 Z) on the active entity's coordinate, or their smallest or largest.</summary>
    public void Align(int axis, AlignTo to)
    {
        var roots = SelectionRoots;
        if (roots.Count < 2) return;
        float Get(Vector3 v) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
        var values = roots.Select(e => Get(e.Transform.Position)).ToList();
        float target = to switch { AlignTo.Min => values.Min(), AlignTo.Max => values.Max(), _ => Get(roots[0].Transform.Position) };
        RecordChange();
        foreach (var e in roots)
        {
            var p = e.Transform.Position;
            e.Transform.Position = axis == 0 ? p with { X = target } : axis == 1 ? p with { Y = target } : p with { Z = target };
        }
    }

    /// <summary>Spaces the selection evenly along one world axis, between the two that are farthest apart.</summary>
    public void Distribute(int axis)
    {
        var roots = SelectionRoots;
        if (roots.Count < 3) return;
        float Get(Vector3 v) => axis == 0 ? v.X : axis == 1 ? v.Y : v.Z;
        var sorted = roots.OrderBy(e => Get(e.Transform.Position)).ToList();
        float first = Get(sorted[0].Transform.Position), last = Get(sorted[^1].Transform.Position);
        RecordChange();
        for (int i = 1; i < sorted.Count - 1; i++)
        {
            float v = first + (last - first) * i / (sorted.Count - 1);
            var p = sorted[i].Transform.Position;
            sorted[i].Transform.Position = axis == 0 ? p with { X = v } : axis == 1 ? p with { Y = v } : p with { Z = v };
        }
    }

    /// <summary>Puts each selected entity down on what is below it (its lowest point on the surface), or on the ground plane.</summary>
    public void DropToGround()
    {
        var roots = SelectionRoots;
        if (roots.Count == 0) return;
        RecordChange();
        foreach (var e in roots)
        {
            var box = BoundsOf(e);
            float bottom = box?.Min.Y ?? e.Transform.Position.Y;
            var from = new Vector3(e.Transform.Position.X, bottom + 0.01f, e.Transform.Position.Z);
            float ground = Scene.Raycast(new Ray(from, -Vector3.UnitY), other => !other.IsSelfOrDescendantOf(e)) is { } hit ? from.Y - hit.Distance : 0f;
            if (ground > from.Y) continue; // nothing below
            e.Transform.Position -= new Vector3(0, bottom - ground, 0);
        }
    }

    internal void AlignMenu()
    {
        var roots = SelectionRoots;
        string[] axes = ["X", "Y", "Z"];
        ImGui.BeginDisabled(roots.Count < 2);
        if (ImGui.BeginMenu("Align"))
        {
            for (int axis = 0; axis < 3; axis++)
            {
                if (MenuRow(Icon.Move, $"{axes[axis]} to the active one")) Align(axis, AlignTo.Center);
                if (MenuRow(Icon.Move, $"{axes[axis]} to the smallest")) Align(axis, AlignTo.Min);
                if (MenuRow(Icon.Move, $"{axes[axis]} to the largest")) Align(axis, AlignTo.Max);
                if (axis < 2) ImGui.Separator();
            }
            ImGui.EndMenu();
        }
        ImGui.EndDisabled();
        ImGui.BeginDisabled(roots.Count < 3);
        if (ImGui.BeginMenu("Distribute evenly"))
        {
            for (int axis = 0; axis < 3; axis++)
                if (MenuRow(Icon.Move, $"Along {axes[axis]}")) Distribute(axis);
            ImGui.EndMenu();
        }
        ImGui.EndDisabled();
        if (MenuRow(Icon.ChevronDown, "Drop to ground")) DropToGround();
    }

    // ---------------------------------------------------------------- the others follow the active one

    /// <summary>The transforms of the other selected roots when a move, rotation or scale began.</summary>
    readonly List<(Entity Entity, Vector3 Position, Quaternion Rotation, Vector3 Scale)> _followers = [];

    void BeginFollowing(Entity active)
    {
        _followers.Clear();
        foreach (var e in SelectionRoots)
            if (e != active && !e.IsSelfOrDescendantOf(active) && !active.IsSelfOrDescendantOf(e))
                _followers.Add((e, e.Transform.Position, e.Transform.Rotation, e.Transform.LocalScale));
    }

    /// <summary>Gives the others what the active one got since it started: a move, a turn about its pivot, a scale.</summary>
    void Follow(Vector3 startPosition, Quaternion startRotation, Vector3 startScale, Transform now)
    {
        if (_followers.Count == 0) return;
        var move = now.Position - startPosition;
        var turn = Quaternion.Normalize(now.Rotation * Quaternion.Inverse(startRotation));
        bool turned = MathF.Abs(Quaternion.Dot(turn, Quaternion.Identity)) < 0.999999f;
        var factor = new Vector3(Ratio(now.LocalScale.X, startScale.X), Ratio(now.LocalScale.Y, startScale.Y), Ratio(now.LocalScale.Z, startScale.Z));
        foreach (var (e, position, rotation, scale) in _followers)
        {
            if (e.IsDestroyed) continue;
            var t = e.Transform;
            t.Position = turned ? startPosition + Vector3.Transform(position - startPosition, turn) + move : position + move;
            if (turned) t.Rotation = Quaternion.Normalize(turn * rotation);
            t.LocalScale = scale * factor;
        }
    }

    static float Ratio(float now, float start) => MathF.Abs(start) < 1e-6f ? 1f : now / start;

    /// <summary>
    /// What another selected entity's member gets when the active one's changed from <paramref name="before"/> to
    /// <paramref name="after"/>: for vectors and colors only the parts that changed, so typing one X doesn't stack them all.
    /// </summary>
    internal static object? Merged(object? before, object? after, object? theirs) => (before, after, theirs) switch
    {
        (Vector3 b, Vector3 a, Vector3 t) => new Vector3(b.X != a.X ? a.X : t.X, b.Y != a.Y ? a.Y : t.Y, b.Z != a.Z ? a.Z : t.Z),
        (Vector2 b, Vector2 a, Vector2 t) => new Vector2(b.X != a.X ? a.X : t.X, b.Y != a.Y ? a.Y : t.Y),
        (Vector4 b, Vector4 a, Vector4 t) => new Vector4(b.X != a.X ? a.X : t.X, b.Y != a.Y ? a.Y : t.Y, b.Z != a.Z ? a.Z : t.Z, b.W != a.W ? a.W : t.W),
        (Color b, Color a, Color t) => new Color(b.R != a.R ? a.R : t.R, b.G != a.G ? a.G : t.G, b.B != a.B ? a.B : t.B, b.A != a.A ? a.A : t.A),
        _ => after,
    };

    /// <summary>The same component on another entity: the one of the same type at the same place among those of its type.</summary>
    internal static Component? Counterpart(Component c, Entity other)
    {
        var type = c.GetType();
        int index = c.Entity.Components.Where(x => x.GetType() == type).TakeWhile(x => x != c).Count();
        return other.Components.Where(x => x.GetType() == type).ElementAtOrDefault(index);
    }

    /// <summary>After the active entity's member changed: the other selected entities that have the component get it too.</summary>
    void EditOthers(Component c, ComponentMember m, object? before, object? after)
    {
        foreach (var other in Selection.Skip(1))
        {
            if (Counterpart(c, other) is not { } theirs) continue;
            m.SetValue(theirs, Merged(before, after, m.GetValue(theirs)));
            Scene.SafeCall(theirs, theirs.OnValidate, "OnValidate");
        }
    }
}
