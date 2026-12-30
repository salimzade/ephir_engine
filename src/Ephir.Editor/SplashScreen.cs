using System.Numerics;
using Ephir.Editor.ImGuiBackend;
using Ephir.Editor.Ui;
using Ephir.Graphics;
using Ephir.Platform;
using ImGuiNET;

namespace Ephir.Editor;

/// <summary>What the small window shows while the editor starts: the logo, the step being done and a progress line.</summary>
sealed class SplashScreen : IDisposable
{
    const float Width = 600, Height = 400;

    static readonly Vector4 Violet = Theme.Hex(0xb49ae8), Track = Theme.Hex(0x1d1a26);

    readonly ImGuiRenderer _renderer;
    readonly Texture2D _logo;
    string _step = "";
    float _progress, _stepTime;

    public SplashScreen(GraphicsDevice graphics, ImGuiRenderer renderer)
    {
        _renderer = renderer;
        // Drawn on the canvas color, so its edges don't show.
        using var stream = typeof(SplashScreen).Assembly.GetManifestResourceStream("images/splash.png")!;
        _logo = Texture2D.FromImage(graphics, stream, TextureFilter.Linear, "splash");
    }

    public static (int Width, int Height) SizeFor(float scale) => ((int)MathF.Round(Width * scale), (int)MathF.Round(Height * scale));

    /// <summary>The largest place for a picture inside a box that keeps its proportions, in the middle.</summary>
    internal static (Vector2 Min, Vector2 Max) Fit(Vector2 picture, Vector2 min, Vector2 max)
    {
        var size = picture * MathF.Min((max.X - min.X) / picture.X, (max.Y - min.Y) / picture.Y);
        var at = (min + max - size) / 2;
        return (at, at + size);
    }

    /// <param name="progress">How much is done as the step begins, 0..1. A long step creeps on from there.</param>
    public void Draw(Frame frame, EphirWindow window, string step, float progress, float dt)
    {
        if (step != _step) (_step, _stepTime) = (step, 0);
        _stepTime += dt;
        float target = progress + (1 - progress) * 0.9f * (1 - MathF.Exp(-_stepTime / 1.5f));
        _progress = dt == 0 ? progress : MathF.Max(_progress, target);

        var (w, h) = window.Size;
        var (fw, fh) = window.FramebufferSize;
        var size = new Vector2(w, h);
        var io = ImGui.GetIO();
        io.DisplaySize = size;
        io.DisplayFramebufferScale = w > 0 && h > 0 ? new Vector2((float)fw / w, (float)fh / h) : Vector2.One;
        io.DeltaTime = MathF.Max(dt, 1e-4f);

        ImGui.NewFrame();
        var dl = ImGui.GetForegroundDrawList();
        // Sizes follow the window, whatever the window manager made of it.
        float unit = MathF.Min(w / Width, h / Height), margin = 28 * unit;
        var (min, max) = Fit(new Vector2(_logo.Width, _logo.Height), new Vector2(margin, 22 * unit), new Vector2(w - margin, h - 76 * unit));
        dl.AddImage(_renderer.GetTextureId(_logo), min, max);

        float line = h - margin, thickness = MathF.Max(2, 2 * unit);
        dl.AddText(Theme.Small, Theme.Small.FontSize, new Vector2(margin, line - 12 * unit - Theme.Small.FontSize), Theme.U32(Theme.TextMuted), step + "…");
        dl.AddRectFilled(new(margin, line), new(w - margin, line + thickness), Theme.U32(Track), thickness);
        dl.AddRectFilled(new(margin, line), new(margin + (w - margin * 2) * _progress, line + thickness), Theme.U32(Violet), thickness);
        dl.AddRect(Vector2.Zero, size, Theme.U32(Theme.InputBorder));
        ImGui.Render();

        using var pass = frame.BeginPass(Color.FromSrgb(0x07, 0x07, 0x08));
        _renderer.Render(pass, ImGui.GetDrawData(), fw, fh);
    }

    public void Dispose()
    {
        _renderer.Unregister(_logo);
        _logo.Dispose();
    }
}
