using System.Numerics;
using Ephir.Editor.Panels;
using Ephir.Graphics;
using Ephir.Editor.Ui;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

/// <summary>
/// The materials of a Mesh Renderer in the inspector: one for the whole model and one for each of its parts, each from
/// any .mat or a new one made from a ready look (<see cref="MaterialPresets"/>); and materials dropped on the viewport.
/// </summary>
partial class SceneEditor
{
    const int AllParts = -1;
    static readonly AssetAttribute MaterialAsset = new(Material.Extension);
    (MeshRenderer Renderer, int Slot)? _materialMenu;
    /// <summary>The box of what a dragged material would go on, and the frame it was found in.</summary>
    (Bounds Box, int Frame)? _dropHighlight;

    void DrawDropHighlight(RenderContext ctx)
    {
        if (_dropHighlight is not { } h || ImGui.GetFrameCount() - h.Frame > 1) return;
        ctx.DrawBox(h.Box, Linear(Theme.Accent, 1f), overlay: true);
    }

    void DrawMaterials(MeshRenderer r, float width)
    {
        var parts = r.Parts;
        W.Spacing(2);
        MaterialRow(r, AllParts, parts.Count == 0 ? "Material" : "All Parts", width,
            "Replaces all of the model's own materials. One without a texture keeps the model's texture and colors. " +
            "The button on the right makes a new one from a ready look.");
        foreach (int slot in parts)
        {
            ImGui.PushID(slot);
            MaterialRow(r, slot, "  " + r.PartName(slot), width,
                $"In the place of the model's material '{r.PartName(slot)}', over All Parts. Empty: as above. " +
                "Drop a material on the part in the viewport to set it too.");
            ImGui.PopID();
        }
        DrawMaterialMenu();
    }

    void MaterialRow(MeshRenderer r, int slot, string label, float width, string tooltip)
    {
        float labelWidth = MathF.Min(width * 0.4f, Theme.S(130)), button = ImGui.GetFrameHeight();
        float start = ImGui.GetCursorPosX();
        var member = Members.Of(typeof(MeshRenderer)).First(m => m.Name == (slot == AllParts ? nameof(MeshRenderer.Material) : nameof(MeshRenderer.PartMaterials)));
        bool overridden = r.Entity.PrefabRoot is not null && Prefabs.IsOverridden(r, member);
        if (overridden)
        {
            var p = ImGui.GetCursorScreenPos();
            ImGui.GetWindowDrawList().AddRectFilled(p + new Vector2(-Theme.S(8), Theme.S(3)), p + new Vector2(-Theme.S(6), ImGui.GetFrameHeight() - Theme.S(3)),
                Theme.U32(PrefabColor), Theme.S(1));
        }
        string path = slot == AllParts ? r.Material : r.PartMaterial(slot);
        ImGui.AlignTextToFramePadding();
        ImGui.PushFont(overridden ? Theme.Medium : Theme.Regular);
        W.Text(Fit(label, labelWidth - Theme.S(6)), slot == AllParts || path.Length > 0 ? Theme.TextSecondary : Theme.TextMuted);
        ImGui.PopFont();
        if (ImGui.IsItemHovered()) W.Tooltip(tooltip + (overridden ? "\n\nDiffers from the prefab." : ""));

        ImGui.SameLine(start + labelWidth);
        ImGui.SetNextItemWidth(width - labelWidth - button - ImGui.GetStyle().ItemSpacing.X);
        if (AssetPicker("##material", MaterialAsset, ref path)) SetMaterial(r, slot, path);
        ImGui.SameLine();
        if (W.IconButton("##looks", Icon.Palette, "Ready looks and more", button))
        {
            _materialMenu = (r, slot);
            ImGui.OpenPopup("##materialmenu");
        }
    }

    void SetMaterial(MeshRenderer r, int slot, string path)
    {
        RecordChange();
        if (slot == AllParts) r.Material = path;
        else r.SetPartMaterial(slot, path);
    }

    static string Fit(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width) return text;
        while (text.Length > 1 && ImGui.CalcTextSize(text + "…").X > width) text = text[..^1];
        return text + "…";
    }

    void DrawMaterialMenu()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(6), Theme.S(6)));
        if (ImGui.BeginPopup("##materialmenu"))
        {
            if (_materialMenu is { } target && !target.Renderer.IsRemoved)
            {
                var (r, slot) = target;
                string path = slot == AllParts ? r.Material : r.PartMaterial(slot);
                W.Caption(slot == AllParts ? "New material for the whole model" : $"New material for {r.PartName(slot)}");
                foreach (var preset in MaterialPresets.All)
                {
                    if (MenuRow(Icon.Palette, preset.Name)) CreateFromPreset(r, slot, preset);
                    if (ImGui.IsItemHovered()) W.Tooltip(preset.Description + ".\nSaved in Assets/Materials; change it with Edit.");
                }
                ImGui.Separator();
                if (path.Length > 0 && File.Exists(Assets.Path(path)) && MenuRow(Icon.Pencil, "Edit material")) MaterialRequested?.Invoke(path);
                if (r.Model.Length > 0)
                {
                    var model = Path.GetFileNameWithoutExtension(r.Model);
                    if (MenuRow(Icon.Cube, $"Same on every {model}")) ApplyEverywhere(r, slot, path, sameModel: true);
                    if (ImGui.IsItemHovered())
                        W.Tooltip($"Every Mesh Renderer in the scene with {Path.GetFileName(r.Model)} gets {(path.Length > 0 ? Path.GetFileName(path) : "its own material")} here.");
                    if (slot != AllParts && MenuRow(Icon.Tiles, $"Same on every part named '{r.PartName(slot)}'"))
                        ApplyEverywhere(r, slot, path, sameModel: false);
                    if (slot != AllParts && ImGui.IsItemHovered())
                        W.Tooltip("Any model in the scene: models exported together often share their material's name (a texture atlas).");
                }
                if (path.Length > 0 && MenuRow(Icon.Trash, slot == AllParts ? "Use the model's own materials" : "Use the material above"))
                    SetMaterial(r, slot, "");
            }
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    void CreateFromPreset(MeshRenderer r, int slot, MaterialPreset preset)
    {
        var name = r.Model.Length > 0 ? Path.GetFileNameWithoutExtension(r.Model) : r.Entity.Name;
        if (slot != AllParts) name += "_" + r.PartName(slot);
        name = string.Concat((name + "_" + preset.Name).Select(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_'));
        var asset = $"Materials/{name}{Material.Extension}";
        for (int i = 2; File.Exists(Assets.Path(asset)); i++) asset = $"Materials/{name}_{i}{Material.Extension}";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Assets.Path(asset))!);
            Materials.Save(preset.Create(), asset);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _toasts.Push("Could not save the material", e.Message, ToastKind.Error, 6);
            return;
        }
        SetMaterial(r, slot, asset);
        MaterialRequested?.Invoke(asset);
    }

    void ApplyEverywhere(MeshRenderer from, int slot, string path, bool sameModel)
    {
        var partName = slot == AllParts ? null : from.PartName(slot);
        var changes = new List<(MeshRenderer Renderer, int Slot)>();
        foreach (var e in Scene.All())
            foreach (var r in e.Components.OfType<MeshRenderer>())
            {
                if (sameModel)
                {
                    if (!string.Equals(r.Model, from.Model, StringComparison.OrdinalIgnoreCase)) continue;
                    if ((slot == AllParts ? r.Material : r.PartMaterial(slot)) != path) changes.Add((r, slot));
                }
                else
                    foreach (int s in r.Parts)
                        if (r.PartName(s) == partName && r.PartMaterial(s) != path) changes.Add((r, s));
            }
        if (changes.Count == 0)
        {
            _toasts.Push("Nothing to change", "They all have it already.", ToastKind.Info, 3);
            return;
        }
        RecordChange();
        foreach (var (r, s) in changes)
            if (s == AllParts) r.Material = path;
            else r.SetPartMaterial(s, path);
        _toasts.Push($"Changed {changes.Count} {(changes.Count == 1 ? "renderer" : "renderers")}", "Ctrl+Z takes it back.", ToastKind.Info, 3);
    }

    // ---------------------------------------------------------------- dropped on the viewport

    /// <summary>A .mat dragged over the viewport: the part under the mouse gets it on release.</summary>
    bool DropMaterial(Camera cam, Vector2 origin, Vector2 size)
    {
        if (DraggedAsset?.Invoke() is not { } path || !path.EndsWith(Material.Extension, StringComparison.OrdinalIgnoreCase)) return false;
        unsafe
        {
            if (ImGui.AcceptDragDropPayload(AssetBrowser.AssetPayload, ImGuiDragDropFlags.AcceptBeforeDelivery | ImGuiDragDropFlags.AcceptNoDrawDefaultRect).NativePtr == null)
                return true;
        }
        var ray = cam.ScreenPointToRay(ImGui.GetMousePos() - origin, (int)size.X, (int)size.Y);
        if (PartUnder(ray) is not { } hit) return true;
        var (r, slot) = hit;
        if (r.GetBounds() is { } box) _dropHighlight = (box, ImGui.GetFrameCount());
        ImGui.SetTooltip($"{Path.GetFileName(path)}  →  {r.Entity.Name}{(slot == AllParts ? "" : " · " + r.PartName(slot))}");
        bool dropped;
        unsafe { dropped = ImGui.GetDragDropPayload() is { NativePtr: not null } payload && payload.IsDelivery(); }
        if (dropped) SetMaterial(r, slot, path);
        return true;
    }

    /// <summary>The Mesh Renderer and part nearest along the ray; the whole renderer when its part can't be told.</summary>
    (MeshRenderer Renderer, int Slot)? PartUnder(Ray ray)
    {
        (MeshRenderer, int, float)? best = null;
        foreach (var e in Scene.All())
        {
            if (!e.ActiveInHierarchy) continue;
            foreach (var r in e.Components.OfType<MeshRenderer>())
            {
                if (!r.Enabled || r.GetBounds() is not { } box || box.Intersect(ray) is not { } near || best is { } b && near > b.Item3) continue;
                if (r.RaycastPart(ray) is { } hit)
                {
                    if (best is null || hit.Distance < best.Value.Item3) best = (r, r.Parts.Count > 1 ? hit.Slot : AllParts, hit.Distance);
                }
                else if (IsSkinned(r) && (best is null || near < best.Value.Item3))
                    best = (r, AllParts, near); // bones move it, so its triangles aren't where the model has them: its box will do
            }
        }
        return best is { } found ? (found.Item1, found.Item2) : null;
    }

    static bool IsSkinned(MeshRenderer r) => r.Source is { } s && s.Mesh.Parts.Any(p => p.Skin is { Length: > 0 });
}
