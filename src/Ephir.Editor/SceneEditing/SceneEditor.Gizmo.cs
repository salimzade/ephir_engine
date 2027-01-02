using System.Numerics;
using Ephir.Editor.Ui;
using Ephir.Graphics;
using Ephir.Scenes;
using Ephir.Scenes.Ui;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

/// <summary>
/// Move, rotate and scale handles on the selected entity. Drawn in screen space over the viewport image
/// (so they are always on top and a constant size), hit-tested in 2D, and applied with world-space ray math.
/// </summary>
sealed partial class SceneEditor
{
    enum Handle { None, X, Y, Z, PlaneXY, PlaneXZ, PlaneYZ, Center }

    enum GizmoTool { Move, Rotate, Scale, Collider }

    static readonly Vector4 AxisX = new(0.93f, 0.33f, 0.36f, 1f);
    static readonly Vector4 AxisY = new(0.47f, 0.80f, 0.33f, 1f);
    static readonly Vector4 AxisZ = new(0.32f, 0.56f, 0.97f, 1f);
    static readonly Vector4 HandleHot = new(1f, 0.85f, 0.35f, 1f);

    Handle _hotHandle, _activeHandle;
    // Drag state, captured when a handle is pressed.
    Vector3 _gStartPos, _gStartScale, _gStartEuler, _gPlaneOffset, _gAxis;
    Quaternion _gStartRot;
    float _gStartT;
    Vector2 _gStartMouse;
    bool _gEulerYaw, _gEulerRoll;

    GizmoTool Tool => (GizmoTool)Math.Clamp(_settings.GizmoTool, 0, 3);

    public bool GizmoDragging => _activeHandle != Handle.None || _shapeDrag is not null || _uiDrag != UiGrip.None;

    public void SetTool(int tool)
    {
        _settings.GizmoTool = tool;
        _settings.Save();
    }

    /// <summary>Snapping is on when the toolbar toggle and Ctrl disagree (Ctrl flips it while held).</summary>
    bool Snapping => _settings.Snap != ImGui.GetIO().KeyCtrl;

    /// <summary>The handle's three axes in world space.</summary>
    (Vector3 X, Vector3 Y, Vector3 Z) GizmoAxes(Entity e)
    {
        // Scale always works along the entity's own axes; move and rotate follow the Local/World switch.
        bool local = Tool == GizmoTool.Scale || _settings.GizmoLocal;
        if (!local) return (Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
        var r = e.Transform.Rotation;
        return (Vector3.Transform(Vector3.UnitX, r), Vector3.Transform(Vector3.UnitY, r), Vector3.Transform(Vector3.UnitZ, r));
    }

    /// <summary>World units that cover one screen pixel at <paramref name="p"/>.</summary>
    static float WorldPerPixel(Camera cam, Vector3 p, float height)
    {
        if (cam.Projection == CameraProjection.Orthographic) return cam.OrthoSize / height;
        float depth = MathF.Max(Vector3.Dot(p - cam.Position, cam.Forward), cam.Near);
        return 2f * depth * MathF.Tan(cam.FieldOfView * MathF.PI / 360f) / height;
    }

    /// <summary>Screen-space geometry of the gizmo for this frame.</summary>
    readonly struct GizmoFrame
    {
        public required Vector2 Origin { get; init; }
        public required Vector2 Center { get; init; }
        public required float Length { get; init; }          // world units of a full handle
        public required Vector3 Pivot { get; init; }
        public required Vector3[] Axes { get; init; }
        public required Vector2[] Ends { get; init; }         // screen end of each axis handle
        public required float[] Visibility { get; init; }     // 0 when the axis points at the camera
        public required Camera Camera { get; init; }
        public required Vector2 Size { get; init; }

        public Vector2 ToScreen(Vector3 world)
        {
            var s = Camera.WorldToScreen(world, (int)Size.X, (int)Size.Y);
            return Origin + new Vector2(s.X, s.Y);
        }
    }

    GizmoFrame? BuildGizmo(Camera cam, Vector2 origin, Vector2 size)
    {
        if (Selected is not { } e || !e.ActiveInHierarchy) return null;
        var pivot = e.Transform.Position;
        var depth = cam.WorldToScreen(pivot, (int)size.X, (int)size.Y);
        if (depth.Z is < 0 or > 1) return null; // behind the camera
        float length = Theme.S(84) * WorldPerPixel(cam, pivot, size.Y);
        var (ax, ay, az) = GizmoAxes(e);
        var axes = new[] { ax, ay, az };
        var frame = new GizmoFrame
        {
            Origin = origin, Size = size, Camera = cam, Pivot = pivot, Length = length, Axes = axes,
            Center = origin + new Vector2(depth.X, depth.Y),
            Ends = new Vector2[3], Visibility = new float[3],
        };
        float full = Theme.S(84);
        for (int i = 0; i < 3; i++)
        {
            frame.Ends[i] = frame.ToScreen(pivot + axes[i] * length);
            // An axis pointing (almost) straight at the camera is a dot on screen: fade it out and don't pick it.
            float onScreen = Vector2.Distance(frame.Ends[i], frame.Center) / full;
            frame.Visibility[i] = Math.Clamp((onScreen - 0.12f) / 0.18f, 0f, 1f);
        }
        return frame;
    }

    // ---------------------------------------------------------------- hit testing

    Handle HitTest(in GizmoFrame g, Vector2 mouse)
    {
        float tol = Theme.S(7);
        switch (Tool)
        {
            case GizmoTool.Move:
            case GizmoTool.Scale:
            {
                float center = Tool == GizmoTool.Move ? Theme.S(8) : Theme.S(9);
                if (Vector2.Distance(mouse, g.Center) <= center) return Handle.Center;
                if (Tool == GizmoTool.Move)
                    foreach (var plane in new[] { Handle.PlaneXZ, Handle.PlaneXY, Handle.PlaneYZ })
                        if (PlaneQuad(g, plane) is { } quad && PointInQuad(mouse, quad)) return plane;
                Handle best = Handle.None;
                float bestDist = tol;
                for (int i = 0; i < 3; i++)
                {
                    if (g.Visibility[i] < 0.5f) continue;
                    float d = MathUtil.DistanceToSegment(mouse, g.Center + (g.Ends[i] - g.Center) * 0.2f, g.Ends[i]);
                    if (d < bestDist) { bestDist = d; best = Handle.X + i; }
                }
                return best;
            }
            case GizmoTool.Rotate:
            {
                Handle best = Handle.None;
                float bestDist = tol;
                for (int i = 0; i < 3; i++)
                {
                    var ring = Ring(g, i, out var front);
                    for (int k = 0; k < ring.Length; k++)
                    {
                        // The back half of a ring is hidden behind the front: only pick front segments.
                        if (!front[k] && !front[(k + 1) % ring.Length]) continue;
                        float d = MathUtil.DistanceToSegment(mouse, ring[k], ring[(k + 1) % ring.Length]);
                        if (d < bestDist) { bestDist = d; best = Handle.X + i; }
                    }
                }
                return best;
            }
        }
        return Handle.None;
    }

    /// <summary>The small square between two axes that moves along their plane.</summary>
    static Vector2[]? PlaneQuad(in GizmoFrame g, Handle plane)
    {
        var (a, b) = plane switch
        {
            Handle.PlaneXY => (0, 1),
            Handle.PlaneXZ => (0, 2),
            _ => (1, 2),
        };
        if (g.Visibility[a] < 0.5f || g.Visibility[b] < 0.5f) return null;
        float lo = g.Length * 0.22f, hi = g.Length * 0.42f;
        var p = g.Pivot;
        return
        [
            g.ToScreen(p + g.Axes[a] * lo + g.Axes[b] * lo),
            g.ToScreen(p + g.Axes[a] * hi + g.Axes[b] * lo),
            g.ToScreen(p + g.Axes[a] * hi + g.Axes[b] * hi),
            g.ToScreen(p + g.Axes[a] * lo + g.Axes[b] * hi),
        ];
    }

    static bool PointInQuad(Vector2 p, Vector2[] q)
    {
        // Works for convex quads in either winding.
        float sign = 0;
        for (int i = 0; i < 4; i++)
        {
            var a = q[i];
            var b = q[(i + 1) % 4];
            float cross = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
            if (MathF.Abs(cross) < 1e-6f) continue;
            if (sign == 0) sign = MathF.Sign(cross);
            else if (MathF.Sign(cross) != sign) return false;
        }
        return true;
    }

    /// <summary>The rotation ring around axis <paramref name="i"/> as screen points; <paramref name="front"/> marks the half facing the camera.</summary>
    static Vector2[] Ring(in GizmoFrame g, int i, out bool[] front)
    {
        const int n = 48;
        var axis = g.Axes[i];
        var u = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        var v = Vector3.Cross(axis, u);
        var toCamera = g.Camera.Projection == CameraProjection.Orthographic ? -g.Camera.Forward : Vector3.Normalize(g.Camera.Position - g.Pivot);
        var pts = new Vector2[n];
        front = new bool[n];
        float r = g.Length * 0.9f;
        for (int k = 0; k < n; k++)
        {
            float a = k * MathF.Tau / n;
            var dir = u * MathF.Cos(a) + v * MathF.Sin(a);
            pts[k] = g.ToScreen(g.Pivot + dir * r);
            front[k] = Vector3.Dot(dir, toCamera) >= -0.02f;
        }
        return pts;
    }

    // ---------------------------------------------------------------- dragging

    /// <summary>Handles the gizmo for this frame's mouse. Returns true when the gizmo owns the mouse (so picking is skipped).</summary>
    bool UpdateGizmo(Camera cam, Vector2 origin, Vector2 size, bool hovered, Ray ray)
    {
        var io = ImGui.GetIO();
        if (UpdateUiEditing(origin, size, hovered)) return true;
        if (EditsUi) return false; // UI elements have their own handles, not the 3D ones
        if (UpdateLinkHandles(cam, origin, size, hovered, ray))
        {
            _hotHandle = Handle.None;
            return true;
        }
        if (Tool == GizmoTool.Collider)
        {
            _hotHandle = _activeHandle = Handle.None;
            return UpdateColliderHandles(cam, origin, size, hovered, ray);
        }
        if (BuildGizmo(cam, origin, size) is not { } g || Selected is not { } e)
        {
            _hotHandle = _activeHandle = Handle.None;
            return false;
        }

        if (_activeHandle == Handle.None)
        {
            _hotHandle = hovered && !io.KeyAlt && !ImGui.IsMouseDown(ImGuiMouseButton.Right) ? HitTest(g, io.MousePos) : Handle.None;
            if (_hotHandle != Handle.None && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                BeginGizmoDrag(g, e, ray, io.MousePos);
                return true;
            }
            return _hotHandle != Handle.None && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        }

        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            _activeHandle = Handle.None;
            return true;
        }

        DragGizmo(g, e, ray, io.MousePos);
        Follow(_gStartPos, _gStartRot, _gStartScale, e.Transform);
        if (hovered) W.Tooltip(GizmoReadout(e));
        return true;
    }

    void BeginGizmoDrag(in GizmoFrame g, Entity e, Ray ray, Vector2 mouse)
    {
        RecordChange();
        _activeHandle = _hotHandle;
        var t = e.Transform;
        _gStartPos = t.Position;
        _gStartRot = t.Rotation;
        _gStartScale = t.LocalScale;
        _gStartEuler = t.LocalEulerAngles;
        _gStartMouse = mouse;
        BeginFollowing(e);

        if (_activeHandle is >= Handle.X and <= Handle.Z)
        {
            _gAxis = g.Axes[_activeHandle - Handle.X];
            _gStartT = ray.ClosestPointOnLine(_gStartPos, _gAxis) ?? 0f;
        }
        else if (PlaneNormal(g, _activeHandle) is { } n && ray.IntersectPlane(_gStartPos, n) is { } hit)
            _gPlaneOffset = _gStartPos - hit;
        else _gPlaneOffset = Vector3.Zero;

        // Rotations that map onto one Euler angle edit that angle directly, so the inspector shows clean numbers
        // (yaw for world Y with an unrotated parent, roll for the local Z axis, which sprites use).
        bool parentUnrotated = e.Parent is null || Quaternion.Dot(e.Parent.Transform.Rotation, Quaternion.Identity) is > 0.99999f or < -0.99999f;
        _gEulerYaw = Tool == GizmoTool.Rotate && !_settings.GizmoLocal && _activeHandle == Handle.Y && parentUnrotated;
        _gEulerRoll = Tool == GizmoTool.Rotate && _settings.GizmoLocal && _activeHandle == Handle.Z;
    }

    /// <summary>The plane a plane/center handle drags in. Center moves across the ground (best for isometric scenes).</summary>
    static Vector3? PlaneNormal(in GizmoFrame g, Handle h) => h switch
    {
        Handle.PlaneXY => g.Axes[2],
        Handle.PlaneXZ => g.Axes[1],
        Handle.PlaneYZ => g.Axes[0],
        Handle.Center => Vector3.UnitY,
        _ => null,
    };

    void DragGizmo(in GizmoFrame g, Entity e, Ray ray, Vector2 mouse)
    {
        var t = e.Transform;
        bool snap = Snapping;
        bool worldAxes = !_settings.GizmoLocal;
        switch (Tool)
        {
            case GizmoTool.Move:
            {
                Vector3 pos;
                if (_activeHandle is >= Handle.X and <= Handle.Z)
                {
                    if (ray.ClosestPointOnLine(_gStartPos, _gAxis) is not { } along) return;
                    float delta = along - _gStartT;
                    pos = _gStartPos + _gAxis * delta;
                    if (snap)
                    {
                        // World axes snap the coordinate itself (to the grid); local axes snap the distance moved.
                        if (worldAxes) pos = SnapComponent(pos, _activeHandle - Handle.X, _settings.MoveSnap);
                        else pos = _gStartPos + _gAxis * MathUtil.Snap(delta, _settings.MoveSnap);
                    }
                }
                else
                {
                    if (PlaneNormal(g, _activeHandle) is not { } n || ray.IntersectPlane(_gStartPos, n) is not { } hit) return;
                    pos = hit + _gPlaneOffset;
                    if (snap)
                    {
                        if (worldAxes || _activeHandle == Handle.Center)
                        {
                            var snapped = MathUtil.Snap(pos, _settings.MoveSnap);
                            // Keep the coordinate along the plane normal where it was.
                            pos = _activeHandle switch
                            {
                                Handle.PlaneXY => snapped with { Z = pos.Z },
                                Handle.PlaneYZ => snapped with { X = pos.X },
                                _ => snapped with { Y = pos.Y },
                            };
                        }
                        else
                        {
                            var d = pos - _gStartPos;
                            pos = _gStartPos;
                            for (int i = 0; i < 3; i++)
                                pos += g.Axes[i] * MathUtil.Snap(Vector3.Dot(d, g.Axes[i]), _settings.MoveSnap);
                        }
                    }
                }
                t.Position = pos;
                break;
            }
            case GizmoTool.Rotate:
            {
                int i = _activeHandle - Handle.X;
                if (i is < 0 or > 2) return;
                float degrees = ScreenAngle(g, i, mouse) * MathUtil.Rad2Deg;
                if (_gEulerYaw || _gEulerRoll)
                {
                    int c = _gEulerYaw ? 1 : 2;
                    float start = c == 1 ? _gStartEuler.Y : _gStartEuler.Z;
                    float value = start + degrees;
                    if (snap) value = MathUtil.Snap(value, _settings.RotateSnap);
                    t.LocalEulerAngles = c == 1 ? _gStartEuler with { Y = value } : _gStartEuler with { Z = value };
                }
                else
                {
                    if (snap) degrees = MathUtil.Snap(degrees, _settings.RotateSnap);
                    var axis = Vector3.Normalize(g.Axes[i]);
                    t.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis, degrees * MathUtil.Deg2Rad) * _gStartRot);
                }
                break;
            }
            case GizmoTool.Scale:
            {
                var moved = mouse - _gStartMouse;
                if (_activeHandle == Handle.Center)
                {
                    float f = MathF.Max(0.01f, 1f + (moved.X - moved.Y) / Theme.S(120));
                    var s = _gStartScale * f;
                    if (snap) s = _gStartScale * MathF.Max(_settings.ScaleSnap, MathUtil.Snap(f, _settings.ScaleSnap));
                    t.LocalScale = s;
                }
                else
                {
                    int i = _activeHandle - Handle.X;
                    if (i is < 0 or > 2) return;
                    var dir = g.Ends[i] - g.Center;
                    float len = dir.Length();
                    if (len < 1f) return;
                    float f = 1f + Vector2.Dot(moved, dir / len) / len;
                    float start = i switch { 0 => _gStartScale.X, 1 => _gStartScale.Y, _ => _gStartScale.Z };
                    float value = start * f;
                    if (snap) value = MathUtil.Snap(value, _settings.ScaleSnap);
                    if (MathF.Abs(value) < 0.001f) value = 0.001f;
                    t.LocalScale = i switch
                    {
                        0 => _gStartScale with { X = value },
                        1 => _gStartScale with { Y = value },
                        _ => _gStartScale with { Z = value },
                    };
                }
                break;
            }
        }
    }

    static Vector3 SnapComponent(Vector3 p, int axis, float step) => axis switch
    {
        0 => p with { X = MathUtil.Snap(p.X, step) },
        1 => p with { Y = MathUtil.Snap(p.Y, step) },
        _ => p with { Z = MathUtil.Snap(p.Z, step) },
    };

    /// <summary>
    /// The angle the mouse has swept around the pivot on screen, as a right-handed rotation about axis <paramref name="i"/>.
    /// Measuring on screen keeps rings usable even when they are seen edge-on.
    /// </summary>
    float ScreenAngle(in GizmoFrame g, int i, Vector2 mouse)
    {
        var a = _gStartMouse - g.Center;
        var b = mouse - g.Center;
        if (a.LengthSquared() < 4f || b.LengthSquared() < 4f) return 0f;
        // Screen y points down, so this is clockwise-positive as seen by the viewer.
        float clockwise = MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b));
        var toCamera = g.Camera.Projection == CameraProjection.Orthographic ? -g.Camera.Forward : Vector3.Normalize(g.Camera.Position - g.Pivot);
        // A positive rotation about an axis that points at the viewer looks counter-clockwise.
        bool towardViewer = Vector3.Dot(g.Axes[i], toCamera) >= 0;
        return towardViewer ? -clockwise : clockwise;
    }

    string GizmoReadout(Entity e)
    {
        var t = e.Transform;
        string snap = Snapping ? "  ·  snapping" : "  ·  Ctrl to snap";
        if (_settings.Snap) snap = Snapping ? "  ·  snapping (Ctrl frees)" : "  ·  free";
        return Tool switch
        {
            GizmoTool.Move => $"Position  {t.Position.X:0.##}, {t.Position.Y:0.##}, {t.Position.Z:0.##}{snap}",
            GizmoTool.Collider => $"Position  {t.Position.X:0.##}, {t.Position.Y:0.##}, {t.Position.Z:0.##}{snap}",
            GizmoTool.Rotate => $"Rotation  {t.LocalEulerAngles.X:0.#}°, {t.LocalEulerAngles.Y:0.#}°, {t.LocalEulerAngles.Z:0.#}°{snap}",
            _ => $"Scale  {t.LocalScale.X:0.##}, {t.LocalScale.Y:0.##}, {t.LocalScale.Z:0.##}{snap}",
        };
    }

    // ---------------------------------------------------------------- drawing

    /// <summary>Draws the handles over the viewport image. Call after the image so they sit on top.</summary>
    public void DrawGizmo(Vector2 origin, Vector2 size)
    {
        if (GameGetsInput || ViewCamera is not { } cam || size.X < 2 || size.Y < 2) return;
        using var pose = PoseTimeline();
        if (SceneView) DrawViewAxes(origin, size);
        DrawUiHandles(origin, size);
        if (EditsUi) return;
        DrawLightIcons(cam, origin, size);
        if (Tool == GizmoTool.Collider)
        {
            DrawColliderHandles(cam, origin, size);
            DrawLinkHandles(cam, origin, size);
            return;
        }
        if (BuildGizmo(cam, origin, size) is not { } g)
        {
            DrawLinkHandles(cam, origin, size);
            return;
        }
        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(origin, origin + size, true);
        Vector4[] colors = [AxisX, AxisY, AxisZ];
        float thick = Theme.S(2.2f);
        bool dragging = _activeHandle != Handle.None;
        Handle shown = dragging ? _activeHandle : _hotHandle;

        uint Col(Handle h, Vector4 baseColor, float alpha = 1f)
        {
            if (shown == h) return Theme.U32(HandleHot);
            // While dragging, the other handles step back.
            float a = alpha * (dragging ? 0.25f : 1f);
            return Theme.U32(baseColor with { W = baseColor.W * a });
        }

        switch (Tool)
        {
            case GizmoTool.Move:
            {
                foreach (var plane in new[] { Handle.PlaneXZ, Handle.PlaneXY, Handle.PlaneYZ })
                {
                    if (PlaneQuad(g, plane) is not { } q) continue;
                    var c = plane switch { Handle.PlaneXY => AxisZ, Handle.PlaneXZ => AxisY, _ => AxisX };
                    dl.AddQuadFilled(q[0], q[1], q[2], q[3], Col(plane, c, 0.35f));
                    dl.AddQuad(q[0], q[1], q[2], q[3], Col(plane, c, 0.9f), Theme.S(1));
                }
                for (int i = 0; i < 3; i++)
                {
                    if (g.Visibility[i] <= 0) continue;
                    var col = Col(Handle.X + i, colors[i], g.Visibility[i]);
                    var dir = Vector2.Normalize(g.Ends[i] - g.Center);
                    var tip = g.Ends[i];
                    float head = Theme.S(12), w = Theme.S(5);
                    var baseP = tip - dir * head;
                    dl.AddLine(g.Center + dir * Theme.S(10), baseP, col, thick);
                    var side = new Vector2(-dir.Y, dir.X) * w;
                    dl.AddTriangleFilled(tip, baseP + side, baseP - side, col);
                }
                dl.AddRectFilled(g.Center - new Vector2(Theme.S(5)), g.Center + new Vector2(Theme.S(5)), Col(Handle.Center, new Vector4(1, 1, 1, 0.9f)), Theme.S(1.5f));
                break;
            }
            case GizmoTool.Scale:
            {
                for (int i = 0; i < 3; i++)
                {
                    if (g.Visibility[i] <= 0) continue;
                    var col = Col(Handle.X + i, colors[i], g.Visibility[i]);
                    var dir = Vector2.Normalize(g.Ends[i] - g.Center);
                    var tip = g.Ends[i];
                    // While dragging, the handle stretches with the mouse to show the amount.
                    if (dragging && _activeHandle == Handle.X + i)
                        tip = g.Center + (tip - g.Center) * (1f + Vector2.Dot(ImGui.GetIO().MousePos - _gStartMouse, dir) / MathF.Max(1f, Vector2.Distance(g.Ends[i], g.Center)));
                    dl.AddLine(g.Center + dir * Theme.S(11), tip, col, thick);
                    float b = Theme.S(4.5f);
                    dl.AddRectFilled(tip - new Vector2(b), tip + new Vector2(b), col, Theme.S(1));
                }
                float cb = Theme.S(7);
                dl.AddRectFilled(g.Center - new Vector2(cb), g.Center + new Vector2(cb), Col(Handle.Center, new Vector4(1, 1, 1, 0.85f)), Theme.S(2));
                break;
            }
            case GizmoTool.Rotate:
            {
                // Outline of the whole sphere so the rings read as a ball.
                dl.AddCircle(g.Center, Vector2.Distance(g.Center, g.ToScreen(g.Pivot + g.Camera.Right * g.Length * 0.9f)), Theme.U32(new Vector4(1, 1, 1, dragging ? 0.08f : 0.18f)), 48, Theme.S(1));
                for (int i = 0; i < 3; i++)
                {
                    var ring = Ring(g, i, out var front);
                    var col = Col(Handle.X + i, colors[i]);
                    var back = Theme.U32(colors[i] with { W = dragging ? 0.08f : 0.22f });
                    for (int k = 0; k < ring.Length; k++)
                    {
                        int k2 = (k + 1) % ring.Length;
                        bool isFront = front[k] && front[k2];
                        dl.AddLine(ring[k], ring[k2], isFront || (dragging && _activeHandle == Handle.X + i) ? col : back, isFront ? thick : Theme.S(1));
                    }
                }
                if (dragging)
                {
                    // A pie slice from where the drag started to the mouse.
                    var io = ImGui.GetIO();
                    var a = _gStartMouse - g.Center;
                    var b = io.MousePos - g.Center;
                    if (a.LengthSquared() > 4 && b.LengthSquared() > 4)
                    {
                        float r = Theme.S(40);
                        float a0 = MathF.Atan2(a.Y, a.X);
                        float sweep = MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a, b));
                        dl.PathLineTo(g.Center);
                        dl.PathArcTo(g.Center, r, a0, a0 + sweep, 24);
                        dl.PathFillConvex(Theme.U32(HandleHot with { W = 0.25f }));
                        dl.AddLine(g.Center, g.Center + Vector2.Normalize(a) * r, Theme.U32(HandleHot with { W = 0.7f }), Theme.S(1));
                        dl.AddLine(g.Center, g.Center + Vector2.Normalize(b) * r, Theme.U32(HandleHot), Theme.S(1.5f));
                    }
                }
                dl.AddCircleFilled(g.Center, Theme.S(2.5f), Theme.U32(new Vector4(1, 1, 1, 0.8f)));
                break;
            }
        }
        dl.PopClipRect();
        DrawLinkHandles(cam, origin, size); // over the gizmo: they are picked first too
    }

    // ---------------------------------------------------------------- toolbar

    /// <summary>Move/rotate/scale, local/world and snap buttons, drawn in the scene toolbar.</summary>
    void DrawToolButtons()
    {
        var tools = new (Icon Icon, string Tip)[]
        {
            (Icon.Move, "Move (W)"), (Icon.Rotate, "Rotate (E)"), (Icon.Scale, "Scale (R)"),
            (Icon.Sliders, "Resize colliders (C)"),
        };
        for (int i = 0; i < tools.Length; i++)
        {
            if (i > 0) ImGui.SameLine(0, Theme.S(2));
            if (W.IconButton($"##tool{i}", tools[i].Icon, tools[i].Tip, active: (int)Tool == i)) SetTool(i);
        }
        ImGui.SameLine(0, Theme.S(8));
        bool scale = Tool == GizmoTool.Scale;
        if (W.IconButton("##space", _settings.GizmoLocal || scale ? Icon.Pivot : Icon.Globe,
                scale ? "Scale always uses the entity's own axes"
                      : _settings.GizmoLocal ? "Local axes: handles follow the entity's rotation (X to switch)" : "World axes (X to switch)",
                active: _settings.GizmoLocal && !scale))
        {
            if (!scale) { _settings.GizmoLocal = !_settings.GizmoLocal; _settings.Save(); }
        }
        ImGui.SameLine(0, Theme.S(2));
        if (W.IconButton("##snap", Icon.Magnet,
                _settings.Snap
                    ? $"Snapping on: {_settings.MoveSnap:0.##} units · {_settings.RotateSnap:0.#}° · {_settings.ScaleSnap:0.##} scale. Hold Ctrl to move freely. Right-click to change steps."
                    : "Snapping off. Hold Ctrl to snap, or click to keep it on. Right-click to change steps.",
                active: _settings.Snap))
        {
            _settings.Snap = !_settings.Snap;
            _settings.Save();
        }
        if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) ImGui.OpenPopup("##snapsteps");
        DrawSnapPopup();
    }

    void DrawSnapPopup()
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.D(14), Theme.D(12)));
        if (ImGui.BeginPopup("##snapsteps"))
        {
            W.Text("Snap steps", Theme.Text, Theme.Medium);
            W.Spacing(6);
            ImGui.PushItemWidth(Theme.S(140));
            float move = _settings.MoveSnap, rot = _settings.RotateSnap, scl = _settings.ScaleSnap;
            bool changed = false;
            changed |= ImGui.DragFloat("Move", ref move, 0.05f, 0.01f, 100f, "%.2f units");
            changed |= ImGui.DragFloat("Rotate", ref rot, 0.5f, 1f, 180f, "%.0f°");
            changed |= ImGui.DragFloat("Scale", ref scl, 0.01f, 0.01f, 10f, "%.2f");
            ImGui.PopItemWidth();
            W.Spacing(4);
            ImGui.PushFont(Theme.Small);
            foreach (var (label, m) in new[] { ("¼", 0.25f), ("½", 0.5f), ("1", 1f) })
            {
                if (ImGui.Button($"{label} tile")) { move = m; changed = true; }
                ImGui.SameLine();
            }
            ImGui.NewLine();
            ImGui.PopFont();
            if (changed)
            {
                _settings.MoveSnap = MathF.Max(0.01f, move);
                _settings.RotateSnap = Math.Clamp(rot, 1f, 180f);
                _settings.ScaleSnap = MathF.Max(0.01f, scl);
                _settings.Save();
            }
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }
}
