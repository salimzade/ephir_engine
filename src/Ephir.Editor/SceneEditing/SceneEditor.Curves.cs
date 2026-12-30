using System.Numerics;
using Ephir.Editor.Ui;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

/// <summary>Inspector fields for <see cref="Curve"/> and <see cref="Gradient"/>: a preview that opens an editor.</summary>
sealed partial class SceneEditor
{
    int _selectedKey;      // in the open curve or gradient editor
    float _curveTop = 1f;  // highest value the open curve editor shows

    /// <summary>What a cleared field starts from, so turning a curve on doesn't change the look.</summary>
    static Curve DefaultCurve(Component c, ComponentMember m) =>
        c is ParticleSystem p && m.Name == nameof(ParticleSystem.SizeOverLife) ? Curve.Line(1f, p.EndSize) : Curve.Line(1f, 1f);

    static Gradient DefaultGradient(Component c) =>
        c is ParticleSystem p ? new Gradient(p.StartColor, p.EndColor) : new Gradient(Color.White, Color.White with { A = 0 });

    /// <summary>The field itself. True when it was clicked.</summary>
    static bool PreviewButton(string id, bool empty, Action<ImDrawListPtr, Vector2, Vector2> draw)
    {
        var size = new Vector2(ImGui.CalcItemWidth(), ImGui.GetFrameHeight());
        bool clicked = ImGui.InvisibleButton(id, size);
        var (min, max) = (ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(min, max, Theme.U32(ImGui.IsItemHovered() ? Theme.Selected : Theme.Raised), size.Y / 2);
        if (empty)
        {
            var text = ImGui.CalcTextSize("None");
            dl.AddText(min + new Vector2(Theme.S(12), (size.Y - text.Y) / 2), Theme.U32(Theme.TextMuted), "None");
            Icons.Draw(dl, Icon.Plus, new Vector2(max.X - Theme.S(14), (min.Y + max.Y) / 2), Theme.S(12), Theme.U32(Theme.TextMuted));
        }
        else draw(dl, min + new Vector2(size.Y / 2, Theme.S(6)), max - new Vector2(size.Y / 2, Theme.S(6)));
        dl.AddRect(min, max, Theme.U32(Theme.Border), size.Y / 2);
        return clicked;
    }

    static bool BeginEditor(string id)
    {
        ImGui.SetNextWindowSize(new Vector2(Theme.S(320), 0));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(14), Theme.S(14)));
        bool open = ImGui.BeginPopup(id);
        ImGui.PopStyleVar();
        return open;
    }

    // ---------------------------------------------------------------- curves

    static void DrawCurve(ImDrawListPtr dl, Curve curve, Vector2 min, Vector2 max, float bottom, float top, uint color, float thickness)
    {
        const int n = 48;
        Span<Vector2> points = stackalloc Vector2[n + 1];
        for (int i = 0; i <= n; i++)
        {
            float t = i / (float)n;
            float y = (curve.Evaluate(t) - bottom) / (top - bottom);
            points[i] = new Vector2(min.X + (max.X - min.X) * t, max.Y - (max.Y - min.Y) * y);
        }
        dl.AddPolyline(ref points[0], points.Length, color, ImDrawFlags.None, thickness);
    }

    static (float Bottom, float Top) RangeOf(Curve curve)
    {
        float low = MathF.Min(0f, curve.Keys.Min(k => k.Value)), high = MathF.Max(low + 0.1f, curve.Keys.Max(k => k.Value));
        return (low, high);
    }

    bool CurveField(string id, Curve? value, Func<Curve> start, string? tooltip, out Curve? result)
    {
        result = value;
        bool changed = false;
        bool clicked = PreviewButton(id, value is null, (dl, min, max) =>
        {
            var (bottom, top) = RangeOf(value!);
            DrawCurve(dl, value!, min, max, bottom, top, Theme.U32(Theme.Accent), Theme.S(1.5f));
        });
        if (ImGui.IsItemHovered() && tooltip is not null) W.Tooltip(tooltip);
        if (clicked)
        {
            if (value is null)
            {
                result = value = start();
                changed = true;
            }
            _selectedKey = 0;
            _curveTop = MathF.Max(1f, MathF.Ceiling(value.Keys.Max(k => k.Value)));
            ImGui.OpenPopup(id + "editor");
        }
        if (!BeginEditor(id + "editor")) return changed;
        if (value is not null) changed |= EditCurve(value, ref result);
        ImGui.EndPopup();
        return changed;
    }

    bool EditCurve(Curve curve, ref Curve? result)
    {
        bool changed = false;
        var keys = curve.Keys.ToList();
        bool smooth = curve.Smooth;
        _selectedKey = Math.Clamp(_selectedKey, 0, keys.Count - 1);
        float bottom = MathF.Min(0f, keys.Min(k => k.Value));

        // The clickable area is wider than the graph, so points on its edges are easy to grab.
        float width = ImGui.GetContentRegionAvail().X;
        var margin = new Vector2(Theme.S(8));
        var size = new Vector2(width, Theme.S(160)) - margin * 2;
        ImGui.InvisibleButton("##canvas", size + margin * 2);
        var (min, max) = (ImGui.GetItemRectMin() + margin, ImGui.GetItemRectMax() - margin);
        bool hovered = ImGui.IsItemHovered();
        var mouse = ImGui.GetIO().MousePos;
        Vector2 At(CurveKey k) => new(min.X + size.X * k.Time, max.Y - size.Y * (k.Value - bottom) / (_curveTop - bottom));
        CurveKey Under(Vector2 p) => new(Math.Clamp((p.X - min.X) / size.X, 0f, 1f),
            Math.Clamp(bottom + (max.Y - p.Y) / size.Y * (_curveTop - bottom), bottom, _curveTop));
        int near = -1;
        for (int i = 0; i < keys.Count; i++)
            if (Vector2.Distance(At(keys[i]), mouse) < Theme.S(9)) near = i;

        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right) && near >= 0 && keys.Count > 1)
        {
            keys.RemoveAt(near);
            _selectedKey = Math.Min(_selectedKey, keys.Count - 1);
            changed = true;
        }
        else if (ImGui.IsItemActivated())
        {
            if (near < 0)
            {
                near = Insert(keys, Under(mouse), k => k.Time);
                changed = true;
            }
            _selectedKey = near;
        }
        else if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 1f))
        {
            keys[_selectedKey] = Between(keys, _selectedKey, Under(mouse));
            changed = true;
        }
        else if (!ImGui.IsItemActive()) _curveTop = MathF.Max(1f, MathF.Ceiling(keys.Max(k => k.Value) - 1e-4f));

        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(min, max, Theme.U32(Theme.Canvas), Theme.S(6));
        for (int i = 1; i < 4; i++)
        {
            float x = min.X + size.X * i / 4, y = min.Y + size.Y * i / 4;
            dl.AddLine(new(x, min.Y), new(x, max.Y), Theme.U32(Theme.Border));
            dl.AddLine(new(min.X, y), new(max.X, y), Theme.U32(Theme.Border));
        }
        dl.PushClipRect(min - new Vector2(Theme.S(6)), max + new Vector2(Theme.S(6)), true);
        DrawCurve(dl, changed ? new Curve(keys, smooth) : curve, min, max, bottom, _curveTop, Theme.U32(Theme.Accent), Theme.S(2));
        for (int i = 0; i < keys.Count; i++)
        {
            dl.AddCircleFilled(At(keys[i]), Theme.S(i == _selectedKey ? 5.5f : 4.5f), Theme.U32(i == _selectedKey ? Theme.Text : Theme.Accent));
            if (i == near && hovered) dl.AddCircle(At(keys[i]), Theme.S(8), Theme.U32(Theme.TextMuted));
        }
        dl.PopClipRect();
        dl.AddRect(min, max, Theme.U32(Theme.Border), Theme.S(6));

        W.Spacing(4);
        var key = keys[_selectedKey];
        float half = (width - Theme.S(8)) / 2;
        ImGui.SetNextItemWidth(half);
        float time = key.Time, value = key.Value;
        if (ImGui.DragFloat("##time", ref time, 0.005f, 0, 1, "Time %.2f"))
        {
            keys[_selectedKey] = Between(keys, _selectedKey, key with { Time = time });
            changed = true;
        }
        ImGui.SameLine(0, Theme.S(8));
        ImGui.SetNextItemWidth(half);
        if (ImGui.DragFloat("##value", ref value, 0.01f, 0, 0, "Value %.2f"))
        {
            keys[_selectedKey] = keys[_selectedKey] with { Value = value };
            changed = true;
        }
        W.Spacing(2);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Smooth");
        ImGui.SameLine(0, Theme.S(10));
        if (W.Switch("##smooth", ref smooth)) changed = true;
        W.Text("Click to add a point, drag to move it, right-click to remove it.", Theme.TextMuted, Theme.Small);
        if (changed) result = new Curve(keys, smooth);
        if (W.OutlineButton("##clear", Icon.Trash, "Remove curve", width))
        {
            result = null;
            changed = true;
            ImGui.CloseCurrentPopup();
        }
        return changed;
    }

    /// <summary>Keys stay in order while one is dragged: it stops at its neighbors.</summary>
    static CurveKey Between(List<CurveKey> keys, int index, CurveKey key) => key with
    {
        Time = Math.Clamp(key.Time, index > 0 ? keys[index - 1].Time : 0f, index < keys.Count - 1 ? keys[index + 1].Time : 1f),
    };

    static int Insert<T>(List<T> list, T item, Func<T, float> time)
    {
        int at = list.FindIndex(x => time(x) > time(item));
        if (at < 0) at = list.Count;
        list.Insert(at, item);
        return at;
    }

    // ---------------------------------------------------------------- gradients

    static void DrawGradient(ImDrawListPtr dl, Gradient gradient, Vector2 min, Vector2 max)
    {
        // Checkers show the opacity.
        float cell = MathF.Max(2f, (max.Y - min.Y) / 2);
        dl.PushClipRect(min, max, true);
        for (int x = 0; min.X + x * cell < max.X; x++)
        for (int y = 0; y < 2; y++)
        {
            var p = min + new Vector2(x, y) * cell;
            dl.AddRectFilled(p, p + new Vector2(cell), (x + y) % 2 == 0 ? 0xff5a5a5a : 0xff383838);
        }
        dl.PopClipRect();
        const int n = 48;
        uint At(int i) => Theme.U32(ToSrgb(gradient.Evaluate(i / (float)n)));
        for (int i = 0; i < n; i++)
        {
            float x0 = min.X + (max.X - min.X) * i / n, x1 = min.X + (max.X - min.X) * (i + 1) / n;
            uint a = At(i), b = At(i + 1);
            dl.AddRectFilledMultiColor(new(x0, min.Y), new(x1, max.Y), a, b, b, a);
        }
    }

    bool GradientField(string id, Gradient? value, Func<Gradient> start, string? tooltip, out Gradient? result)
    {
        result = value;
        bool changed = false;
        bool clicked = PreviewButton(id, value is null, (dl, min, max) => DrawGradient(dl, value!, min, max));
        if (ImGui.IsItemHovered() && tooltip is not null) W.Tooltip(tooltip);
        if (clicked)
        {
            if (value is null)
            {
                result = value = start();
                changed = true;
            }
            _selectedKey = 0;
            ImGui.OpenPopup(id + "editor");
        }
        if (!BeginEditor(id + "editor")) return changed;
        if (value is not null) changed |= EditGradient(value, ref result);
        ImGui.EndPopup();
        return changed;
    }

    bool EditGradient(Gradient gradient, ref Gradient? result)
    {
        bool changed = false;
        var stops = gradient.Stops.ToList();
        _selectedKey = Math.Clamp(_selectedKey, 0, stops.Count - 1);

        // The bar with a handle under it for every color; both react to the mouse.
        float bar = Theme.S(28), handle = Theme.S(7);
        var size = new Vector2(ImGui.GetContentRegionAvail().X, bar + Theme.S(20));
        ImGui.InvisibleButton("##bar", size);
        var min = ImGui.GetItemRectMin() + new Vector2(handle, 0);
        var max = new Vector2(ImGui.GetItemRectMax().X - handle, min.Y + bar);
        float mouse = Math.Clamp((ImGui.GetIO().MousePos.X - min.X) / (max.X - min.X), 0f, 1f);
        float X(GradientStop s) => min.X + (max.X - min.X) * s.Time;
        int near = -1;
        for (int i = 0; i < stops.Count; i++)
            if (MathF.Abs(X(stops[i]) - ImGui.GetIO().MousePos.X) < Theme.S(8)) near = i;

        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right) && near >= 0 && stops.Count > 1)
        {
            stops.RemoveAt(near);
            _selectedKey = Math.Min(_selectedKey, stops.Count - 1);
            changed = true;
        }
        else if (ImGui.IsItemActivated())
        {
            if (near < 0)
            {
                near = Insert(stops, new GradientStop(mouse, gradient.Evaluate(mouse)), s => s.Time);
                changed = true;
            }
            _selectedKey = near;
        }
        else if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 1f))
        {
            float low = _selectedKey > 0 ? stops[_selectedKey - 1].Time : 0f;
            float high = _selectedKey < stops.Count - 1 ? stops[_selectedKey + 1].Time : 1f;
            stops[_selectedKey] = stops[_selectedKey] with { Time = Math.Clamp(mouse, low, high) };
            changed = true;
        }

        var dl = ImGui.GetWindowDrawList();
        DrawGradient(dl, changed ? new Gradient(stops) : gradient, min, max);
        dl.AddRect(min, max, Theme.U32(Theme.Border));
        for (int i = 0; i < stops.Count; i++)
        {
            var center = new Vector2(X(stops[i]), max.Y + Theme.S(10));
            dl.AddCircleFilled(center, handle, Theme.U32(ToSrgb(stops[i].Color with { A = 1 })));
            dl.AddCircle(center, handle, Theme.U32(i == _selectedKey ? Theme.Text : Theme.TextMuted), 0, Theme.S(i == _selectedKey ? 2f : 1f));
        }

        W.Spacing(4);
        var srgb = ToSrgb(stops[_selectedKey].Color);
        ImGui.SetNextItemWidth(size.X);
        if (ImGui.ColorPicker4("##color", ref srgb, ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.NoSidePreview |
                ImGuiColorEditFlags.NoSmallPreview | ImGuiColorEditFlags.DisplayHex | ImGuiColorEditFlags.NoLabel))
        {
            stops[_selectedKey] = stops[_selectedKey] with { Color = FromSrgb(srgb) };
            changed = true;
        }
        W.Text("Click the bar to add a color, drag its dot to move it, right-click to remove it.", Theme.TextMuted, Theme.Small);
        if (changed) result = new Gradient(stops);
        if (W.OutlineButton("##clear", Icon.Trash, "Remove gradient", size.X))
        {
            result = null;
            changed = true;
            ImGui.CloseCurrentPopup();
        }
        return changed;
    }
}
