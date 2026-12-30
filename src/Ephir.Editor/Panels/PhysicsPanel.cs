using System.Numerics;
using Ephir.Editor.Ui;
using Ephir.Physics;
using ImGuiNET;

namespace Ephir.Editor.Panels;

/// <summary>The Physics panel: gravity, layer names and the matrix of which layers collide (Assets/Physics.json).</summary>
sealed class PhysicsPanel(Toasts toasts, Action<PhysicsSettings> apply)
{
    bool _dirty;

    public void DrawPanel()
    {
        var settings = PhysicsSettings.Current;
        W.Wrapped($"For 3D and 2D physics in every scene. Saved in Assets/{PhysicsSettings.FileName}.", Theme.TextMuted,
            ImGui.GetContentRegionAvail().X, Theme.Small);
        W.Spacing(10);

        W.Text("Gravity", Theme.Text, Theme.Medium);
        var gravity = settings.Gravity;
        ImGui.SetNextItemWidth(MathF.Min(Theme.S(280), ImGui.GetContentRegionAvail().X));
        if (ImGui.DragFloat3("##gravity", ref gravity, 0.05f, 0, 0, "%.2f"))
        {
            settings.Gravity = gravity;
            _dirty = true;
        }
        if (ImGui.IsItemHovered()) W.Tooltip("Meters per second squared. Earth: 0, -9.81, 0. For a top-down 2D game: 0, 0, 0.");
        W.Spacing(12);

        W.Text("Layers", Theme.Text, Theme.Medium);
        W.Wrapped("Name a layer to use it. A tick means the two layers collide.", Theme.TextMuted, ImGui.GetContentRegionAvail().X, Theme.Small);
        W.Spacing(6);
        // Named layers, plus one empty row to add the next.
        var rows = Enumerable.Range(0, PhysicsSettings.LayerCount).Where(i => i == 0 || settings.NameOf(i).Length > 0).ToList();
        int free = Enumerable.Range(0, PhysicsSettings.LayerCount).FirstOrDefault(i => !rows.Contains(i), -1);
        DrawMatrix(settings, rows);
        if (free > 0) DrawName(settings, free, "Add a layer…");

        if (!_dirty || ImGui.IsAnyItemActive()) return;
        _dirty = false;
        apply(settings);
        try { settings.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            toasts.Push("Physics", $"Couldn't save {PhysicsSettings.FileName}: {e.Message}", ToastKind.Error, 8);
        }
    }

    void DrawName(PhysicsSettings settings, int layer, string hint)
    {
        ImGui.PushID(layer);
        ImGui.AlignTextToFramePadding();
        W.Text(layer.ToString(), Theme.TextMuted, Theme.Small);
        ImGui.SameLine(Theme.S(28));
        ImGui.SetNextItemWidth(Theme.S(130));
        var name = settings.NameOf(layer);
        if (ImGui.InputTextWithHint("##name", hint, ref name, 32, ImGuiInputTextFlags.EnterReturnsTrue) ||
            ImGui.IsItemDeactivatedAfterEdit())
        {
            settings.Rename(layer, name);
            _dirty = true;
        }
        ImGui.PopID();
    }

    void DrawMatrix(PhysicsSettings settings, List<int> rows)
    {
        // A triangle: each pair appears once, columns run backwards so the last layer has one box.
        float left = ImGui.GetCursorPosX() + Theme.S(170), cell = ImGui.GetFrameHeight() + Theme.S(6);
        for (int r = 0; r < rows.Count; r++)
        {
            DrawName(settings, rows[r], "(unnamed)");
            for (int c = rows.Count - 1; c >= r; c--)
            {
                ImGui.SameLine(left + (rows.Count - 1 - c) * cell);
                bool collide = settings.Collide(rows[r], rows[c]);
                if (ImGui.Checkbox($"##{r}-{c}", ref collide))
                {
                    settings.SetCollide(rows[r], rows[c], collide);
                    _dirty = true;
                }
                if (ImGui.IsItemHovered())
                    W.Tooltip($"{settings.LabelOf(rows[r])} and {settings.LabelOf(rows[c])} {(collide ? "collide" : "pass through each other")}");
            }
        }
    }
}
