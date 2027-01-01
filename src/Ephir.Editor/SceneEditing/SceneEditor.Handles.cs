using System.Numerics;
using Ephir.Editor.Panels;
using Ephir.Editor.Ui;
using Ephir.Graphics;
using Ephir.Physics;
using Ephir.Scenes;
using Ephir.Scenes.Ui;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

/// <summary>Handles that aren't about the transform: collider sides and UI rectangles. Also drops onto the scene view.</summary>
sealed partial class SceneEditor
{
    // ---------------------------------------------------------------- colliders

    ColliderHandle? _shapeDrag, _shapeHot;
    ColliderEditing.Shape _shapeStart;
    Vector3 _shapeStartPosition;
    float _shapeStartT;

    static Vector2 OnScreen(Camera cam, Vector3 p, Vector2 origin, Vector2 size)
    {
        var s = cam.WorldToScreen(p, (int)size.X, (int)size.Y);
        return origin + new Vector2(s.X, s.Y);
    }

    /// <summary>Handles that can be dragged from this angle: ones pointing straight at the camera can't.</summary>
    IEnumerable<(ColliderHandle Handle, Vector2 At)> VisibleHandles(Camera cam, Vector2 origin, Vector2 size)
    {
        if (Selected is not { ActiveInHierarchy: true } e) yield break;
        foreach (var h in ColliderEditing.Handles(e))
        {
            var at = OnScreen(cam, h.Position, origin, size);
            float step = Theme.S(40) * WorldPerPixel(cam, h.Position, size.Y);
            if (Vector2.Distance(at, OnScreen(cam, h.Position + h.Direction * step, origin, size)) > Theme.S(6)) yield return (h, at);
        }
    }

    bool UpdateColliderHandles(Camera cam, Vector2 origin, Vector2 size, bool hovered, Ray ray)
    {
        var io = ImGui.GetIO();
        if (_shapeDrag is { } drag)
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) || drag.Collider.Entity.IsDestroyed)
            {
                _shapeDrag = null;
                return true;
            }
            if (ray.ClosestPointOnLine(_shapeStartPosition, drag.Direction) is not { } t) return true;
            float distance = t - _shapeStartT;
            if (Snapping) distance = MathUtil.Snap(distance, _settings.MoveSnap);
            ColliderEditing.Drag(drag, _shapeStart, distance, symmetric: io.KeyAlt);
            var now = ColliderEditing.Read(drag.Collider);
            W.Tooltip(drag.Collider is BoxCollider ? $"Size  {now.Size.X:0.##}, {now.Size.Y:0.##}, {now.Size.Z:0.##}  ·  Alt: both sides"
                : drag.Collider is BoxCollider2D ? $"Size  {now.Size.X:0.##}, {now.Size.Y:0.##}  ·  Alt: both sides"
                : drag.Collider is CapsuleCollider or CapsuleCollider2D ? $"Radius  {now.Size.X:0.##}  ·  Height  {now.Size.Y:0.##}"
                : $"Radius  {now.Size.X:0.##}");
            return true;
        }

        _shapeHot = null;
        if (!hovered || ImGui.IsMouseDown(ImGuiMouseButton.Right)) return false;
        float best = Theme.S(9);
        foreach (var (h, at) in VisibleHandles(cam, origin, size))
        {
            float d = Vector2.Distance(at, io.MousePos);
            if (d < best) (best, _shapeHot) = (d, h);
        }
        if (_shapeHot is not { } hot || !ImGui.IsMouseClicked(ImGuiMouseButton.Left)) return false;
        if (ray.ClosestPointOnLine(hot.Position, hot.Direction) is not { } start) return false;
        RecordChange();
        _shapeDrag = hot;
        _shapeStart = ColliderEditing.Read(hot.Collider);
        _shapeStartPosition = hot.Position;
        _shapeStartT = start;
        return true;
    }

    void DrawColliderHandles(Camera cam, Vector2 origin, Vector2 size)
    {
        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(origin, origin + size, true);
        bool any = false;
        foreach (var (h, at) in VisibleHandles(cam, origin, size))
        {
            any = true;
            bool hot = (_shapeDrag ?? _shapeHot) is { } x && x.Collider == h.Collider && x.Axis == h.Axis && x.Sign == h.Sign;
            float r = Theme.S(hot ? 6 : 4.5f);
            dl.AddCircleFilled(at, r + Theme.S(1), Theme.U32(new Vector4(0, 0, 0, 0.6f)));
            dl.AddCircleFilled(at, r, Theme.U32(hot ? HandleHot : new Vector4(0.45f, 1f, 0.55f, 1f)));
        }
        if (!any && Selected is { } e)
        {
            ImGui.PushFont(Theme.Small);
            var at = OnScreen(cam, e.Transform.Position, origin, size);
            dl.AddText(at + new Vector2(Theme.S(10), 0), Theme.U32(Theme.TextSecondary), "No collider on this entity");
            ImGui.PopFont();
        }
        dl.PopClipRect();
    }

    // ---------------------------------------------------------------- UI rectangles

    [Flags]
    enum UiGrip { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8, Move = 16 }

    static readonly UiGrip[] Grips =
    [
        UiGrip.Left | UiGrip.Top, UiGrip.Right | UiGrip.Top, UiGrip.Right | UiGrip.Bottom, UiGrip.Left | UiGrip.Bottom,
        UiGrip.Left, UiGrip.Top, UiGrip.Right, UiGrip.Bottom,
    ];

    const float UiSnapStep = 8f;

    UiGrip _uiDrag, _uiHot;
    bool _uiMoved;
    UiRect _uiStart;
    Vector2 _uiStartMouse;
    float? _uiGuideX, _uiGuideY;

    /// <summary>The selected UI element, while its canvas is on screen.</summary>
    UiTransform? SelectedUi =>
        _shownCanvas is { Bounds: { Width: > 0, Height: > 0 } } && Selected is { ActiveInHierarchy: true } e ? e.GetComponent<UiTransform>() : null;

    bool EditsUi => SelectedUi is not null;

    static Vector2 GripPoint(UiRect r, UiGrip g) => new(
        g.HasFlag(UiGrip.Left) ? r.X : g.HasFlag(UiGrip.Right) ? r.Right : r.Center.X,
        g.HasFlag(UiGrip.Top) ? r.Y : g.HasFlag(UiGrip.Bottom) ? r.Bottom : r.Center.Y);

    bool UpdateUiEditing(Vector2 origin, Vector2 size, bool hovered)
    {
        if (_shownCanvas is not { Bounds: { Width: > 0, Height: > 0 } } canvas)
        {
            _uiDrag = _uiHot = UiGrip.None;
            return false;
        }
        var io = ImGui.GetIO();
        var scale = size / canvas.Bounds.Size;
        var mouse = (io.MousePos - origin) / scale;
        var ui = SelectedUi;

        if (_uiDrag != UiGrip.None)
        {
            if (ui is null || !ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                _uiDrag = UiGrip.None;
                _uiGuideX = _uiGuideY = null;
                return true;
            }
            // A click only selects; moving takes a few pixels.
            if (!_uiMoved && Vector2.Distance(io.MousePos, _uiStartMouse * scale + origin) < Theme.S(4)) return true;
            if (!_uiMoved) RecordChange();
            _uiMoved = true;
            ui.SetRect(DragUi(ui, mouse - _uiStartMouse, Theme.S(6) / scale.X, io.KeyShift));
            var r = ui.Rect;
            W.Tooltip($"{r.X - ui.ParentRect.X:0.#}, {r.Y - ui.ParentRect.Y:0.#}  ·  {r.Width:0.#} × {r.Height:0.#}" +
                      (Snapping ? "  ·  snapping" : "  ·  Ctrl to snap"));
            return true;
        }

        _uiHot = UiGrip.None;
        if (!hovered || io.KeyAlt || ImGui.IsMouseDown(ImGuiMouseButton.Right)) return false;
        if (ui is not null)
            foreach (var g in Grips)
                if (_uiHot == UiGrip.None && Vector2.Distance(origin + GripPoint(ui.Rect, g) * scale, io.MousePos) < Theme.S(8)) _uiHot = g;
        if (_uiHot != UiGrip.None)
            ImGui.SetMouseCursor(_uiHot switch
            {
                UiGrip.Left or UiGrip.Right => ImGuiMouseCursor.ResizeEW,
                UiGrip.Top or UiGrip.Bottom => ImGuiMouseCursor.ResizeNS,
                UiGrip.Left | UiGrip.Top or UiGrip.Right | UiGrip.Bottom => ImGuiMouseCursor.ResizeNWSE,
                _ => ImGuiMouseCursor.ResizeNESW,
            });
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left)) return false;

        var grip = _uiHot;
        if (grip == UiGrip.None)
        {
            // Inside the selection: move it, even when a child is on top (double-click goes to the child).
            bool inside = ui is not null && ui.Rect.Contains(mouse) && !ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left);
            if (!inside)
            {
                if (canvas.ElementAt(mouse) is not { } hit) return false; // the scene behind the UI
                if (hit != ui) Select(hit.Entity);
                ui = hit;
            }
            grip = UiGrip.Move;
        }
        _uiDrag = grip;
        _uiMoved = false;
        _uiStart = ui!.Rect;
        _uiStartMouse = mouse;
        return true;
    }

    /// <summary>The rectangle for the current drag: snapped to a grid, or to its parent's and siblings' edges and centers.</summary>
    UiRect DragUi(UiTransform ui, Vector2 moved, float reach, bool keepAspect)
    {
        var r = _uiStart;
        float x0 = r.X, y0 = r.Y, x1 = r.Right, y1 = r.Bottom;
        _uiGuideX = _uiGuideY = null;
        if (_uiDrag == UiGrip.Move)
        {
            if (keepAspect) // Shift: straight across or straight down
                moved = MathF.Abs(moved.X) > MathF.Abs(moved.Y) ? moved with { Y = 0 } : moved with { X = 0 };
            var at = r.Min + moved;
            if (Snapping) return r with { X = MathUtil.Snap(at.X - ui.ParentRect.X, UiSnapStep) + ui.ParentRect.X, Y = MathUtil.Snap(at.Y - ui.ParentRect.Y, UiSnapStep) + ui.ParentRect.Y };
            var (linesX, linesY) = UiLines(ui);
            at.X += Align([at.X, at.X + r.Width / 2, at.X + r.Width], linesX, reach, out _uiGuideX);
            at.Y += Align([at.Y, at.Y + r.Height / 2, at.Y + r.Height], linesY, reach, out _uiGuideY);
            return r with { X = at.X, Y = at.Y };
        }
        if (_uiDrag.HasFlag(UiGrip.Left)) x0 = EdgeX(x0 + moved.X);
        if (_uiDrag.HasFlag(UiGrip.Right)) x1 = EdgeX(x1 + moved.X);
        if (_uiDrag.HasFlag(UiGrip.Top)) y0 = EdgeY(y0 + moved.Y);
        if (_uiDrag.HasFlag(UiGrip.Bottom)) y1 = EdgeY(y1 + moved.Y);
        const float least = 1f;
        if (x1 - x0 < least) { if (_uiDrag.HasFlag(UiGrip.Left)) x0 = x1 - least; else x1 = x0 + least; }
        if (y1 - y0 < least) { if (_uiDrag.HasFlag(UiGrip.Top)) y0 = y1 - least; else y1 = y0 + least; }
        bool corner = (_uiDrag & (UiGrip.Left | UiGrip.Right)) != 0 && (_uiDrag & (UiGrip.Top | UiGrip.Bottom)) != 0;
        if (keepAspect && corner && r is { Width: > 0, Height: > 0 })
        {
            float f = MathF.Max((x1 - x0) / r.Width, (y1 - y0) / r.Height);
            if (_uiDrag.HasFlag(UiGrip.Left)) x0 = x1 - r.Width * f; else x1 = x0 + r.Width * f;
            if (_uiDrag.HasFlag(UiGrip.Top)) y0 = y1 - r.Height * f; else y1 = y0 + r.Height * f;
            _uiGuideX = _uiGuideY = null;
        }
        return new UiRect(x0, y0, x1 - x0, y1 - y0);

        float EdgeX(float x) => Snapping ? MathUtil.Snap(x - ui.ParentRect.X, UiSnapStep) + ui.ParentRect.X : x + Align([x], UiLines(ui).X, reach, out _uiGuideX);
        float EdgeY(float y) => Snapping ? MathUtil.Snap(y - ui.ParentRect.Y, UiSnapStep) + ui.ParentRect.Y : y + Align([y], UiLines(ui).Y, reach, out _uiGuideY);
    }

    /// <summary>Lines worth aligning with: edges and centers of the parent and of the siblings.</summary>
    static (List<float> X, List<float> Y) UiLines(UiTransform ui)
    {
        List<float> x = [], y = [];
        void Add(UiRect r)
        {
            x.AddRange([r.X, r.Center.X, r.Right]);
            y.AddRange([r.Y, r.Center.Y, r.Bottom]);
        }
        Add(ui.ParentRect);
        foreach (var sibling in ui.Entity.Parent?.Children ?? [])
            if (sibling != ui.Entity && sibling.ActiveInHierarchy && sibling.GetComponent<UiTransform>() is { } other) Add(other.Rect);
        return (x, y);
    }

    /// <summary>How far to shift so that one of <paramref name="points"/> lies on the nearest line within reach.</summary>
    internal static float Align(ReadOnlySpan<float> points, List<float> lines, float reach, out float? guide)
    {
        float shift = 0, best = reach;
        guide = null;
        foreach (var p in points)
        foreach (var line in lines)
        {
            float d = MathF.Abs(line - p);
            if (d >= best) continue;
            (best, shift, guide) = (d, line - p, line);
        }
        return shift;
    }

    /// <summary>The selected UI element's frame, handles, anchor lines and alignment guides.</summary>
    void DrawUiHandles(Vector2 origin, Vector2 size)
    {
        if (SelectedUi is not { } ui) return;
        var scale = size / _shownCanvas!.Bounds.Size;
        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(origin, origin + size, true);
        Vector2 S(Vector2 p) => origin + p * scale;
        var (r, parent) = (ui.Rect, ui.ParentRect);
        uint accent = Theme.U32(Theme.Accent), faint = Theme.U32(Theme.Accent with { W = 0.35f });

        dl.AddRect(S(parent.Min), S(parent.Max), faint, 0, ImDrawFlags.None, Theme.S(1));
        if (!ui.InLayout)
        {
            // What it is attached to: a line from the anchor, or from both edges when stretched.
            var a = AnchorCell(ui.Anchor);
            if (ui.StretchesHorizontally)
            {
                dl.AddLine(S(new(parent.X, r.Center.Y)), S(new(r.X, r.Center.Y)), faint, Theme.S(1));
                dl.AddLine(S(new(r.Right, r.Center.Y)), S(new(parent.Right, r.Center.Y)), faint, Theme.S(1));
            }
            if (ui.StretchesVertically)
            {
                dl.AddLine(S(new(r.Center.X, parent.Y)), S(new(r.Center.X, r.Y)), faint, Theme.S(1));
                dl.AddLine(S(new(r.Center.X, r.Bottom)), S(new(r.Center.X, parent.Bottom)), faint, Theme.S(1));
            }
            if (!ui.StretchesHorizontally && !ui.StretchesVertically)
            {
                var pin = new Vector2(parent.X + parent.Width * a.Column / 2f, parent.Y + parent.Height * a.Row / 2f);
                dl.AddLine(S(pin), S(new(r.X + r.Width * a.Column / 2f, r.Y + r.Height * a.Row / 2f)), faint, Theme.S(1));
                dl.AddCircleFilled(S(pin), Theme.S(4), accent);
            }
        }
        dl.AddRect(S(r.Min), S(r.Max), accent, 0, ImDrawFlags.None, Theme.S(1.5f));
        foreach (var g in Grips)
        {
            var p = S(GripPoint(r, g));
            var half = new Vector2(Theme.S(g == _uiHot || g == _uiDrag ? 5 : 3.5f));
            dl.AddRectFilled(p - half, p + half, Theme.U32(Theme.Text), Theme.S(1));
            dl.AddRect(p - half, p + half, accent, Theme.S(1));
        }
        uint guide = Theme.U32(HandleHot);
        if (_uiGuideX is { } gx) dl.AddLine(S(new(gx, 0)), S(new(gx, _shownCanvas.Bounds.Height)), guide, Theme.S(1));
        if (_uiGuideY is { } gy) dl.AddLine(S(new(0, gy)), S(new(_shownCanvas.Bounds.Width, gy)), guide, Theme.S(1));
        dl.PopClipRect();
    }

    // ---------------------------------------------------------------- anchors

    static readonly UiAnchor[,] AnchorGrid =
    {
        { UiAnchor.TopLeft, UiAnchor.Top, UiAnchor.TopRight, UiAnchor.StretchTop },
        { UiAnchor.Left, UiAnchor.Center, UiAnchor.Right, UiAnchor.StretchMiddle },
        { UiAnchor.BottomLeft, UiAnchor.Bottom, UiAnchor.BottomRight, UiAnchor.StretchBottom },
        { UiAnchor.StretchLeft, UiAnchor.StretchCenter, UiAnchor.StretchRight, UiAnchor.Fill },
    };

    internal static (int Row, int Column) AnchorCell(UiAnchor anchor)
    {
        for (int row = 0; row < 4; row++)
        for (int column = 0; column < 4; column++)
            if (AnchorGrid[row, column] == anchor) return (row, column);
        return (1, 1);
    }

    /// <summary>A 4 × 4 grid of pictures: corners, edges and middle, plus stretching in the last row and column.</summary>
    void AnchorPicker(string id, UiTransform ui, UiAnchor current)
    {
        if (!W.BeginCombo(id, Members.Nicify(current.ToString()), ImGuiComboFlags.HeightLargest)) return;
        float cell = Theme.S(34);
        for (int row = 0; row < 4; row++)
        for (int column = 0; column < 4; column++)
        {
            if (column > 0) ImGui.SameLine(0, Theme.S(4));
            var anchor = AnchorGrid[row, column];
            var pos = ImGui.GetCursorScreenPos();
            bool clicked = ImGui.InvisibleButton($"##a{row}{column}", new Vector2(cell));
            bool hovered = ImGui.IsItemHovered();
            var dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(pos, pos + new Vector2(cell), Theme.U32(hovered ? Theme.Hover : Theme.Raised), Theme.S(4));
            dl.AddRect(pos, pos + new Vector2(cell), Theme.U32(anchor == current ? Theme.Accent : Theme.Border), Theme.S(4));
            float pad = Theme.S(6), box = cell - pad * 2, dot = box * 0.36f;
            float x = column == 3 ? 0 : (box - dot) * column / 2, y = row == 3 ? 0 : (box - dot) * row / 2;
            var min = pos + new Vector2(pad + x, pad + y);
            dl.AddRectFilled(min, min + new Vector2(column == 3 ? box : dot, row == 3 ? box : dot),
                Theme.U32(anchor == current ? Theme.Accent : Theme.TextSecondary), Theme.S(1));
            if (hovered) W.Tooltip($"{Members.Nicify(anchor.ToString())}\nThe element stays where it is.");
            if (!clicked || anchor == current) continue;
            RecordChange();
            // Without a layout yet (the canvas was never shown) there is no place to keep.
            if (ui.ParentRect.Width > 0 && !ui.InLayout) ui.SetRect(ui.Rect, anchor);
            else ui.Anchor = anchor;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndCombo();
    }

    // ---------------------------------------------------------------- drops from the Assets panel

    /// <summary>The asset being dragged out of the Assets panel, relative to Assets.</summary>
    public Func<string?>? DraggedAsset { get; set; }

    /// <summary>Inside a drop target: the prefab or model dropped just now, or null.</summary>
    string? AcceptPrefab(bool preview = false)
    {
        if (DraggedAsset?.Invoke() is not { } path ||
            !(path.EndsWith(Prefabs.Extension, StringComparison.OrdinalIgnoreCase) || Models.IsModel(path))) return null;
        if (path == _prefabPath) return null; // a prefab can't contain itself
        var payload = ImGui.AcceptDragDropPayload(AssetBrowser.AssetPayload, preview ? ImGuiDragDropFlags.AcceptBeforeDelivery : ImGuiDragDropFlags.None);
        unsafe { return payload.NativePtr == null ? null : path; }
    }

    /// <summary>Call right after the viewport's item: prefabs and models dropped on it are placed under the mouse.</summary>
    public void HandleViewportDrop(Vector2 origin, Vector2 size)
    {
        if (!ImGui.BeginDragDropTarget()) return;
        if (ViewCamera is { } view && DropMaterial(view, origin, size)) { }
        else if (AcceptPrefab(preview: true) is { } path && ViewCamera is { } cam)
        {
            var ray = cam.ScreenPointToRay(ImGui.GetMousePos() - origin, (int)size.X, (int)size.Y);
            // On whatever is under the mouse, or else on the ground plane.
            Vector3? at = Scene.Physics.Raycast(ray, out var hit) ? hit.Point : ray.IntersectPlaneY();
            if (at is { } p)
            {
                if (Snapping) p = MathUtil.Snap(p, _settings.MoveSnap) with { Y = p.Y };
                float r = Theme.S(6);
                var mark = OnScreen(cam, p, origin, size);
                ImGui.GetForegroundDrawList().AddCircle(mark, r, Theme.U32(PrefabColor), 0, Theme.S(2));
                bool dropped;
                unsafe { dropped = ImGui.GetDragDropPayload() is { NativePtr: not null } payload && payload.IsDelivery(); }
                if (dropped) PlacePrefab(path, p);
            }
        }
        ImGui.EndDragDropTarget();
    }
}
