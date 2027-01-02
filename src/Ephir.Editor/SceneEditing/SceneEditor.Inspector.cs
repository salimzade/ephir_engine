using System.Numerics;
using Ephir.Editor.Ui;
using Ephir.Scenes;
using Ephir.Scenes.Animation;
using Ephir.Scenes.Components;
using Ephir.Scenes.Ui;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

sealed partial class SceneEditor
{
    readonly HashSet<Component> _collapsed = [];
    string _componentSearch = "";
    Component? _componentMenuTarget;
    readonly Dictionary<string, (double Time, string[] Files)> _assetLists = [];

    // ---------------------------------------------------------------- entity inspector

    public void DrawInspector()
    {
        if (Selected is not { } e)
        {
            W.Text("Nothing selected", Theme.Text, Theme.Medium);
            W.Wrapped("Click something in the viewport or the hierarchy to see and edit its components.", Theme.TextMuted,
                ImGui.GetContentRegionAvail().X);
            return;
        }

        ImGui.PushID(e.Id.ToString());

        // Header: active switch and name.
        bool active = e.Active;
        var start = ImGui.GetCursorPos();
        ImGui.SetCursorPosY(start.Y + Theme.S(5));
        if (W.Switch("##active", ref active))
        {
            e.Active = !active; // revert so the snapshot sees the old value
            RecordChange();
            foreach (var each in Selection) each.Active = active;
        }
        if (ImGui.IsItemHovered()) W.Tooltip(e.Active ? "Active: updates and renders" : "Inactive: hidden, no updates");
        ImGui.SameLine(0, Theme.S(10));
        ImGui.SetCursorPosY(start.Y);
        string name = e.Name;
        ImGui.SetNextItemWidth(-1);
        ImGui.PushFont(Theme.Medium);
        if (ImGui.InputText("##name", ref name, 128))
        {
            RecordChange();
            KeepTimelineTargets(() => e.Name = name);
        }
        ImGui.PopFont();
        W.Text(e.Parent is { } p ? $"Child of {p.Name}" : "Scene root", Theme.TextMuted, Theme.Small);
        if (Selection.Count > 1)
            W.Wrapped($"{Selection.Count} selected. This is the active one; changes here go to all of them that have the same component, " +
                "and they move, turn and scale with it.", Theme.Accent, ImGui.GetContentRegionAvail().X, Theme.Small);
        W.Spacing(6);
        DrawPrefabBar(e);

        foreach (var c in e.Components.ToArray())
        {
            ImGui.PushID(c.GetHashCode());
            DrawComponent(c);
            ImGui.PopID();
            W.Spacing(4);
        }

        W.Spacing(4);
        if (W.OutlineButton("##addcomponent", Icon.Plus, "Add component", ImGui.GetContentRegionAvail().X))
        {
            _componentSearch = "";
            ImGui.OpenPopup("##addcomponentmenu");
        }
        DrawAddComponentMenu(e);
        DrawComponentMenu();
        ImGui.PopID();
    }

    void DrawComponent(Component c)
    {
        var dl = ImGui.GetWindowDrawList();
        float width = ImGui.GetContentRegionAvail().X;
        var top = ImGui.GetCursorScreenPos();
        dl.ChannelsSplit(2);
        dl.ChannelsSetCurrent(1);

        // Header row: chevron + name, enabled switch and menu on the right.
        bool collapsed = _collapsed.Contains(c);
        var headerSize = new Vector2(width, Theme.D(34));
        ImGui.InvisibleButton("##header", headerSize - new Vector2(Theme.S(80), 0));
        if (ImGui.IsItemClicked() && !_collapsed.Remove(c)) _collapsed.Add(c);
        Icons.Draw(dl, collapsed ? Icon.ChevronRight : Icon.ChevronDown, top + new Vector2(Theme.S(14), headerSize.Y / 2), Theme.S(9),
            Theme.U32(Theme.TextMuted));
        var type = c.GetType();
        string title = c is MissingComponent m ? $"Missing: {m.TypeName.Split('.')[^1]}" : ComponentTypes.DisplayName(type);
        ImGui.PushFont(Theme.Medium);
        dl.AddText(top + new Vector2(Theme.S(28), (headerSize.Y - ImGui.GetTextLineHeight()) / 2),
            Theme.U32(c is MissingComponent ? Theme.Warning : c.Enabled ? Theme.Text : Theme.TextMuted), title);
        ImGui.PopFont();

        if (c is not Transform)
        {
            ImGui.SetCursorScreenPos(top + new Vector2(width - Theme.S(80), (headerSize.Y - W.SwitchSize.Y) / 2));
            bool enabled = c.Enabled;
            if (W.Switch("##enabled", ref enabled))
            {
                c.Enabled = !enabled;
                RecordChange();
                c.Enabled = enabled;
            }
            if (ImGui.IsItemHovered()) W.Tooltip(c.Enabled ? "Enabled" : "Disabled");
        }
        ImGui.SetCursorScreenPos(top + new Vector2(width - Theme.S(34), (headerSize.Y - Theme.S(28)) / 2));
        if (W.IconButton("##menu", Icon.More, "Component actions"))
        {
            _componentMenuTarget = c;
            ImGui.OpenPopup("##componentmenu");
        }
        ImGui.SetCursorScreenPos(top + new Vector2(0, headerSize.Y));

        // Body.
        if (!collapsed)
        {
            ImGui.Indent(Theme.S(12));
            ImGui.PushItemWidth(-Theme.S(12));
            if (c is MissingComponent missing)
            {
                W.Wrapped($"The class {missing.TypeName} wasn't found. Its saved values are kept and come back when the class does.",
                    Theme.TextMuted, width - Theme.S(36), Theme.Small);
            }
            else
            {
                bool any = false;
                foreach (var member in Members.Of(type))
                {
                    if (!member.IsVisible(c)) continue;
                    any = true;
                    DrawField(c, member, width - Theme.S(24));
                    if (c is MeshRenderer renderer && member.Name == nameof(MeshRenderer.Mesh)) DrawMaterials(renderer, width - Theme.S(24));
                }
                if (!any) W.Text("No settings", Theme.TextMuted, Theme.Small);
                if (c is SpriteAnimator { Asset: not null } sprites &&
                    W.OutlineButton("##editanimation", Icon.Animation, "Edit clips and transitions", width - Theme.S(24)))
                    AnimationRequested?.Invoke(sprites.Animation);
                if (c is BakedLight light) DrawBake(light, width - Theme.S(24));
                if (c is Ephir.Scenes.Navigation.NavMesh navMesh) DrawNavBake(navMesh, width - Theme.S(24));
                if (c is ParticleSystem particles && W.OutlineButton("##particlelooks", Icon.Effects, "Ready effects…", width - Theme.S(24)))
                {
                    _presetTarget = particles;
                    ImGui.OpenPopup("##particlepresets");
                }
                if (c is ParticleSystem) DrawParticlePresets();
                var material = (c as SpriteRenderer)?.Material;
                if (!string.IsNullOrEmpty(material) && File.Exists(Assets.Path(material)) &&
                    W.OutlineButton("##editmaterial", Icon.Palette, "Edit material", width - Theme.S(24)))
                    MaterialRequested?.Invoke(material);
            }
            ImGui.PopItemWidth();
            ImGui.Unindent(Theme.S(12));
            W.Spacing(6);
        }

        var bottom = new Vector2(top.X + width, ImGui.GetCursorScreenPos().Y);
        dl.ChannelsSetCurrent(0);
        dl.AddRectFilled(top, bottom, Theme.U32(Theme.Canvas), Theme.S(10));
        dl.AddRect(top, bottom, Theme.U32(Theme.Border), Theme.S(10));
        dl.ChannelsMerge();
        ImGui.Dummy(new Vector2(width, 0));
    }

    ParticleSystem? _presetTarget;

    void DrawParticlePresets()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(6), Theme.S(6)));
        if (ImGui.BeginPopup("##particlepresets"))
        {
            W.Caption("Replaces the settings of this system");
            foreach (var preset in ParticlePresets.All)
            {
                if (MenuRow(Icon.Effects, preset.Name) && _presetTarget is { IsRemoved: false } target)
                {
                    RecordChange();
                    preset.Apply(target);
                    Scene.SafeCall(target, target.OnValidate, "OnValidate");
                }
                if (ImGui.IsItemHovered()) W.Tooltip(preset.Description);
            }
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    void DrawComponentMenu()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(6), Theme.S(6)));
        if (ImGui.BeginPopup("##componentmenu"))
        {
            if (_componentMenuTarget is { } c && !c.Entity.IsDestroyed)
            {
                if (ScriptSource(c.GetType()) is { } source && MenuRow(Icon.External, "Edit script")) OpenScript(source);
                if (c is not MissingComponent && MenuRow(Icon.Pencil, "Reset to defaults")) ResetComponent(c);
                if (c is not Transform)
                {
                    if (MenuRow(Icon.Up, "Move up")) { RecordChange(); c.Entity.MoveComponent(c, -1); }
                    if (MenuRow(Icon.ChevronDown, "Move down")) { RecordChange(); c.Entity.MoveComponent(c, +1); }
                    if (MenuRow(Icon.Trash, "Remove component", null, Theme.Danger)) { RecordChange(); c.Entity.RemoveComponent(c); }
                }
            }
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    void ResetComponent(Component c)
    {
        RecordChange();
        var fresh = Activator.CreateInstance(c.GetType())!;
        foreach (var m in Members.Of(c.GetType()))
            if (m.Name != nameof(Component.Enabled)) m.SetValue(c, m.GetValue(fresh));
        Scene.SafeCall(c, c.OnValidate, "OnValidate");
    }

    void DrawAddComponentMenu(Entity e)
    {
        ImGui.SetNextWindowSizeConstraints(new Vector2(Theme.S(300), 0), new Vector2(Theme.S(300), Theme.S(420)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(8), Theme.S(8)));
        if (ImGui.BeginPopup("##addcomponentmenu"))
        {
            if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
            W.SearchField("##componentsearch", "Search components", ref _componentSearch);
            W.Spacing(4);
            string? group = null;
            foreach (var type in ComponentTypes.All)
            {
                var path = ComponentTypes.MenuPath(type);
                if (_componentSearch.Length > 0 && !path.Contains(_componentSearch, StringComparison.OrdinalIgnoreCase)) continue;
                int slash = path.LastIndexOf('/');
                var g = slash < 0 ? "" : path[..slash];
                if (g != group)
                {
                    group = g;
                    if (g.Length > 0) W.Caption(g);
                }
                if (MenuRow(ScriptSource(type) is null ? Icon.Cube : Icon.Script, ComponentTypes.DisplayName(type)))
                {
                    RecordChange();
                    // New colliders start out covering what the entity shows (its sprite, block...).
                    if (e.AddComponent(type) is { } added)
                    {
                        if (added is Ephir.Physics.Collider collider) collider.FitToBounds();
                        if (added is Ephir.Physics.Collider2D collider2D) collider2D.FitToBounds();
                    }
                }
            }
            if (ScriptsEnabled && !IsPlaying)
            {
                W.Spacing(4);
                ImGui.Separator();
                W.Spacing(2);
                var label = _componentSearch.Length > 0 && ScriptClassName(_componentSearch) is { } n ? $"New script '{n}'" : "New script…";
                if (MenuRow(Icon.Plus, label, null, Theme.Accent))
                {
                    ImGui.CloseCurrentPopup();
                    if (_componentSearch.Length > 0 && ScriptClassName(_componentSearch) is not null) CreateScript(_componentSearch, e);
                    else RequestNewScript(e);
                }
            }
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    // ---------------------------------------------------------------- fields

    void DrawField(Component c, ComponentMember m, float width)
    {
        float labelWidth = MathF.Min(width * 0.4f, Theme.S(130));
        var start = ImGui.GetCursorPosX();
        // Values that differ from the prefab get a blue bar and a bold label; right-click the label to revert.
        bool overridden = c.Entity.PrefabRoot is not null && Prefabs.IsOverridden(c, m);
        if (overridden)
        {
            var p = ImGui.GetCursorScreenPos();
            ImGui.GetWindowDrawList().AddRectFilled(p + new Vector2(-Theme.S(8), Theme.S(3)), p + new Vector2(-Theme.S(6), ImGui.GetFrameHeight() - Theme.S(3)),
                Theme.U32(PrefabColor), Theme.S(1));
        }
        ImGui.AlignTextToFramePadding();
        ImGui.PushFont(overridden ? Theme.Medium : Theme.Regular);
        ImGui.PushStyleColor(ImGuiCol.Text, overridden ? Theme.Text : Theme.TextSecondary);
        ImGui.TextUnformatted(m.Label);
        ImGui.PopStyleColor();
        ImGui.PopFont();
        // The animator writes these every frame, so an edit here would be lost at once.
        bool animated = c is SpriteRenderer && m.Name is nameof(SpriteRenderer.Texture) or nameof(SpriteRenderer.Columns)
                            or nameof(SpriteRenderer.Rows) or nameof(SpriteRenderer.Frame)
                        && c.GetComponent<SpriteAnimator>() is { Asset: not null };
        // A curve or gradient takes over from the plain start and end values.
        bool replaced = c is ParticleSystem ps && (m.Name == nameof(ParticleSystem.EndSize) && ps.SizeOverLife is not null
            || m.Name is nameof(ParticleSystem.StartColor) or nameof(ParticleSystem.EndColor) && ps.ColorOverLife is not null);
        if (replaced && ImGui.IsItemHovered())
            W.Tooltip(m.Name == nameof(ParticleSystem.EndSize) ? "Size Over Life is used instead." : "Color Over Life is used instead.");
        else if (animated && ImGui.IsItemHovered()) W.Tooltip("Set by the Sprite Animator on this entity: change it in the animation file.");
        else if (ImGui.IsItemHovered() && (m.Tooltip is not null || overridden))
            W.Tooltip((m.Tooltip ?? "") + (overridden ? (m.Tooltip is null ? "" : "\n\n") + "Differs from the prefab. Right-click to revert." : ""));
        if (TrackOf(c, m) is not null)
        {
            var end = new Vector2(ImGui.GetItemRectMax().X + Theme.S(9), (ImGui.GetItemRectMin().Y + ImGui.GetItemRectMax().Y) / 2);
            float r = Theme.S(3.5f);
            ImGui.GetWindowDrawList().AddQuadFilled(end - new Vector2(r, 0), end - new Vector2(0, r), end + new Vector2(r, 0), end + new Vector2(0, r), Theme.U32(Theme.Accent));
        }
        var animator = TimelineOpen && !IsPlaying && TimelineBinding.CanAnimate(m) && c is not TimelinePlayer ? CurrentPlayer() : null;
        if ((overridden || animator is not null) && ImGui.BeginPopupContextItem($"##ov{m.Name}"))
        {
            if (overridden && MenuRow(Icon.Pencil, "Revert to prefab value")) RevertMember(c, m);
            if (animator is not null && TrackOf(c, m) is null && MenuRow(Icon.Timeline, "Animate in the timeline")) AddTrack(animator, c.Entity, c, m.Name, m.GetValue(c));
            ImGui.EndPopup();
        }
        ImGui.SameLine(start + labelWidth);
        ImGui.SetNextItemWidth(width - labelWidth);

        // An animated field shows its value at the playhead, and editing it there sets a key.
        var track = TrackOf(c, m);
        var value = track is { } t ? t.Binding.Sample(_timelineTime) : m.GetValue(c);
        ImGui.PushFont(Theme.Regular);
        ImGui.BeginDisabled(animated || replaced);
        bool changed = MemberValues.ElementType(m.Type) is { } element
            ? ListField(c, m, element, value, start, width, out var result)
            : ValueField("##" + m.Name, c, m, m.Type, value, out result);
        ImGui.EndDisabled();
        ImGui.PopFont();

        if (!changed) return;
        if (track is { } animatedBy)
        {
            SetTimelineKey(animatedBy.Index, result);
            return;
        }
        RecordChange(); // the component still holds the old value here, so the snapshot is the "before"
        var before = m.GetValue(c);
        m.SetValue(c, result);
        Scene.SafeCall(c, c.OnValidate, "OnValidate");
        if (c.Entity == Selected) EditOthers(c, m, before, result);
    }

    /// <summary>
    /// An array or list: the number of elements and a button to add one, then a row for each. An edit gives a new
    /// collection, so the component still holds the old one when the undo step is recorded.
    /// </summary>
    bool ListField(Component c, ComponentMember m, Type element, object? value, float left, float width, out object? result)
    {
        result = value;
        var items = MemberValues.Items(value);
        bool changed = false;
        float button = Theme.S(24), right = left + width - button;
        ImGui.PushID(m.Name);
        W.Text(items.Count switch { 0 => "Empty", 1 => "1 item", var n => $"{n} items" }, Theme.TextMuted);
        ImGui.SameLine(right);
        if (W.IconButton("##add", Icon.Plus, "Add an item", button))
        {
            // Like the last one, which is mostly closer to what's wanted than a zero.
            items.Add(items.Count > 0 ? items[^1] : element == typeof(string) ? "" : element.IsValueType ? Activator.CreateInstance(element) : null);
            changed = true;
        }
        int removed = -1;
        for (int i = 0; i < items.Count; i++)
        {
            ImGui.PushID(i);
            ImGui.SetCursorPosX(left + Theme.S(10));
            ImGui.AlignTextToFramePadding();
            W.Text($"{i}", Theme.TextMuted, Theme.Small);
            float field = left + Theme.S(34);
            ImGui.SameLine(field);
            ImGui.SetNextItemWidth(right - field - Theme.S(6));
            if (ValueField("##item", c, m, element, items[i], out var edited))
            {
                items[i] = edited;
                changed = true;
            }
            ImGui.SameLine(right);
            if (W.IconButton("##remove", Icon.Close, "Remove this item", button)) removed = i;
            ImGui.PopID();
        }
        ImGui.PopID();
        if (removed >= 0) items.RemoveAt(removed);
        if (!changed && removed < 0) return false;
        result = MemberValues.Collection(items, m.Type);
        return true;
    }

    /// <summary>The widget for a value of <paramref name="type"/> (the member's, or that of its elements), as wide as the next item.</summary>
    bool ValueField(string id, Component c, ComponentMember m, Type type, object? value, out object? result)
    {
        result = value;
        bool changed = false;
        switch (value)
        {
            case bool b:
                changed = W.Switch(id, ref b);
                result = b;
                break;
            case int i when m.IsLayer:
                changed = LayerCombo(id, ref i);
                result = i;
                break;
            case int i when m.Range is { } r:
                changed = ImGui.SliderInt(id, ref i, (int)r.Min, (int)r.Max, "%d", SliderFlags(r));
                result = i;
                break;
            case int i:
                changed = ImGui.DragInt(id, ref i, 0.1f);
                result = i;
                break;
            case long l:
                unsafe { changed = ImGui.DragScalar(id, ImGuiDataType.S64, (nint)(&l), 0.1f); }
                result = l;
                break;
            case float f when m.Range is { } r:
                changed = ImGui.SliderFloat(id, ref f, r.Min, r.Max, "%.2f", SliderFlags(r));
                result = f;
                break;
            case float f:
                changed = ImGui.DragFloat(id, ref f, 0.02f, 0, 0, "%.2f");
                result = f;
                break;
            case double d:
                float df = (float)d;
                changed = ImGui.DragFloat(id, ref df, 0.02f, 0, 0, "%.3f");
                result = (double)df;
                break;
            case Vector2 v2:
                changed = ImGui.DragFloat2(id, ref v2, 0.02f, 0, 0, "%.2f");
                result = v2;
                break;
            case Vector3 v3:
                bool degrees = m.Name == nameof(Transform.LocalEulerAngles);
                changed = ImGui.DragFloat3(id, ref v3, degrees ? 0.5f : 0.02f, 0, 0, degrees ? "%.1f°" : "%.2f");
                result = v3;
                break;
            case Vector4 v4:
                changed = ImGui.DragFloat4(id, ref v4, 0.02f, 0, 0, "%.2f");
                result = v4;
                break;
            case Color col:
                var srgb = ToSrgb(col);
                changed = ImGui.ColorEdit4(id, ref srgb, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf | ImGuiColorEditFlags.DisplayHex);
                result = FromSrgb(srgb);
                break;
            case UiAnchor anchor when c is UiTransform ui:
                // Changes the element itself: it stays where it is and only follows other edges from now on.
                AnchorPicker(id, ui, anchor);
                break;
            case Enum en:
                changed = EnumCombo(id, en, out var newEnum);
                result = newEnum;
                break;
            default:
                if (type == typeof(string))
                {
                    var s = (string?)value ?? "";
                    if (m.Asset is { } asset) changed = AssetPicker(id, asset, ref s);
                    else if (c is IMemberChoices mc && mc.Choices(m.Name) is { Count: > 0 } choices) changed = ChoiceCombo(id, choices, ref s);
                    else changed = ImGui.InputText(id, ref s, 1024);
                    result = s;
                }
                else if (type == typeof(Prefab))
                {
                    var s = (value as Prefab)?.Path ?? "";
                    changed = AssetPicker(id, new AssetAttribute(Prefabs.Extension), ref s);
                    result = s.Length == 0 ? null : new Prefab(s);
                }
                else if (type == typeof(Ephir.Scenes.Animation.Timeline))
                {
                    changed = TimelineField(id, c, (Ephir.Scenes.Animation.Timeline?)value, out var timeline);
                    result = timeline;
                }
                else if (type == typeof(Curve))
                {
                    changed = CurveField(id, (Curve?)value, () => DefaultCurve(c, m), m.Tooltip, out var curve);
                    result = curve;
                }
                else if (type == typeof(Gradient))
                {
                    changed = GradientField(id, (Gradient?)value, () => DefaultGradient(c), m.Tooltip, out var gradient);
                    result = gradient;
                }
                else if (type == typeof(Entity))
                {
                    changed = EntityPicker(id, (Entity?)value, out var picked);
                    result = picked;
                }
                else if (typeof(Component).IsAssignableFrom(type))
                {
                    changed = ComponentPicker(id, type, (Component?)value, out var picked);
                    result = picked;
                }
                else W.Text($"({type.Name})", Theme.TextMuted);
                break;
        }
        return changed;
    }

    /// <summary>
    /// Wide ranges (a radius of 0.01 to 50) use a logarithmic scale: on a linear one a single pixel would jump past every
    /// small value.
    /// </summary>
    static ImGuiSliderFlags SliderFlags(RangeAttribute range) =>
        range.Min > 0 && range.Max / range.Min >= 500 ? ImGuiSliderFlags.Logarithmic : ImGuiSliderFlags.None;

    internal static Vector4 ToSrgb(Color c) => new(Encode(c.R), Encode(c.G), Encode(c.B), c.A);
    internal static Color FromSrgb(Vector4 v) => new(Decode(v.X), Decode(v.Y), Decode(v.Z), v.W);
    static float Encode(float c) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1f / 2.4f) - 0.055f;
    static float Decode(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

    static bool LayerCombo(string id, ref int layer)
    {
        var settings = Ephir.Physics.PhysicsSettings.Current;
        bool changed = false;
        if (W.BeginCombo(id, settings.LabelOf(Math.Clamp(layer, 0, 31)), ImGuiComboFlags.HeightLarge))
        {
            for (int i = 0; i < Ephir.Physics.PhysicsSettings.LayerCount; i++)
            {
                // Named layers, the current one and the first free one: 32 bare numbers would only be noise.
                bool firstFree = settings.NameOf(i).Length == 0 && (i == 0 || settings.NameOf(i - 1).Length > 0);
                if (settings.NameOf(i).Length == 0 && i != layer && !firstFree) continue;
                if (ImGui.Selectable(settings.LabelOf(i), i == layer) && i != layer)
                {
                    layer = i;
                    changed = true;
                }
            }
            W.Text("Name layers in the Physics panel", Theme.TextMuted, Theme.Small);
            ImGui.EndCombo();
        }
        return changed;
    }

    /// <summary>A drop-down of the values a component offers for a text field (see <see cref="IMemberChoices"/>).</summary>
    static bool ChoiceCombo(string id, IReadOnlyList<string> choices, ref string value)
    {
        bool changed = false;
        if (!ImGui.BeginCombo(id, value.Length == 0 ? "(none)" : value)) return false;
        foreach (var choice in choices)
        {
            bool selected = choice == value;
            if (ImGui.Selectable(choice, selected) && !selected)
            {
                value = choice;
                changed = true;
            }
            if (selected) ImGui.SetItemDefaultFocus();
        }
        ImGui.EndCombo();
        return changed;
    }

    static bool EnumCombo(string id, Enum value, out Enum result)
    {
        result = value;
        bool changed = false;
        if (W.BeginCombo(id, Members.Nicify(value.ToString())))
        {
            foreach (Enum option in Enum.GetValues(value.GetType()))
            {
                bool selected = option.Equals(value);
                if (ImGui.Selectable(Members.Nicify(option.ToString()), selected) && !selected)
                {
                    result = option;
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }
        return changed;
    }

    bool EntityPicker(string id, Entity? current, out Entity? result)
    {
        result = current;
        bool changed = false;
        var label = current is null ? "None" : current.IsDestroyed ? "Missing" : current.Name;
        if (W.BeginCombo(id, label, ImGuiComboFlags.HeightLarge))
        {
            if (ImGui.Selectable("None", current is null) && current is not null) { result = null; changed = true; }
            foreach (var e in Scene.All())
            {
                ImGui.PushID(e.Id.ToString());
                var depth = 0;
                for (var p = e.Parent; p is not null; p = p.Parent) depth++;
                if (ImGui.Selectable(new string(' ', depth * 3) + e.Name, e == current) && e != current)
                {
                    result = e;
                    changed = true;
                }
                ImGui.PopID();
            }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered() && DraggedEntity is null) W.Tooltip("Pick an entity, or drag one here from the hierarchy");
        if (ImGui.BeginDragDropTarget())
        {
            if (AcceptEntity() is { } dropped && dropped != current)
            {
                result = dropped;
                changed = true;
            }
            ImGui.EndDragDropTarget();
        }
        return changed;
    }

    /// <summary>Picks a component of a type from the scene, by the entity it's on.</summary>
    bool ComponentPicker(string id, Type type, Component? current, out Component? result)
    {
        result = current;
        bool changed = false;
        var kind = ComponentTypes.DisplayName(type);
        var label = current is null ? "None" : current.IsRemoved ? "Missing" : current.Entity.Name;
        if (W.BeginCombo(id, label, ImGuiComboFlags.HeightLarge))
        {
            if (ImGui.Selectable("None", current is null) && current is not null) { result = null; changed = true; }
            int row = 0;
            foreach (var e in Scene.All())
            {
                var fitting = e.Components.Where(type.IsInstanceOfType).ToList();
                for (int i = 0; i < fitting.Count; i++)
                {
                    ImGui.PushID(row++);
                    var name = fitting.Count == 1 ? e.Name : $"{e.Name} · {ComponentTypes.DisplayName(fitting[i].GetType())} {i + 1}";
                    if (ImGui.Selectable(name, fitting[i] == current) && fitting[i] != current)
                    {
                        result = fitting[i];
                        changed = true;
                    }
                    ImGui.PopID();
                }
            }
            if (row == 0) W.Text($"No entity has a {kind}", Theme.TextMuted, Theme.Small);
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered() && DraggedEntity is null) W.Tooltip($"Pick a {kind}, or drag an entity that has one here from the hierarchy");
        if (ImGui.BeginDragDropTarget())
        {
            if (AcceptEntity()?.Components.FirstOrDefault(type.IsInstanceOfType) is { } dropped && dropped != current)
            {
                result = dropped;
                changed = true;
            }
            ImGui.EndDragDropTarget();
        }
        return changed;
    }

    internal bool AssetPicker(string id, AssetAttribute asset, ref string path)
    {
        bool changed = false;
        var label = path.Length == 0 ? "None" : Path.GetFileName(path);
        if (path.Length > 0 && !File.Exists(Assets.Path(path))) label += "  (missing)";
        if (W.BeginCombo(id, label, ImGuiComboFlags.HeightLarge))
        {
            if (ImGui.Selectable("None", path.Length == 0) && path.Length > 0) { path = ""; changed = true; }
            foreach (var file in AssetFiles(asset.Extensions))
            {
                if (ImGui.Selectable(file, file == path) && file != path)
                {
                    path = file;
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }
        var dragged = DraggedAsset?.Invoke();
        bool fits = dragged is not null && AssetFits(dragged, asset.Extensions) && IsDraggingAsset();
        if (fits)
        {
            // While an asset that fits is dragged, the fields that take it light up.
            var (min, max) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
            bool over = ImGui.IsMouseHoveringRect(min, max);
            ImGui.GetWindowDrawList().AddRect(min, max, Theme.U32(Theme.Accent), Theme.S(6), ImDrawFlags.None, over ? 2.5f : 1.2f);
        }
        if (ImGui.IsItemHovered() && !IsDraggingAsset())
            W.Tooltip(path.Length > 0 ? $"{path}\nPick another, or drag one here from the Assets panel" : "Pick an asset, or drag one here from the Assets panel");
        if (fits && ImGui.BeginDragDropTarget())
        {
            unsafe
            {
                if (ImGui.AcceptDragDropPayload(Ephir.Editor.Panels.AssetBrowser.AssetPayload).NativePtr != null && dragged != path)
                {
                    path = dragged!;
                    changed = true;
                }
            }
            ImGui.EndDragDropTarget();
        }
        return changed;
    }

    static bool AssetFits(string path, string[] extensions) =>
        File.Exists(Assets.Path(path)) &&
        (extensions.Length == 0 || extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase));

    static unsafe bool IsDraggingAsset() =>
        ImGui.GetDragDropPayload() is { NativePtr: not null } payload && payload.IsDataType(Ephir.Editor.Panels.AssetBrowser.AssetPayload);

    /// <summary>Asset-relative paths with the given extensions (cached for a couple of seconds).</summary>
    public string[] AssetFiles(string[] extensions)
    {
        var key = string.Join('|', extensions);
        double now = ImGui.GetTime();
        if (_assetLists.TryGetValue(key, out var cached) && now - cached.Time < 2) return cached.Files;
        string[] files;
        try
        {
            var root = Assets.Root;
            files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Where(f => extensions.Length == 0 || extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
                .Where(f => !f.Split('/').Any(part => part.StartsWith('.')) && !f.EndsWith(AssetDatabase.MetaExtension, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (IOException) { files = []; }
        _assetLists[key] = (now, files);
        return files;
    }
}
