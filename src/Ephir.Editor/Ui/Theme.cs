using System.Numerics;
using System.Runtime.InteropServices;
using ImGuiNET;

namespace Ephir.Editor.Ui;

/// <summary>Editor palette, typography and ImGui style: near-black surfaces, soft borders, one accent color.</summary>
static class Theme
{
    // Surfaces
    public static readonly Vector4 Chrome = Hex(0x111114);        // dialog side menu
    public static readonly Vector4 Canvas = Hex(0x070708);        // window background, cards
    public static readonly Vector4 Surface = Hex(0x111114);       // tool panels
    public static readonly Vector4 Raised = Hex(0x1c1c1f);        // buttons, inputs
    public static readonly Vector4 Hover = Hex(0x1a1a1d);
    public static readonly Vector4 Selected = Hex(0x262629);      // selected nav item
    public static readonly Vector4 Pill = Hex(0x24252a);
    public static readonly Vector4 SegmentTrack = Hex(0x111115);
    public static readonly Vector4 SegmentActive = Hex(0x24252a);
    public static readonly Vector4 SwitchOff = Hex(0x19191a);
    public static readonly Vector4 ToastBg = Hex(0x141417);

    // Lines
    public static readonly Vector4 Border = Hex(0x1f1f22);
    public static readonly Vector4 BorderSubtle = Hex(0x161617);
    public static readonly Vector4 InputBorder = Hex(0x29292c);
    public static readonly Vector4 SegmentBorder = Hex(0x3c3d41); // around the chosen segment
    public static readonly Vector4 ToastBorder = Hex(0x29292c);

    // Text
    public static readonly Vector4 Text = Hex(0xffffff);
    public static readonly Vector4 TextSecondary = Hex(0xbcbdc6);
    public static readonly Vector4 TextMuted = Hex(0x87888f);

    public static readonly Vector4 Placeholder = Hex(0x636470);

    // Status
    public static readonly Vector4 Danger = Hex(0xe5484d);
    public static readonly Vector4 Warning = Hex(0xf0a63a);
    public static readonly Vector4 Success = Hex(0x3fb950);

    public static readonly (string Name, Vector4 Color)[] Accents =
    [
        ("Blue", Hex(0x2f71e3)), ("Violet", Hex(0x7c5cff)), ("Teal", Hex(0x16a39c)), ("Amber", Hex(0xe08c2b)),
    ];

    public static Vector4 Accent { get; private set; } = Accents[0].Color;
    /// <summary>Accent tinted onto the canvas: selected cards.</summary>
    public static Vector4 AccentTint => Mix(Canvas, Accent, 0.1f);
    public static float Density { get; private set; } = 1f;
    public static float Scale { get; private set; } = 1f;

    public static ImFontPtr Regular, Medium, Title, Small, SmallMedium, Display;

    public static Vector4 Hex(uint rgb, float alpha = 1f) =>
        new(((rgb >> 16) & 0xff) / 255f, ((rgb >> 8) & 0xff) / 255f, (rgb & 0xff) / 255f, alpha);

    public static Vector4 Mix(Vector4 a, Vector4 b, float t) => Vector4.Lerp(a, b, t) with { W = 1 };
    public static uint U32(Vector4 c) => ImGui.ColorConvertFloat4ToU32(c);
    /// <summary>A size scaled by the UI scale.</summary>
    public static float S(float v) => v * Scale;
    /// <summary>A size scaled by the UI scale and the density setting.</summary>
    public static float D(float v) => v * Scale * Density;

    // Latin + punctuation the UI uses (… × → · ⌘ ▶). Pinned for the lifetime of the process.
    static readonly ushort[] GlyphRanges = [0x0020, 0x00FF, 0x2013, 0x2026, 0x2190, 0x2193, 0x2212, 0x2212, 0x2318, 0x2318, 0x25B6, 0x25B6, 0];
    static readonly GCHandle GlyphHandle = GCHandle.Alloc(GlyphRanges, GCHandleType.Pinned);

    /// <summary>(Re)builds the font set. Call outside of an ImGui frame, then rebuild the atlas texture.</summary>
    public static void LoadFonts(float scale)
    {
        Scale = scale;
        var io = ImGui.GetIO();
        io.Fonts.Clear();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string? Find(params string[] names) => names
            .SelectMany(n => new[]
            {
                Path.Combine(home, ".local/share/fonts", n),
                Path.Combine(home, ".fonts", n),
                Path.Combine("/usr/share/fonts/truetype/google-sans", n),
                Path.Combine("/usr/share/fonts/truetype/noto", n),
                Path.Combine("/usr/share/fonts/truetype/dejavu", n),
                Path.Combine("/Library/Fonts", n),
                Path.Combine(@"C:\Windows\Fonts", n),
            })
            .FirstOrDefault(File.Exists);

        var regular = Find("GoogleSans-Regular.ttf", "Inter-Regular.ttf", "NotoSans-Regular.ttf", "segoeui.ttf", "DejaVuSans.ttf");
        var medium = Find("GoogleSans-Medium.ttf", "Inter-Medium.ttf", "NotoSans-Medium.ttf", "seguisb.ttf", "DejaVuSans.ttf") ?? regular;
        var semibold = Find("GoogleSans-SemiBold.ttf", "Inter-SemiBold.ttf", "NotoSans-SemiBold.ttf", "seguisb.ttf", "DejaVuSans-Bold.ttf") ?? medium;

        var cfg = new ImFontConfigPtr(IntPtr.Zero);
        ImFontPtr Add(string? file, float size) => file is null
            ? io.Fonts.AddFontDefault()
            : io.Fonts.AddFontFromFileTTF(file, MathF.Round(size * scale), cfg, GlyphHandle.AddrOfPinnedObject());

        Regular = Add(regular, 15f); // the first font added is ImGui's default
        Medium = Add(medium, 15f);
        Small = Add(regular, 13f);
        SmallMedium = Add(medium, 13f);
        Title = Add(semibold, 22f);
        Display = Add(semibold, 32f);
    }

    public static void Apply(EditorSettings settings)
    {
        Accent = Accents[Math.Clamp(settings.Accent, 0, Accents.Length - 1)].Color;
        Density = settings.Compact ? 0.8f : 1f;

        var style = ImGui.GetStyle();
        style.WindowPadding = new Vector2(D(16), D(14));
        style.FramePadding = new Vector2(D(10), D(6));
        style.ItemSpacing = new Vector2(D(8), D(8));
        style.ItemInnerSpacing = new Vector2(D(8), D(6));
        style.CellPadding = new Vector2(D(8), D(6));
        style.IndentSpacing = S(16);
        style.ScrollbarSize = S(10);
        style.GrabMinSize = S(18);
        style.WindowRounding = S(12);
        style.ChildRounding = S(10);
        style.FrameRounding = S(100); // fully round; ImGui limits it to half the height
        style.PopupRounding = S(12);
        style.ScrollbarRounding = S(8);
        style.GrabRounding = S(100);
        style.TabRounding = S(8);
        style.WindowBorderSize = 1;
        style.ChildBorderSize = 1;
        style.PopupBorderSize = 1;
        style.FrameBorderSize = 1;
        style.SeparatorTextBorderSize = 1;
        style.SeparatorTextPadding = new Vector2(0, D(4));
        style.WindowMenuButtonPosition = ImGuiDir.None;

        var c = style.Colors;
        void Set(ImGuiCol col, Vector4 v) => c[(int)col] = v;
        Set(ImGuiCol.Text, Text);
        Set(ImGuiCol.TextDisabled, Placeholder);
        Set(ImGuiCol.WindowBg, Canvas);
        Set(ImGuiCol.ChildBg, Vector4.Zero);
        Set(ImGuiCol.PopupBg, ToastBg);
        Set(ImGuiCol.Border, InputBorder);
        Set(ImGuiCol.BorderShadow, Vector4.Zero);
        Set(ImGuiCol.FrameBg, Raised);
        Set(ImGuiCol.FrameBgHovered, Mix(Raised, Text, 0.03f));
        Set(ImGuiCol.FrameBgActive, Pill);
        Set(ImGuiCol.TitleBg, Chrome);
        Set(ImGuiCol.TitleBgActive, Chrome);
        Set(ImGuiCol.TitleBgCollapsed, Chrome);
        Set(ImGuiCol.MenuBarBg, Chrome);
        Set(ImGuiCol.ScrollbarBg, Vector4.Zero);
        Set(ImGuiCol.ScrollbarGrab, Hex(0x29292c));
        Set(ImGuiCol.ScrollbarGrabHovered, Hex(0x353536));
        Set(ImGuiCol.ScrollbarGrabActive, Hex(0x44444a));
        Set(ImGuiCol.CheckMark, Accent);
        Set(ImGuiCol.SliderGrab, SegmentBorder); // quiet, so the number over it stays readable
        Set(ImGuiCol.SliderGrabActive, Accent);
        Set(ImGuiCol.Button, Raised);
        Set(ImGuiCol.ButtonHovered, Pill);
        Set(ImGuiCol.ButtonActive, Selected);
        Set(ImGuiCol.Header, Selected);
        Set(ImGuiCol.HeaderHovered, Hover);
        Set(ImGuiCol.HeaderActive, Selected);
        Set(ImGuiCol.Separator, BorderSubtle);
        Set(ImGuiCol.SeparatorHovered, Accent);
        Set(ImGuiCol.SeparatorActive, Accent);
        Set(ImGuiCol.ResizeGrip, Vector4.Zero);
        Set(ImGuiCol.ResizeGripHovered, Accent with { W = 0.5f });
        Set(ImGuiCol.ResizeGripActive, Accent);
        Set(ImGuiCol.PlotLines, Accent);
        Set(ImGuiCol.PlotLinesHovered, Mix(Accent, Text, 0.3f));
        Set(ImGuiCol.PlotHistogram, Accent);
        Set(ImGuiCol.TableHeaderBg, Chrome);
        Set(ImGuiCol.TableBorderStrong, Border);
        Set(ImGuiCol.TableBorderLight, BorderSubtle);
        Set(ImGuiCol.TextSelectedBg, Accent with { W = 0.35f });
        Set(ImGuiCol.NavCursor, Accent);
        Set(ImGuiCol.ModalWindowDimBg, new Vector4(0, 0, 0, 0.6f));
    }
}
