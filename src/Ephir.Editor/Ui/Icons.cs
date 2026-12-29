using System.Numerics;
using ImGuiNET;

namespace Ephir.Editor.Ui;

public enum Icon
{
    Plus, Gear, Play, Pause, Step, Grid, List, Terminal, Chart, Folder, Image, File, Shader, Search, Close,
    Sidebar, ChevronRight, ChevronDown, Cube, Import, Trash, Pencil, External, Bell, Keyboard, Palette,
    Layout, Compact, Info, Sliders, Monitor, More, Up, Stop, Move, Rotate, Scale, Magnet, Globe, Pivot, Collider, Sound,
}

/// <summary>Line icons drawn with ImGui's draw list, so the editor needs no icon font or image files.</summary>
static class Icons
{
    public static void Draw(ImDrawListPtr dl, Icon icon, Vector2 center, float size, uint color)
    {
        float s = size * 0.5f;
        float t = MathF.Max(1.3f, size / 11f);
        var c = center;
        Vector2 P(float x, float y) => c + new Vector2(x * s, y * s);
        void Line(params ReadOnlySpan<Vector2> pts) => Poly(dl, pts, color, t, closed: false);
        void Loop(params ReadOnlySpan<Vector2> pts) => Poly(dl, pts, color, t, closed: true);

        switch (icon)
        {
            case Icon.Plus:
                dl.AddLine(P(-0.75f, 0), P(0.75f, 0), color, t);
                dl.AddLine(P(0, -0.75f), P(0, 0.75f), color, t);
                break;
            case Icon.Close:
                dl.AddLine(P(-0.6f, -0.6f), P(0.6f, 0.6f), color, t);
                dl.AddLine(P(-0.6f, 0.6f), P(0.6f, -0.6f), color, t);
                break;
            case Icon.Gear:
                dl.AddCircle(c, s * 0.32f, color, 16, t);
                dl.AddCircle(c, s * 0.68f, color, 20, t);
                for (int i = 0; i < 8; i++)
                {
                    float a = i * MathF.PI / 4f;
                    var d = new Vector2(MathF.Cos(a), MathF.Sin(a));
                    dl.AddLine(c + d * s * 0.68f, c + d * s * 0.95f, color, t * 1.4f);
                }
                break;
            case Icon.Play:
                dl.AddTriangleFilled(P(-0.45f, -0.7f), P(0.7f, 0), P(-0.45f, 0.7f), color);
                break;
            case Icon.Pause:
                dl.AddRectFilled(P(-0.55f, -0.7f), P(-0.15f, 0.7f), color, s * 0.08f);
                dl.AddRectFilled(P(0.15f, -0.7f), P(0.55f, 0.7f), color, s * 0.08f);
                break;
            case Icon.Step:
                dl.AddTriangleFilled(P(-0.7f, -0.65f), P(0.3f, 0), P(-0.7f, 0.65f), color);
                dl.AddRectFilled(P(0.4f, -0.65f), P(0.7f, 0.65f), color, s * 0.06f);
                break;
            case Icon.Grid:
                foreach (var (x, y) in new[] { (-0.8f, -0.8f), (0.1f, -0.8f), (-0.8f, 0.1f), (0.1f, 0.1f) })
                    dl.AddRect(P(x, y), P(x + 0.7f, y + 0.7f), color, s * 0.15f, ImDrawFlags.None, t);
                break;
            case Icon.List:
                for (int i = -1; i <= 1; i++)
                {
                    dl.AddCircleFilled(P(-0.7f, i * 0.55f), t * 0.8f, color);
                    dl.AddLine(P(-0.35f, i * 0.55f), P(0.8f, i * 0.55f), color, t);
                }
                break;
            case Icon.Terminal:
                dl.AddRect(P(-0.9f, -0.75f), P(0.9f, 0.75f), color, s * 0.2f, ImDrawFlags.None, t);
                Line(P(-0.5f, -0.3f), P(-0.15f, 0), P(-0.5f, 0.3f));
                dl.AddLine(P(0.05f, 0.35f), P(0.5f, 0.35f), color, t);
                break;
            case Icon.Chart:
                dl.AddRectFilled(P(-0.75f, 0.1f), P(-0.4f, 0.8f), color, s * 0.08f);
                dl.AddRectFilled(P(-0.18f, -0.4f), P(0.18f, 0.8f), color, s * 0.08f);
                dl.AddRectFilled(P(0.4f, -0.8f), P(0.75f, 0.8f), color, s * 0.08f);
                break;
            case Icon.Folder:
                Loop(P(-0.9f, -0.55f), P(-0.3f, -0.55f), P(-0.12f, -0.35f), P(0.9f, -0.35f), P(0.9f, 0.7f), P(-0.9f, 0.7f));
                break;
            case Icon.Image:
                dl.AddRect(P(-0.85f, -0.7f), P(0.85f, 0.7f), color, s * 0.15f, ImDrawFlags.None, t);
                dl.AddCircleFilled(P(0.35f, -0.25f), s * 0.14f, color);
                Line(P(-0.85f, 0.55f), P(-0.3f, -0.05f), P(0.15f, 0.4f), P(0.4f, 0.15f), P(0.85f, 0.55f));
                break;
            case Icon.File:
                Loop(P(-0.6f, -0.85f), P(0.2f, -0.85f), P(0.65f, -0.4f), P(0.65f, 0.85f), P(-0.6f, 0.85f));
                Line(P(0.2f, -0.85f), P(0.2f, -0.4f), P(0.65f, -0.4f));
                break;
            case Icon.Shader:
                Line(P(-0.35f, -0.6f), P(-0.85f, 0), P(-0.35f, 0.6f));
                Line(P(0.35f, -0.6f), P(0.85f, 0), P(0.35f, 0.6f));
                dl.AddLine(P(0.12f, -0.75f), P(-0.12f, 0.75f), color, t);
                break;
            case Icon.Search:
                dl.AddCircle(P(-0.15f, -0.15f), s * 0.55f, color, 20, t);
                dl.AddLine(P(0.25f, 0.25f), P(0.8f, 0.8f), color, t * 1.2f);
                break;
            case Icon.Sidebar:
                dl.AddRect(P(-0.85f, -0.7f), P(0.85f, 0.7f), color, s * 0.2f, ImDrawFlags.None, t);
                dl.AddLine(P(-0.25f, -0.7f), P(-0.25f, 0.7f), color, t);
                break;
            case Icon.ChevronRight:
                Line(P(-0.2f, -0.5f), P(0.3f, 0), P(-0.2f, 0.5f));
                break;
            case Icon.ChevronDown:
                Line(P(-0.5f, -0.2f), P(0, 0.3f), P(0.5f, -0.2f));
                break;
            case Icon.Up:
                Line(P(-0.5f, 0.1f), P(0, -0.4f), P(0.5f, 0.1f));
                dl.AddLine(P(0, -0.4f), P(0, 0.6f), color, t);
                break;
            case Icon.Cube:
            {
                // An isometric cube: Ephir's mark.
                Span<Vector2> top = [P(0, -0.9f), P(0.8f, -0.45f), P(0, 0), P(-0.8f, -0.45f)];
                dl.AddConvexPolyFilled(ref top[0], top.Length, color);
                Loop(P(-0.8f, -0.45f), P(0, 0), P(0, 0.9f), P(-0.8f, 0.45f));
                Loop(P(0.8f, -0.45f), P(0.8f, 0.45f), P(0, 0.9f), P(0, 0));
                break;
            }
            case Icon.Collider:
                // A wireframe cube: the outline physics sees.
                Loop(P(0, -0.9f), P(0.8f, -0.45f), P(0.8f, 0.45f), P(0, 0.9f), P(-0.8f, 0.45f), P(-0.8f, -0.45f));
                Line(P(-0.8f, -0.45f), P(0, 0), P(0.8f, -0.45f));
                Line(P(0, 0), P(0, 0.9f));
                break;
            case Icon.Sound:
                // A speaker with two sound waves.
                Loop(P(-0.85f, -0.3f), P(-0.45f, -0.3f), P(0.05f, -0.75f), P(0.05f, 0.75f), P(-0.45f, 0.3f), P(-0.85f, 0.3f));
                dl.PathArcTo(P(0.05f, 0), s * 0.45f, -0.9f, 0.9f, 10);
                dl.PathStroke(color, ImDrawFlags.None, t);
                dl.PathArcTo(P(0.05f, 0), s * 0.8f, -0.9f, 0.9f, 12);
                dl.PathStroke(color, ImDrawFlags.None, t);
                break;
            case Icon.Import:
                dl.AddLine(P(0, -0.85f), P(0, 0.25f), color, t);
                Line(P(-0.4f, -0.15f), P(0, 0.25f), P(0.4f, -0.15f));
                Line(P(-0.85f, 0.25f), P(-0.85f, 0.8f), P(0.85f, 0.8f), P(0.85f, 0.25f));
                break;
            case Icon.Trash:
                dl.AddLine(P(-0.8f, -0.55f), P(0.8f, -0.55f), color, t);
                dl.AddLine(P(-0.25f, -0.8f), P(0.25f, -0.8f), color, t);
                Line(P(-0.6f, -0.55f), P(-0.45f, 0.85f), P(0.45f, 0.85f), P(0.6f, -0.55f));
                break;
            case Icon.Pencil:
                Loop(P(-0.75f, 0.75f), P(-0.65f, 0.3f), P(0.4f, -0.75f), P(0.75f, -0.4f), P(-0.3f, 0.65f));
                break;
            case Icon.External:
                Line(P(0.1f, -0.8f), P(0.8f, -0.8f), P(0.8f, -0.1f));
                dl.AddLine(P(0.8f, -0.8f), P(-0.05f, 0.05f), color, t);
                Line(P(-0.2f, -0.55f), P(-0.8f, -0.55f), P(-0.8f, 0.8f), P(0.55f, 0.8f), P(0.55f, 0.2f));
                break;
            case Icon.Bell:
                Loop(P(-0.7f, 0.45f), P(-0.5f, 0.2f), P(-0.5f, -0.25f), P(0, -0.75f), P(0.5f, -0.25f), P(0.5f, 0.2f), P(0.7f, 0.45f));
                dl.AddLine(P(-0.15f, 0.75f), P(0.15f, 0.75f), color, t);
                break;
            case Icon.Keyboard:
                dl.AddRect(P(-0.9f, -0.55f), P(0.9f, 0.55f), color, s * 0.15f, ImDrawFlags.None, t);
                for (int i = -1; i <= 1; i++) dl.AddCircleFilled(P(i * 0.45f, -0.15f), t * 0.7f, color);
                dl.AddLine(P(-0.45f, 0.25f), P(0.45f, 0.25f), color, t);
                break;
            case Icon.Palette:
                dl.AddCircle(c, s * 0.8f, color, 24, t);
                dl.AddCircleFilled(P(-0.3f, -0.3f), t, color);
                dl.AddCircleFilled(P(0.25f, -0.4f), t, color);
                dl.AddCircleFilled(P(0.45f, 0.1f), t, color);
                break;
            case Icon.Layout:
                dl.AddRect(P(-0.85f, -0.7f), P(0.85f, 0.7f), color, s * 0.15f, ImDrawFlags.None, t);
                dl.AddLine(P(-0.85f, -0.25f), P(0.85f, -0.25f), color, t);
                dl.AddLine(P(-0.2f, -0.25f), P(-0.2f, 0.7f), color, t);
                break;
            case Icon.Compact:
                for (int i = -1; i <= 1; i++)
                    dl.AddRect(P(-0.8f, i * 0.5f - 0.18f), P(0.8f, i * 0.5f + 0.18f), color, s * 0.1f, ImDrawFlags.None, t);
                break;
            case Icon.Sliders:
                dl.AddLine(P(-0.8f, -0.45f), P(0.8f, -0.45f), color, t);
                dl.AddLine(P(-0.8f, 0.45f), P(0.8f, 0.45f), color, t);
                dl.AddCircleFilled(P(0.3f, -0.45f), s * 0.2f, color);
                dl.AddCircleFilled(P(-0.3f, 0.45f), s * 0.2f, color);
                break;
            case Icon.Info:
                dl.AddCircle(c, s * 0.8f, color, 24, t);
                dl.AddLine(P(0, -0.05f), P(0, 0.45f), color, t);
                dl.AddCircleFilled(P(0, -0.35f), t * 0.75f, color);
                break;
            case Icon.Monitor:
                dl.AddRect(P(-0.85f, -0.7f), P(0.85f, 0.4f), color, s * 0.15f, ImDrawFlags.None, t);
                dl.AddLine(P(-0.35f, 0.8f), P(0.35f, 0.8f), color, t);
                dl.AddLine(P(0, 0.4f), P(0, 0.8f), color, t);
                break;
            case Icon.Stop:
                dl.AddRectFilled(P(-0.6f, -0.6f), P(0.6f, 0.6f), color, s * 0.12f);
                break;
            case Icon.Move:
                // Four arrows.
                dl.AddLine(P(-0.8f, 0), P(0.8f, 0), color, t);
                dl.AddLine(P(0, -0.8f), P(0, 0.8f), color, t);
                Line(P(-0.55f, -0.25f), P(-0.85f, 0), P(-0.55f, 0.25f));
                Line(P(0.55f, -0.25f), P(0.85f, 0), P(0.55f, 0.25f));
                Line(P(-0.25f, -0.55f), P(0, -0.85f), P(0.25f, -0.55f));
                Line(P(-0.25f, 0.55f), P(0, 0.85f), P(0.25f, 0.55f));
                break;
            case Icon.Rotate:
                dl.PathArcTo(c, s * 0.68f, MathF.PI * 0.15f, MathF.PI * 1.75f, 16);
                dl.PathStroke(color, ImDrawFlags.None, t);
                dl.AddTriangleFilled(P(0.95f, -0.62f), P(0.35f, -0.62f), P(0.68f, -0.05f), color);
                break;
            case Icon.Scale:
                dl.AddRect(P(-0.8f, -0.1f), P(0.1f, 0.8f), color, s * 0.1f, ImDrawFlags.None, t);
                Line(P(-0.8f, -0.45f), P(-0.8f, -0.8f), P(0.8f, -0.8f), P(0.8f, 0.8f), P(0.45f, 0.8f));
                dl.AddLine(P(-0.1f, 0.1f), P(0.55f, -0.55f), color, t);
                Line(P(0.15f, -0.55f), P(0.55f, -0.55f), P(0.55f, -0.15f));
                break;
            case Icon.Magnet:
                dl.PathArcTo(P(0, 0.05f), s * 0.6f, 0, MathF.PI, 12);
                dl.PathStroke(color, ImDrawFlags.None, t * 1.6f);
                dl.AddLine(P(-0.6f, 0.05f), P(-0.6f, -0.8f), color, t * 1.6f);
                dl.AddLine(P(0.6f, 0.05f), P(0.6f, -0.8f), color, t * 1.6f);
                dl.AddLine(P(-0.85f, -0.45f), P(-0.35f, -0.45f), color, t);
                dl.AddLine(P(0.35f, -0.45f), P(0.85f, -0.45f), color, t);
                break;
            case Icon.Globe:
                dl.AddCircle(c, s * 0.8f, color, 20, t);
                dl.AddEllipse(c, new Vector2(s * 0.35f, s * 0.8f), color, 0, 16, t);
                dl.AddLine(P(-0.8f, 0), P(0.8f, 0), color, t);
                break;
            case Icon.Pivot:
                // Local axes: a small tripod.
                dl.AddLine(P(-0.4f, 0.4f), P(-0.4f, -0.8f), color, t);
                dl.AddLine(P(-0.4f, 0.4f), P(0.8f, 0.4f), color, t);
                dl.AddLine(P(-0.4f, 0.4f), P(0.25f, -0.25f), color, t);
                dl.AddCircleFilled(P(-0.4f, 0.4f), t * 1.2f, color);
                break;
            case Icon.More:
                for (int i = -1; i <= 1; i++) dl.AddCircleFilled(P(i * 0.55f, 0), t * 0.9f, color);
                break;
        }
    }

    static void Poly(ImDrawListPtr dl, ReadOnlySpan<Vector2> points, uint color, float thickness, bool closed)
    {
        Span<Vector2> copy = stackalloc Vector2[points.Length];
        points.CopyTo(copy);
        dl.AddPolyline(ref copy[0], copy.Length, color, closed ? ImDrawFlags.Closed : ImDrawFlags.None, thickness);
    }
}
