using System.Numerics;
using Ephir.Graphics;
using Ephir.Platform;
using Ephir.Render2D.Text;

namespace Ephir.Scenes.Ui;

/// <summary>
/// The button to press, as a picture: a key cap, a mouse with one button lit, or the gamepad button as it looks on the
/// player's own pad (A, ✕, d-pad…). With an <see cref="Action"/> it follows rebinding and the device used last.
/// </summary>
[ComponentMenu("UI/Control Icon")]
public sealed class UiControlIcon : UiComponent
{
    [Tooltip("The input action to show, such as Jump.")]
    public string Action = "";

    [Tooltip("A fixed control instead of an action's, such as Gamepad/A or Key/Space.")]
    public string Binding = "";

    [Tooltip("Color of the button itself.")]
    public Color Color = Color.FromSrgb(74, 80, 102);

    [Tooltip("Color of letters and arrows. Colored gamepad buttons keep their own.")]
    public Color SymbolColor = Color.White;

    static readonly Color Lit = Color.FromSrgb(240, 170, 60);

    /// <summary>The binding shown right now; "" for none.</summary>
    public string Current
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Binding)) return Binding;
            if (string.IsNullOrWhiteSpace(Action) || Scene?.Game is not { } game || !game.Input.Actions.Contains(Action)) return "";
            var bindings = game.Input.Action(Action).ActiveBindings;
            return bindings.FirstOrDefault(b => InputActionSet.IsGamepad(b) == game.Input.UsingGamepad) ?? bindings.FirstOrDefault() ?? "";
        }
    }

    protected internal override void Draw(UiDrawContext ctx)
    {
        var parts = Order(Current);
        if (parts.Length == 0) return;
        var style = Scene?.Game?.Input.LastGamepad?.Style ?? GamepadStyle.Xbox;
        var font = ctx.Fonts.Default;
        var r = Rect;

        // Side by side, centered, shrunk together when they don't fit.
        float gap = r.Height * 0.1f;
        var widths = parts.Select(p => Width(font, p, style, r.Height)).ToArray();
        float total = widths.Sum() + gap * (parts.Length - 1);
        float fit = total > r.Width && total > 0 ? r.Width / total : 1f;
        float height = parts.Length > 1 ? r.Height * fit : r.Height;
        float x = r.X + (r.Width - total * fit) * 0.5f, y = r.Y + (r.Height - height) * 0.5f;
        for (int i = 0; i < parts.Length; i++)
        {
            DrawControl(ctx, font, new UiRect(x, y, widths[i] * fit, height), parts[i], style);
            x += (widths[i] + gap) * fit;
        }
    }

    /// <summary>The controls of a binding in reading order: up, left, down, right for a set of four ("WASD").</summary>
    internal static string[] Order(string binding)
    {
        var p = binding.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return p.Length == 4 ? [p[0], p[2], p[1], p[3]] : p;
    }

    enum Look { Cap, Face, DPad, Stick, Mouse }

    static (Look Look, string Control) LookOf(string binding)
    {
        int slash = binding.IndexOf('/');
        var control = binding[(slash + 1)..].Trim().ToLowerInvariant();
        var device = slash < 0 ? "" : binding[..slash].Trim().ToLowerInvariant();
        return (device switch
        {
            "gamepad" when control is "a" or "b" or "x" or "y" => Look.Face,
            "gamepad" when control.StartsWith("dpad") => Look.DPad,
            "gamepad" when control.Contains("stick") => Look.Stick,
            "mouse" => Look.Mouse,
            _ => Look.Cap,
        }, control);
    }

    static float Width(Font font, string binding, GamepadStyle style, float height)
    {
        var (look, _) = LookOf(binding);
        if (look == Look.Mouse) return height * 0.75f;
        if (look != Look.Cap) return height;
        return MathF.Max(height, font.Atlas.MeasureLine(ControlNames.Of(binding, style), height * 0.5f) + height * 0.5f);
    }

    void DrawControl(UiDrawContext ctx, Font font, UiRect r, string binding, GamepadStyle style)
    {
        var (look, control) = LookOf(binding);
        float side = MathF.Min(r.Width, r.Height);
        var box = new UiRect(r.X + (r.Width - side) * 0.5f, r.Y + (r.Height - side) * 0.5f, side, side);
        var name = ControlNames.Of(binding, style);
        switch (look)
        {
            case Look.Face:
                ctx.Rect(box, Color, ctx.Textures.Shape("disc", p => p.Length() - 0.96f));
                if (style == GamepadStyle.PlayStation) DrawMark(ctx, box, control);
                else Label(ctx, font, box, name, style == GamepadStyle.Xbox ? XboxColor(control) : SymbolColor);
                break;

            case Look.DPad:
                ctx.Rect(box, Color, ctx.Textures.Shape("dpad", p => MathF.Min(Box(p, new(0.34f, 0.94f), 0.1f), Box(p, new(0.94f, 0.34f), 0.1f))));
                foreach (var d in Directions(control["dpad".Length..], all: control == "dpad")) Arrow(ctx, box, d, 0.62f, 0.3f);
                break;

            case Look.Stick:
                ctx.Rect(box, Color with { A = Color.A * 0.6f }, ctx.Textures.Shape("disc", p => p.Length() - 0.96f));
                bool left = control.StartsWith("left");
                var rest = control[(left ? "leftstick" : "rightstick").Length..];
                Shrunk(ctx, box, 0.56f, Color, "disc", p => p.Length() - 0.96f);
                Label(ctx, font, box, left ? "L" : "R", rest == "press" ? Lit : SymbolColor, 0.36f);
                foreach (var d in Directions(rest, all: false)) Arrow(ctx, box, d, 0.78f, 0.24f);
                break;

            case Look.Mouse:
                var body = new UiRect(r.X + (r.Width - side * 0.75f) * 0.5f, box.Y, side * 0.75f, side);
                var mouse = ctx.Textures.Shape("mouse", p => Box(p, new(0.94f, 0.95f), 0.7f));
                ctx.Rect(body, Color, mouse);
                if (control is "left" or "right")
                {
                    float u = control == "left" ? 0 : 0.53f;
                    ctx.Rect(new UiRect(body.X + body.Width * u, body.Y, body.Width * 0.47f, body.Height * 0.45f), Lit, mouse, new(u, 0), new(u + 0.47f, 0.45f));
                }
                else if (control is "middle" or "wheel" or "wheelup" or "wheeldown")
                {
                    ctx.Rect(new UiRect(body.X + body.Width * 0.4f, body.Y + body.Height * 0.14f, body.Width * 0.2f, body.Height * 0.3f), Lit);
                    if (control == "wheelup") Arrow(ctx, body, -Vector2.UnitY, -0.4f, 0.3f);
                    if (control == "wheeldown") Arrow(ctx, body, Vector2.UnitY, 0.4f, 0.3f);
                }
                else Label(ctx, font, body, control.StartsWith("button") ? control[6..] : "", SymbolColor, 0.4f);
                break;

            default:
                // The corners keep their shape while the cap stretches.
                var cap = ctx.Textures.Shape("cap", p => Box(p, new(0.97f, 0.97f), 0.4f));
                ctx.NineSlice(r, cap, 40, r.Height / 128f, Color);
                Label(ctx, font, r, name, SymbolColor);
                break;
        }
    }

    static Color XboxColor(string control) => control switch
    {
        "a" => Color.FromSrgb(110, 205, 90),
        "b" => Color.FromSrgb(235, 85, 75),
        "x" => Color.FromSrgb(85, 155, 240),
        _ => Color.FromSrgb(245, 200, 65),
    };

    static void DrawMark(UiDrawContext ctx, UiRect box, string control)
    {
        const float line = 0.09f;
        switch (control)
        {
            case "a":
                Shrunk(ctx, box, 1, Color.FromSrgb(130, 170, 240), "mark cross", p =>
                    MathF.Min(Segment(p, new(-0.36f, -0.36f), new(0.36f, 0.36f)), Segment(p, new(-0.36f, 0.36f), new(0.36f, -0.36f))) - line);
                break;
            case "b":
                Shrunk(ctx, box, 1, Color.FromSrgb(240, 110, 110), "mark circle", p => MathF.Abs(p.Length() - 0.42f) - line);
                break;
            case "x":
                Shrunk(ctx, box, 1, Color.FromSrgb(235, 150, 205), "mark square", p => MathF.Abs(Box(p, new(0.37f, 0.37f), 0.02f)) - line);
                break;
            default:
                Vector2 top = new(0, -0.5f), right = new(0.44f, 0.28f), left = new(-0.44f, 0.28f);
                Shrunk(ctx, box, 1, Color.FromSrgb(90, 205, 170), "mark triangle", p =>
                    MathF.Min(Segment(p, top, right), MathF.Min(Segment(p, right, left), Segment(p, left, top))) - line);
                break;
        }
    }

    static void Shrunk(UiDrawContext ctx, UiRect box, float scale, Color color, string shape, Func<Vector2, float> distance)
    {
        float w = box.Width * scale, h = box.Height * scale;
        ctx.Rect(new UiRect(box.X + (box.Width - w) * 0.5f, box.Y + (box.Height - h) * 0.5f, w, h), color, ctx.Textures.Shape(shape, distance));
    }

    static IEnumerable<Vector2> Directions(string name, bool all)
    {
        if (all || name is "up" or "y") yield return -Vector2.UnitY;
        if (all || name is "down" or "y") yield return Vector2.UnitY;
        if (all || name is "left" or "x") yield return -Vector2.UnitX;
        if (all || name is "right" or "x") yield return Vector2.UnitX;
    }

    /// <summary>A small triangle pointing along <paramref name="d"/>, <paramref name="at"/> of the way from the center to the edge.</summary>
    static void Arrow(UiDrawContext ctx, UiRect box, Vector2 d, float at, float size)
    {
        var center = (box.Min + box.Max) * 0.5f + d * MathF.Abs(at) * box.Height * 0.5f;
        float s = box.Height * size;
        var texture = ctx.Textures.Shape($"arrow {d.X:0} {d.Y:0}", p =>
        {
            float along = Vector2.Dot(p, d), across = MathF.Abs(p.X * d.Y - p.Y * d.X);
            return MathF.Max(-along - 0.5f, (across * 1.3f + along - 0.75f) * 0.61f);
        });
        ctx.Rect(new UiRect(center.X - s * 0.5f, center.Y - s * 0.5f, s, s), Lit, texture);
    }

    static void Label(UiDrawContext ctx, Font font, UiRect r, string text, Color color, float size = 0.5f)
    {
        if (text.Length == 0) return;
        float fontSize = r.Height * size;
        float width = font.Atlas.MeasureLine(text, fontSize);
        if (width > r.Width * 0.84f) fontSize *= r.Width * 0.84f / width;
        var layout = ctx.LayoutText(font, text, fontSize, float.PositiveInfinity, TextAlign.Left);
        var measured = layout.Size / ctx.Scale;
        ctx.Text(font, layout, new Vector2(r.X + (r.Width - measured.X) * 0.5f, r.Y + (r.Height - measured.Y) * 0.5f), fontSize, color);
    }

    // Signed distances, negative inside.
    static float Box(Vector2 p, Vector2 half, float radius)
    {
        var q = Vector2.Abs(p) - half + new Vector2(radius);
        return Vector2.Max(q, Vector2.Zero).Length() + MathF.Min(MathF.Max(q.X, q.Y), 0) - radius;
    }

    static float Segment(Vector2 p, Vector2 a, Vector2 b)
    {
        float t = Math.Clamp(Vector2.Dot(p - a, b - a) / (b - a).LengthSquared(), 0f, 1f);
        return Vector2.Distance(p, Vector2.Lerp(a, b, t));
    }
}
