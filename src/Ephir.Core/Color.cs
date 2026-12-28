namespace Ephir;

/// <summary>Linear RGBA color with float components in the 0..1 range.</summary>
public readonly record struct Color(float R, float G, float B, float A = 1f)
{
    public static readonly Color Black = new(0, 0, 0);
    public static readonly Color White = new(1, 1, 1);
    public static readonly Color Transparent = new(0, 0, 0, 0);
    public static readonly Color CornflowerBlue = FromSrgb(100, 149, 237);
    public static readonly Color EphirNight = FromSrgb(18, 20, 32);

    /// <summary>Builds a linear color from 0..255 sRGB bytes (what color pickers show).</summary>
    public static Color FromSrgb(byte r, byte g, byte b, byte a = 255) =>
        new(ToLinear(r / 255f), ToLinear(g / 255f), ToLinear(b / 255f), a / 255f);

    static float ToLinear(float c) =>
        c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
}
