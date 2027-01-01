using System.Numerics;
using Ephir.Editor.Ui;
using Ephir.Graphics;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

/// <summary>Lights in the scene view: an icon to click for each one, and the reach of the selected one.</summary>
sealed partial class SceneEditor
{
    static float LightIconSize => Theme.S(20);

    IEnumerable<(Light Light, Vector2 At)> LightIcons(Camera cam, Vector2 origin, Vector2 size)
    {
        if (!SceneView) yield break;
        foreach (var light in Scene.All().Where(e => e.ActiveInHierarchy).SelectMany(e => e.GetComponents<Light>()))
        {
            var p = light.Transform.Position;
            if (cam.Projection == CameraProjection.Perspective && Vector3.Dot(p - cam.Position, cam.Forward) < cam.Near) continue;
            yield return (light, OnScreen(cam, p, origin, size));
        }
    }

    /// <summary>The entity of the light whose icon is under the mouse.</summary>
    Entity? PickLight(Camera cam, Vector2 origin, Vector2 size, Vector2 mouse)
    {
        Entity? best = null;
        float nearest = LightIconSize * 0.6f;
        foreach (var (light, at) in LightIcons(cam, origin, size))
        {
            float distance = Vector2.Distance(mouse, at);
            if (distance > nearest) continue;
            (best, nearest) = (light.Entity, distance);
        }
        return best;
    }

    void DrawLightIcons(Camera cam, Vector2 origin, Vector2 size)
    {
        var dl = ImGui.GetWindowDrawList();
        dl.PushClipRect(origin, origin + size, true);
        foreach (var (light, at) in LightIcons(cam, origin, size))
        {
            if (light.Entity == Selected) continue; // its handles are there
            var color = ToSrgb(light.Color with { A = 1f });
            dl.AddCircleFilled(at, LightIconSize * 0.72f, Theme.U32(new Vector4(0, 0, 0, 0.45f)));
            Icons.Draw(dl, Icon.Light, at, LightIconSize, Theme.U32(light.Enabled ? color : color with { W = 0.35f }));
        }
        dl.PopClipRect();
    }

    /// <summary>A sphere for a point light, a cone for a spot, parallel rays for the sun.</summary>
    static void DrawLightShape(RenderContext ctx, Light light)
    {
        var color = new Color(1f, 0.85f, 0.35f, 1f);
        var t = light.Transform;
        Vector3 center = t.Position, right = t.Right, up = t.Up, forward = t.Forward;
        const int segments = 48;

        void Circle(Vector3 middle, Vector3 x, Vector3 y)
        {
            for (int i = 0; i < segments; i++)
            {
                var (s0, c0) = MathF.SinCos(i * MathF.Tau / segments);
                var (s1, c1) = MathF.SinCos((i + 1) * MathF.Tau / segments);
                ctx.DrawOverlayLine(middle + x * c0 + y * s0, middle + x * c1 + y * s1, color);
            }
        }

        switch (light.Type)
        {
            case LightType.Directional:
                Circle(center, right * 0.3f, up * 0.3f);
                for (int i = 0; i < 8; i++)
                {
                    var (s, c) = MathF.SinCos(i * MathF.Tau / 8);
                    var from = center + (right * c + up * s) * 0.3f;
                    ctx.DrawOverlayLine(from, from + forward * 1.5f, color);
                }
                break;
            case LightType.Point:
                Circle(center, Vector3.UnitX * light.Range, Vector3.UnitY * light.Range);
                Circle(center, Vector3.UnitX * light.Range, Vector3.UnitZ * light.Range);
                Circle(center, Vector3.UnitY * light.Range, Vector3.UnitZ * light.Range);
                break;
            case LightType.Spot:
                // The rim lies on the sphere of the range, so wide cones stay readable.
                var (sin, cos) = MathF.SinCos(Math.Clamp(light.SpotAngle, 1f, 179f) * MathF.PI / 360f);
                var rim = center + forward * (light.Range * cos);
                float radius = light.Range * sin;
                Circle(rim, right * radius, up * radius);
                foreach (var side in (ReadOnlySpan<Vector3>)[right, -right, up, -up]) ctx.DrawOverlayLine(center, rim + side * radius, color);
                break;
        }
    }
}
