using System.Numerics;
using Ephir.Editor.Ui;
using Ephir.Graphics;
using Ephir.Scenes;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

/// <summary>
/// Moving the scene view's camera, as in Unreal Engine:
/// <list type="bullet">
/// <item>Right drag: look around. While it is held, WASD flies, Q/E go down/up, Shift is faster and the wheel sets
/// the speed.</item>
/// <item>Left drag (not on the selection or a handle): move forward/back and turn. A click still selects.</item>
/// <item>Left + right drag, or middle drag: pan up/down and sideways.</item>
/// <item>Alt + left drag: orbit around the point the view looks at. Alt + right drag: dolly. Alt + middle drag: pan.</item>
/// <item>Wheel: zoom towards the cursor. F: focus the selection.</item>
/// <item>Orthographic views: left, right and middle drag all pan.</item>
/// <item>Numpad 1/3/7 (Ctrl: opposite side), 5 perspective/orthographic, and the axes in the corner pick a view.</item>
/// </list>
/// </summary>
sealed partial class SceneEditor
{
    enum NavMode { None, Look, Move, Orbit, Pan, Dolly }

    bool _navigating;
    NavMode _nav;
    float? _targetPitch;
    float _flySpeed = 8f;
    double _speedShownUntil;
    int _axesHot = -1;
    (bool Active, Entity? Entity) _pendingPick;

    /// <summary>The right mouse button steers the camera: WASD flies it instead of picking tools.</summary>
    public bool Flying => _navigating && ImGui.IsMouseDown(ImGuiMouseButton.Right);

    /// <summary>Eases the camera towards a view picked with the axes widget or the numpad.</summary>
    void EaseView(float dt)
    {
        float k = 1f - MathF.Exp(-14f * dt);
        _viewCamera.Yaw += (_targetYaw - _viewCamera.Yaw) * k;
        if (_targetPitch is { } pitch)
        {
            _viewCamera.Pitch += (pitch - _viewCamera.Pitch) * k;
            if (MathF.Abs(pitch - _viewCamera.Pitch) < 0.01f) (_viewCamera.Pitch, _targetPitch) = (pitch, null);
        }
    }

    void StartNavigating() => _navigating = true;

    void Navigate(ImGuiIOPtr io, Vector2 origin, Vector2 size, bool hovered)
    {
        var cam = _viewCamera;
        bool left = ImGui.IsMouseDown(ImGuiMouseButton.Left), right = ImGui.IsMouseDown(ImGuiMouseButton.Right),
             middle = ImGui.IsMouseDown(ImGuiMouseButton.Middle);

        // Starting: right or middle press, or Alt + left. A plain left drag starts from the picking code.
        if (!_navigating && hovered && !_pressed &&
            (ImGui.IsMouseClicked(ImGuiMouseButton.Right) || ImGui.IsMouseClicked(ImGuiMouseButton.Middle) ||
             io.KeyAlt && ImGui.IsMouseClicked(ImGuiMouseButton.Left)))
            _navigating = true;
        if (_navigating && !left && !right && !middle) _navigating = false;

        // The buttons held right now decide what the mouse does, so pressing the other one mid-drag switches.
        bool ortho = cam.Projection == CameraProjection.Orthographic;
        _nav = !_navigating ? NavMode.None
            : io.KeyAlt ? (left ? NavMode.Orbit : right ? NavMode.Dolly : NavMode.Pan)
            : ortho || middle || left && right ? NavMode.Pan
            : right ? NavMode.Look
            : NavMode.Move;

        var delta = io.MouseDelta;
        switch (_nav)
        {
            case NavMode.Look:
                Look(cam, delta);
                break;
            case NavMode.Move:
                // Left drag: up/down goes forward/back along the ground, sideways turns.
                Turn(cam, delta.X, 0);
                var ahead = cam.Forward with { Y = 0 };
                if (ahead.LengthSquared() < 1e-6f) ahead = cam.Up with { Y = 0 };
                cam.Target += Vector3.Normalize(ahead) * (-delta.Y * MoveScale(cam));
                break;
            case NavMode.Orbit:
                _targetPitch = null;
                _targetYaw -= delta.X * 0.3f;
                cam.Yaw = _targetYaw;
                cam.Pitch = Math.Clamp(cam.Pitch + delta.Y * 0.25f, -89f, 89f);
                break;
            case NavMode.Pan:
                Pan(cam, delta, size);
                break;
            case NavMode.Dolly:
                ZoomBy(cam, MathF.Exp((delta.Y - delta.X) * 0.01f), null);
                break;
        }
        if (right && _navigating) Fly(cam, io);

        if (hovered && io.MouseWheel != 0 && !(right && _navigating))
        {
            var ray = cam.ScreenPointToRay(io.MousePos - origin, (int)size.X, (int)size.Y);
            ZoomBy(cam, MathF.Pow(0.88f, io.MouseWheel), PointUnder(cam, ray));
        }

        if (hovered && !io.WantTextInput && !_navigating) ViewKeys(io);
    }

    /// <summary>World units a pixel of left drag moves the camera: more when it looks from further away.</summary>
    static float MoveScale(Camera cam) => MathF.Max(0.02f, cam.Distance * 0.004f);

    /// <summary>Turns the camera where it stands, as a head turns.</summary>
    void Look(Camera cam, Vector2 delta) => Turn(cam, delta.X, delta.Y);

    void Turn(Camera cam, float dx, float dy)
    {
        if (dx == 0 && dy == 0) return;
        var eye = cam.Position;
        _targetPitch = null;
        _targetYaw -= 0.25f * dx;
        cam.Yaw = _targetYaw;
        cam.Pitch = Math.Clamp(cam.Pitch + dy * 0.25f, -89f, 89f);
        cam.Target = eye + cam.Forward * cam.Distance;
    }

    /// <summary>Numpad views, and Shift+Q / Shift+E to turn by 90° (plain E is the rotate tool).</summary>
    void ViewKeys(ImGuiIOPtr io)
    {
        if (io.KeyShift && ImGui.IsKeyPressed(ImGuiKey.Q, false)) _targetYaw -= 90f;
        if (io.KeyShift && ImGui.IsKeyPressed(ImGuiKey.E, false)) _targetYaw += 90f;
        float side = io.KeyCtrl ? -1f : 1f;
        if (ImGui.IsKeyPressed(ImGuiKey.Keypad1, false)) LookAlong(-Vector3.UnitZ * side);
        if (ImGui.IsKeyPressed(ImGuiKey.Keypad3, false)) LookAlong(-Vector3.UnitX * side);
        if (ImGui.IsKeyPressed(ImGuiKey.Keypad7, false)) LookAlong(-Vector3.UnitY * side);
        if (ImGui.IsKeyPressed(ImGuiKey.Keypad5, false)) ToggleProjection();
    }

    /// <summary>WASD while the right button is held: fly through the scene.</summary>
    void Fly(Camera cam, ImGuiIOPtr io)
    {
        if (io.MouseWheel != 0)
        {
            _flySpeed = Math.Clamp(_flySpeed * MathF.Pow(1.25f, io.MouseWheel), 0.5f, 500f);
            _speedShownUntil = ImGui.GetTime() + 1.2;
        }
        if (io.WantTextInput) return;
        var move = Vector3.Zero;
        bool ortho = cam.Projection == CameraProjection.Orthographic;
        var forward = ortho ? Vector3.Normalize(cam.Up) : cam.Forward;
        if (ImGui.IsKeyDown(ImGuiKey.W)) move += forward;
        if (ImGui.IsKeyDown(ImGuiKey.S)) move -= forward;
        if (ImGui.IsKeyDown(ImGuiKey.D)) move += cam.Right;
        if (ImGui.IsKeyDown(ImGuiKey.A)) move -= cam.Right;
        if (ImGui.IsKeyDown(ImGuiKey.E)) move += Vector3.UnitY;
        if (ImGui.IsKeyDown(ImGuiKey.Q)) move -= Vector3.UnitY;
        if (move == Vector3.Zero) return;
        float speed = _flySpeed * (io.KeyShift ? 3f : 1f) * (ortho ? MathF.Max(0.2f, cam.OrthoSize / 10f) : 1f);
        cam.Target += Vector3.Normalize(move) * speed * io.DeltaTime;
    }

    /// <summary>Slides the view, keeping the point under the cursor under it.</summary>
    static void Pan(Camera cam, Vector2 delta, Vector2 size)
    {
        float worldPerPixel = cam.Projection == CameraProjection.Orthographic
            ? cam.OrthoSize / size.Y
            : 2f * cam.Distance * MathF.Tan(cam.FieldOfView * MathF.PI / 360f) / size.Y;
        var d = delta * worldPerPixel;
        cam.Target += -cam.Right * d.X + cam.Up * d.Y;
    }

    /// <summary>
    /// Zooms by <paramref name="factor"/> (below 1 is closer). Around a point, that point stays under the cursor:
    /// the camera moves towards it along the cursor's ray.
    /// </summary>
    static void ZoomBy(Camera cam, float factor, Vector3? around)
    {
        float before, after;
        if (cam.Projection == CameraProjection.Orthographic)
        {
            before = cam.OrthoSize;
            cam.OrthoSize = after = Math.Clamp(before * factor, 0.5f, 400f);
        }
        else
        {
            before = cam.Distance;
            cam.Distance = after = Math.Clamp(before * factor, 0.3f, 800f);
        }
        if (around is { } p && before > 0) cam.Target += (p - cam.Target) * (1f - after / before);
    }

    /// <summary>What the cursor points at: a thing in the scene, else the ground, else the plane of the view's target.</summary>
    Vector3? PointUnder(Camera cam, Ray ray)
    {
        if (Scene.Raycast(ray) is { } hit) return ray.Origin + Vector3.Normalize(ray.Direction) * hit.Distance;
        if (!LooksAtXY(cam) && ray.IntersectPlaneY(0) is { } ground && Vector3.Distance(ground, cam.Target) < cam.Distance * 20f + 50f) return ground;
        float facing = Vector3.Dot(ray.Direction, cam.Forward);
        return facing < 1e-4f ? null : ray.Origin + ray.Direction * (Vector3.Dot(cam.Target - ray.Origin, cam.Forward) / facing);
    }

    // ---------------------------------------------------------------- the axes in the corner

    static readonly (Vector3 Dir, string Label, string Name)[] ViewAxes =
    [
        (Vector3.UnitX, "X", "Right"), (Vector3.UnitY, "Y", "Top"), (Vector3.UnitZ, "Z", "Front"),
        (-Vector3.UnitX, "", "Left"), (-Vector3.UnitY, "", "Bottom"), (-Vector3.UnitZ, "", "Back"),
    ];

    const int CenterHit = 6;

    (Vector2 Center, float Radius) AxesRect(Vector2 origin, Vector2 size)
    {
        float r = Theme.S(38);
        return (origin + new Vector2(size.X - r - Theme.S(14), r + Theme.S(14)), r);
    }

    Vector2 AxisOnScreen(Vector3 dir, float radius) =>
        new Vector2(Vector3.Dot(dir, _viewCamera.Right), -Vector3.Dot(dir, _viewCamera.Up)) * radius * 0.72f;

    /// <summary>Clicks on the axes widget. Returns true when the mouse is over it, so nothing behind it is picked.</summary>
    bool UpdateViewAxes(Vector2 origin, Vector2 size, bool hovered)
    {
        _axesHot = -1;
        if (!hovered || _navigating || _pressed || size.X < Theme.S(200) || size.Y < Theme.S(140)) return false;
        var (center, radius) = AxesRect(origin, size);
        var mouse = ImGui.GetIO().MousePos;
        if (Vector2.Distance(mouse, center) > radius + Theme.S(12)) return false;

        float best = Theme.S(11);
        for (int i = 0; i < ViewAxes.Length; i++)
        {
            float d = Vector2.Distance(mouse, center + AxisOnScreen(ViewAxes[i].Dir, radius));
            // The axis nearer the viewer wins when two overlap.
            if (d < best || d < Theme.S(11) && _axesHot >= 0 && Vector3.Dot(ViewAxes[i].Dir, _viewCamera.Forward) < Vector3.Dot(ViewAxes[_axesHot].Dir, _viewCamera.Forward))
                (best, _axesHot) = (d, i);
        }
        if (_axesHot < 0 && Vector2.Distance(mouse, center) < Theme.S(10)) _axesHot = CenterHit;

        if (_axesHot >= 0)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            W.Tooltip(_axesHot == CenterHit
                ? _viewCamera.Projection == CameraProjection.Orthographic ? "Orthographic: click for perspective" : "Perspective: click for orthographic"
                : $"Look from the {ViewAxes[_axesHot].Name.ToLowerInvariant()}");
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                if (_axesHot == CenterHit) ToggleProjection();
                else LookAlong(-ViewAxes[_axesHot].Dir);
            }
        }
        return true;
    }

    /// <summary>Turns the view (eased) so it looks along <paramref name="forward"/>, at the same point.</summary>
    void LookAlong(Vector3 forward)
    {
        float yaw, pitch;
        if (MathF.Abs(forward.Y) > 0.5f)
        {
            pitch = forward.Y < 0 ? 89.9f : -89.9f;
            yaw = MathF.Round(_targetYaw / 90f) * 90f;
        }
        else
        {
            pitch = 0f;
            yaw = MathF.Atan2(-forward.X, -forward.Z) * 180f / MathF.PI;
        }
        // The shortest way round.
        _targetYaw += ((yaw - _targetYaw) % 360f + 540f) % 360f - 180f;
        _targetPitch = pitch;
    }

    void ToggleProjection()
    {
        var cam = _viewCamera;
        float halfTan = MathF.Tan(cam.FieldOfView * MathF.PI / 360f);
        if (cam.Projection == CameraProjection.Perspective)
        {
            cam.OrthoSize = Math.Clamp(2f * cam.Distance * halfTan, 0.5f, 400f);
            cam.Distance = 200f; // far back, so nothing in view is behind the camera
            cam.Projection = CameraProjection.Orthographic;
        }
        else
        {
            cam.Distance = Math.Clamp(cam.OrthoSize / (2f * halfTan), 0.3f, 800f);
            cam.Projection = CameraProjection.Perspective;
        }
    }

    /// <summary>The axes widget and the fly speed, over the viewport image.</summary>
    void DrawViewAxes(Vector2 origin, Vector2 size)
    {
        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(origin, origin + size, true);
        if (ImGui.GetTime() < _speedShownUntil)
        {
            var text = $"Fly speed {_flySpeed:0.#}";
            ImGui.PushFont(Theme.Small);
            var ts = ImGui.CalcTextSize(text);
            var at = origin + new Vector2((size.X - ts.X) / 2, Theme.S(14));
            dl.AddRectFilled(at - new Vector2(Theme.S(10), Theme.S(5)), at + ts + new Vector2(Theme.S(10), Theme.S(5)), Theme.U32(Theme.Chrome with { W = 0.85f }), Theme.S(8));
            dl.AddText(at, Theme.U32(Theme.Text), text);
            ImGui.PopFont();
        }
        if (size.X < Theme.S(200) || size.Y < Theme.S(140))
        {
            dl.PopClipRect();
            return;
        }

        var (center, radius) = AxesRect(origin, size);
        bool near = Vector2.Distance(ImGui.GetIO().MousePos, center) < radius + Theme.S(12);
        dl.AddCircleFilled(center, radius + Theme.S(4), Theme.U32(new Vector4(0.03f, 0.03f, 0.04f, near ? 0.6f : 0.35f)), 40);

        Vector4[] colors = [AxisX, AxisY, AxisZ];
        // Far ones first, so near ones are drawn over them.
        var order = Enumerable.Range(0, ViewAxes.Length).OrderByDescending(i => Vector3.Dot(ViewAxes[i].Dir, _viewCamera.Forward));
        ImGui.PushFont(Theme.Small);
        foreach (var i in order)
        {
            var (dir, label, _) = ViewAxes[i];
            var color = colors[i % 3];
            var p = center + AxisOnScreen(dir, radius);
            bool hot = _axesHot == i;
            if (i < 3)
            {
                dl.AddLine(center, p, Theme.U32(color with { W = 0.9f }), Theme.S(2));
                dl.AddCircleFilled(p, Theme.S(hot ? 10 : 8.5f), Theme.U32(hot ? Theme.Mix(color, Vector4.One, 0.35f) : color), 20);
                var ts = ImGui.CalcTextSize(label);
                dl.AddText(p - ts / 2, Theme.U32(new Vector4(0.05f, 0.05f, 0.06f, 1)), label);
            }
            else
            {
                dl.AddCircleFilled(p, Theme.S(hot ? 8 : 6.5f), Theme.U32(color with { W = hot ? 0.9f : 0.35f }), 20);
                dl.AddCircle(p, Theme.S(hot ? 8 : 6.5f), Theme.U32(color), 20, Theme.S(1.2f));
            }
        }
        dl.AddCircleFilled(center, Theme.S(_axesHot == CenterHit ? 6 : 4), Theme.U32(_axesHot == CenterHit ? Theme.Text : Theme.TextSecondary), 16);

        var mode = _viewCamera.Projection == CameraProjection.Orthographic ? "Ortho" : "Persp";
        var ms = ImGui.CalcTextSize(mode);
        var mp = center + new Vector2(-ms.X / 2, radius + Theme.S(8));
        dl.AddRectFilled(mp - new Vector2(Theme.S(6), Theme.S(2)), mp + ms + new Vector2(Theme.S(6), Theme.S(2)), Theme.U32(new Vector4(0.03f, 0.03f, 0.04f, 0.5f)), Theme.S(6));
        dl.AddText(mp, Theme.U32(Theme.TextSecondary), mode);
        ImGui.PopFont();
        dl.PopClipRect();
    }
}
