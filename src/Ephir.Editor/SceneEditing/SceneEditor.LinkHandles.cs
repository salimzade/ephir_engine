using System.Numerics;
using Ephir.Editor.Ui;
using Ephir.Graphics;
using Ephir.Scenes;
using Ephir.Scenes.Navigation;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

// The two ends of a selected Nav Link, dragged in the scene view with any tool.
sealed partial class SceneEditor
{
    readonly record struct LinkEnd(NavLink Link, bool IsTo)
    {
        public Vector3 World => IsTo ? Link.WorldTo : Link.WorldFrom;
    }

    LinkEnd? _linkDrag, _linkHot;
    float _linkHeight;

    static readonly Vector4 LinkFromColor = new(0.3f, 0.9f, 1f, 1f), LinkToColor = new(1f, 0.6f, 0.2f, 1f);

    /// <summary>The ends of the selected entity's links, where they are on screen (in front of the camera).</summary>
    IEnumerable<(LinkEnd End, Vector2 At)> LinkEnds(Camera cam, Vector2 origin, Vector2 size)
    {
        if (Selected is not { ActiveInHierarchy: true } e) yield break;
        foreach (var link in e.Components.OfType<NavLink>())
        {
            if (!link.Enabled) continue;
            foreach (bool isTo in (bool[])[false, true])
            {
                var end = new LinkEnd(link, isTo);
                var p = end.World;
                if (Vector3.Dot(p - cam.Position, cam.Forward) <= 0.01f) continue; // behind the camera
                yield return (end, OnScreen(cam, p, origin, size));
            }
        }
    }

    /// <summary>Picks up and drags a link end. True while it owns the mouse.</summary>
    bool UpdateLinkHandles(Camera cam, Vector2 origin, Vector2 size, bool hovered, Ray ray)
    {
        var io = ImGui.GetIO();
        if (_linkDrag is { } drag)
        {
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left) || drag.Link.Entity.IsDestroyed)
            {
                _linkDrag = null;
                return true;
            }
            // Onto whatever is under the mouse; with Shift (or over nothing) along the height it had.
            Vector3? at = null;
            if (!io.KeyShift && Scene.Physics.Raycast(ray, out var hit)) at = hit.Point;
            at ??= ray.IntersectPlaneY(_linkHeight);
            if (at is not { } p) return true;
            if (Snapping) p = MathUtil.Snap(p, _settings.MoveSnap) with { Y = p.Y };
            MoveLinkEnd(drag, p);
            W.Tooltip($"{(drag.IsTo ? "To" : "From")}  {p.X:0.##}, {p.Y:0.##}, {p.Z:0.##}  ·  Shift: keep the height");
            return true;
        }

        _linkHot = null;
        if (!hovered || io.KeyAlt || ImGui.IsMouseDown(ImGuiMouseButton.Right)) return false;
        float best = Theme.S(9);
        foreach (var (end, at) in LinkEnds(cam, origin, size))
        {
            float d = Vector2.Distance(at, io.MousePos);
            if (d < best) (best, _linkHot) = (d, end);
        }
        if (_linkHot is not { } hot) return false;
        W.Tooltip(hot.IsTo ? "To: drag to move the end" : "From: drag to move the start");
        if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left)) return true;
        RecordChange();
        _linkDrag = hot;
        _linkHeight = hot.World.Y;
        return true;
    }

    /// <summary>Puts an end at a world position: in the link's own space, or moves the To Entity when it has one.</summary>
    internal static void MoveLinkEnd(NavLink link, bool isTo, Vector3 world)
    {
        if (isTo && link.ToEntity is { IsDestroyed: false } target)
        {
            target.Transform.Position = world;
            return;
        }
        var local = Matrix4x4.Invert(link.Transform.WorldMatrix, out var inverse) ? Vector3.Transform(world, inverse) : world - link.Transform.Position;
        if (isTo) link.To = local;
        else link.From = local;
    }

    static void MoveLinkEnd(LinkEnd end, Vector3 world) => MoveLinkEnd(end.Link, end.IsTo, world);

    void DrawLinkHandles(Camera cam, Vector2 origin, Vector2 size)
    {
        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(origin, origin + size, true);
        ImGui.PushFont(Theme.Small);
        foreach (var (end, at) in LinkEnds(cam, origin, size))
        {
            bool hot = (_linkDrag ?? _linkHot) == end;
            float r = Theme.S(hot ? 7 : 5.5f);
            var color = end.IsTo ? LinkToColor : LinkFromColor;
            dl.AddCircleFilled(at, r + Theme.S(1.5f), Theme.U32(new Vector4(0, 0, 0, 0.6f)));
            dl.AddCircleFilled(at, r, Theme.U32(hot ? HandleHot : color));
            dl.AddText(at + new Vector2(Theme.S(9), -Theme.S(7)), Theme.U32(color), end.IsTo ? "To" : "From");
        }
        ImGui.PopFont();
        dl.PopClipRect();
    }
}
