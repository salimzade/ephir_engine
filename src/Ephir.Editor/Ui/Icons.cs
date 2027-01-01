using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ImGuiNET;

namespace Ephir.Editor.Ui;

public enum Icon
{
    /// <summary>Ephir's own mark. The others, except Light and Effects, are from the Solar set.</summary>
    Logo,
    Plus, Gear, Play, Pause, Step, Stop, Grid, Tiles, List, Tree, Terminal, Chart, Folder, Image, File, Script,
    Shader, Scene, Prefab, Cube, Search, Close, ChevronRight, ChevronDown, Up, Import, Trash, Pencil, External, Bell,
    Keyboard, Palette, Layout, Compact, Maximize, Info, Sliders, Monitor, More, Move, Rotate, Scale, Magnet,
    Globe, Pivot, Collider, Sound, Timeline, Animation, Build, Light, Effects,
}

/// <summary>
/// The editor's icons: SVG files from the Solar set (see Icons/LICENSE.txt) embedded in the assembly and drawn as
/// vectors with ImGui's draw list, so they are sharp at any interface scale.
/// </summary>
static partial class Icons
{
    /// <summary>One outline in the 24 × 24 box of the SVG: stroked, or filled when <paramref name="Filled"/>.</summary>
    internal sealed record Shape(Vector2[] Points, bool Closed, bool Filled);

    const float Box = 24, StrokeWidth = 1.5f;

    static readonly Dictionary<Icon, string> Files = new()
    {
        [Icon.Plus] = "add-linear",
        [Icon.Gear] = "settings-linear",
        [Icon.Play] = "play-bold",
        [Icon.Pause] = "pause-bold",
        [Icon.Step] = "skip-next-bold",
        [Icon.Stop] = "stop-bold",
        [Icon.Grid] = "grid-3x3-linear",
        [Icon.Tiles] = "widget-linear",
        [Icon.List] = "list-unordered-linear",
        [Icon.Tree] = "folder-tree-linear",
        [Icon.Terminal] = "programming-linear",
        [Icon.Chart] = "chart-2-linear",
        [Icon.Folder] = "folder-linear",
        [Icon.Image] = "gallery-linear",
        [Icon.File] = "file-linear",
        [Icon.Script] = "code-linear",
        [Icon.Shader] = "code-2-linear",
        [Icon.Scene] = "layers-minimalistic-linear",
        [Icon.Prefab] = "box-linear",
        [Icon.Cube] = "box-minimalistic-linear",
        [Icon.Search] = "magnifier-linear",
        [Icon.Close] = "close-linear",
        [Icon.ChevronRight] = "alt-arrow-right-linear",
        [Icon.ChevronDown] = "alt-arrow-down-linear",
        [Icon.Up] = "arrow-up-linear",
        [Icon.Import] = "import-linear",
        [Icon.Trash] = "trash-bin-minimalistic-linear",
        [Icon.Pencil] = "pen-linear",
        [Icon.External] = "square-arrow-right-up-linear",
        [Icon.Bell] = "bell-linear",
        [Icon.Keyboard] = "keyboard-linear",
        [Icon.Palette] = "palette-round-linear",
        [Icon.Layout] = "widget-5-linear",
        [Icon.Compact] = "hamburger-menu-linear",
        [Icon.Maximize] = "full-screen-linear",
        [Icon.Info] = "info-circle-linear",
        [Icon.Sliders] = "tuning-2-linear",
        [Icon.Monitor] = "monitor-linear",
        [Icon.More] = "menu-dots-linear",
        [Icon.Move] = "move-linear",
        [Icon.Rotate] = "restart-linear",
        [Icon.Scale] = "maximize-square-minimalistic-linear",
        [Icon.Magnet] = "magnet-linear",
        [Icon.Globe] = "global-linear",
        [Icon.Pivot] = "move-3d-linear",
        [Icon.Collider] = "full-screen-square-linear",
        [Icon.Sound] = "volume-loud-linear",
        [Icon.Timeline] = "stopwatch-linear",
        [Icon.Animation] = "running-2-linear",
        [Icon.Build] = "sledgehammer-linear",
        [Icon.Light] = "ephir-light",
        [Icon.Effects] = "ephir-effects",
    };

    static readonly Dictionary<Icon, Shape[]> Loaded = [];
    static Vector2[] _points = new Vector2[256];

    internal static Shape[] ShapesOf(Icon icon)
    {
        if (Loaded.TryGetValue(icon, out var shapes)) return shapes;
        using var stream = typeof(Icons).Assembly.GetManifestResourceStream($"icons/{Files[icon]}.svg")
            ?? throw new FileNotFoundException($"The icon {Files[icon]}.svg is not embedded in the editor.");
        return Loaded[icon] = Parse(XDocument.Load(stream).Root!);
    }

    /// <summary>Draws an icon in a <paramref name="size"/> box around <paramref name="center"/>.</summary>
    public static void Draw(ImDrawListPtr dl, Icon icon, Vector2 center, float size, uint color)
    {
        if (icon == Icon.Logo)
        {
            DrawLogo(dl, center, size, color);
            return;
        }
        float scale = size / Box;
        float thickness = MathF.Max(1.2f, StrokeWidth * scale);
        var origin = center - new Vector2(size / 2);
        foreach (var shape in ShapesOf(icon))
        {
            // Curves are cut finely for big icons; in small ones points closer than a pixel only blur the line.
            if (_points.Length < shape.Points.Length) _points = new Vector2[shape.Points.Length];
            var points = _points;
            int count = 0;
            for (int i = 0; i < shape.Points.Length; i++)
            {
                var p = origin + shape.Points[i] * scale;
                bool last = i == shape.Points.Length - 1;
                if (count > 0 && Vector2.DistanceSquared(p, points[count - 1]) < 0.5f)
                {
                    if (!last || shape.Closed || count == 1) continue;
                    count--; // the line still ends exactly where it should
                }
                points[count++] = p;
            }
            if (shape.Closed && count > 2 && Vector2.DistanceSquared(points[0], points[count - 1]) < 0.5f) count--;

            if (shape.Filled) dl.AddConvexPolyFilled(ref points[0], count, color);
            else if (count < 2) dl.AddCircleFilled(points[0], thickness / 2, color); // a dot: a line of almost no length
            else
            {
                dl.AddPolyline(ref points[0], count, color, shape.Closed ? ImDrawFlags.Closed : ImDrawFlags.None, thickness);
                if (shape.Closed || thickness < 1.6f) continue;
                dl.AddCircleFilled(points[0], thickness / 2, color); // round ends
                dl.AddCircleFilled(points[count - 1], thickness / 2, color);
            }
        }
    }

    // ---------------------------------------------------------------- SVG, as far as the Solar set uses it

    static Shape[] Parse(XElement svg)
    {
        var shapes = new List<Shape>();
        foreach (var e in svg.Descendants())
        {
            bool filled = e.AncestorsAndSelf().Select(a => (string?)a.Attribute("fill")).FirstOrDefault(f => f is not null) is not (null or "none");
            if (e.Name.LocalName == "path") ParsePath((string)e.Attribute("d")!, filled, shapes);
            else if (e.Name.LocalName == "circle")
            {
                var c = new Vector2((float)e.Attribute("cx")!, (float)e.Attribute("cy")!);
                float r = (float)e.Attribute("r")!;
                shapes.Add(new Shape([.. Enumerable.Range(0, 32).Select(i => c + r * new Vector2(MathF.Cos(i * MathF.Tau / 32), MathF.Sin(i * MathF.Tau / 32)))],
                    Closed: true, filled));
            }
        }
        return [.. shapes];
    }

    /// <summary>Path data with absolute M, L, H, V, C and Z.</summary>
    static void ParsePath(string data, bool filled, List<Shape> shapes)
    {
        var points = new List<Vector2>();
        void Finish(bool closed)
        {
            if (points.Count > 0)
            {
                // ImGui smooths the edge of a filled shape on the outside only when it goes clockwise.
                float area = 0;
                for (int i = 0; i < points.Count; i++)
                {
                    var (a, b) = (points[i], points[(i + 1) % points.Count]);
                    area += a.X * b.Y - b.X * a.Y;
                }
                if (filled && area < 0) points.Reverse();
                shapes.Add(new Shape([.. points], closed || filled, filled));
            }
            points.Clear();
        }

        foreach (Match command in Commands().Matches(data))
        {
            var n = Numbers().Matches(command.Groups[2].Value).Select(m => float.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
            switch (command.Groups[1].Value)
            {
                case "M":
                    Finish(closed: false);
                    goto case "L";
                case "L":
                    for (int i = 0; i < n.Length; i += 2) points.Add(new Vector2(n[i], n[i + 1]));
                    break;
                case "H":
                    foreach (var x in n) points.Add(new Vector2(x, points[^1].Y));
                    break;
                case "V":
                    foreach (var y in n) points.Add(new Vector2(points[^1].X, y));
                    break;
                case "C":
                    for (int i = 0; i < n.Length; i += 6)
                    {
                        var (a, b, c, d) = (points[^1], new Vector2(n[i], n[i + 1]), new Vector2(n[i + 2], n[i + 3]), new Vector2(n[i + 4], n[i + 5]));
                        for (int s = 1; s <= 8; s++)
                        {
                            float t = s / 8f, u = 1 - t;
                            points.Add(u * u * u * a + 3 * u * u * t * b + 3 * u * t * t * c + t * t * t * d);
                        }
                    }
                    break;
                case "Z":
                    Finish(closed: true);
                    break;
                default:
                    throw new FormatException($"The icon uses the path command {command.Groups[1].Value}, which the editor can't draw.");
            }
        }
        Finish(closed: false);
    }

    [GeneratedRegex("([A-Za-z])([^A-Za-z]*)")]
    private static partial Regex Commands();

    [GeneratedRegex(@"-?(\d+\.?\d*|\.\d+)")]
    private static partial Regex Numbers();

    // ---------------------------------------------------------------- logo

    /// <summary>An isometric cube: Ephir's mark.</summary>
    static void DrawLogo(ImDrawListPtr dl, Vector2 center, float size, uint color)
    {
        float s = size / 2, thickness = MathF.Max(1.3f, size / 11f);
        Vector2 P(float x, float y) => center + new Vector2(x, y) * s;
        void Loop(params Span<Vector2> points) => dl.AddPolyline(ref points[0], points.Length, color, ImDrawFlags.Closed, thickness);

        Span<Vector2> top = [P(0, -0.9f), P(0.8f, -0.45f), P(0, 0), P(-0.8f, -0.45f)];
        dl.AddConvexPolyFilled(ref top[0], top.Length, color);
        Loop(P(-0.8f, -0.45f), P(0, 0), P(0, 0.9f), P(-0.8f, 0.45f));
        Loop(P(0.8f, -0.45f), P(0.8f, 0.45f), P(0, 0.9f), P(0, 0));
    }
}
