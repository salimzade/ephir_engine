using Ephir.Scenes.Components;

namespace Ephir.Scenes.Rendering;

/// <summary>Draws the built-in particle images (<see cref="ParticleImage"/>) in code: white, with the shape in alpha.</summary>
static class ParticleImages
{
    public const int Size = 64;

    /// <summary>RGBA pixels, top row first.</summary>
    public static byte[] Make(ParticleImage image, int n)
    {
        var rgba = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            // -1..1 across, and 1 at the top to -1 at the bottom.
            float u = (x + 0.5f) / n * 2f - 1f, v = 1f - (y + 0.5f) / n * 2f;
            float a = image switch
            {
                ParticleImage.Flame => Flame(u, v),
                ParticleImage.Smoke => Smoke(u, v),
                ParticleImage.Spark => Spark(u, v),
                _ => Dot(u, v),
            };
            int i = (y * n + x) * 4;
            rgba[i] = rgba[i + 1] = rgba[i + 2] = 255;
            rgba[i + 3] = (byte)(Math.Clamp(a, 0f, 1f) * 255f + 0.5f);
        }
        return rgba;
    }

    static float Smoothstep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    static float Dot(float u, float v)
    {
        float d = MathF.Min(1f, MathF.Sqrt(u * u + v * v));
        return Smoothstep(1f, 0f, d);
    }

    /// <summary>Round at the bottom, pointed at the top, brightest low in the middle.</summary>
    static float Flame(float u, float v)
    {
        float t = (1f - v) * 0.5f; // 0 at the top, 1 at the bottom
        if (t <= 0f || t >= 1f) return 0f;
        // Widest about a third up from the bottom; a round bottom, a long thin tip.
        float width = 0.62f * MathF.Pow(MathF.Sin(MathF.PI * MathF.Pow(t, 2.1f)), 0.55f);
        if (width <= 1e-4f) return 0f;
        float across = MathF.Abs(u) / width;
        float edge = Smoothstep(1f, 0.35f, across);
        float core = Smoothstep(0.15f, 0.75f, t); // the tip is thinner, fainter
        return edge * (0.35f + 0.65f * core);
    }

    /// <summary>A soft ball with uneven, cloudy density.</summary>
    static float Smoke(float u, float v)
    {
        float d = MathF.Sqrt(u * u + v * v);
        float falloff = Smoothstep(1f, 0.15f, d);
        float cloud = 0.55f * Noise(u * 3f, v * 3f) + 0.3f * Noise(u * 6f + 7.1f, v * 6f + 3.3f) + 0.15f * Noise(u * 12f + 1.9f, v * 12f + 9.2f);
        return falloff * Smoothstep(0.15f, 0.85f, cloud) * 0.85f;
    }

    static float Spark(float u, float v)
    {
        float d2 = u * u + v * v;
        return MathF.Min(1f, MathF.Exp(-d2 * 60f) + 0.45f * MathF.Exp(-d2 * 9f));
    }

    /// <summary>Smooth value noise in 0..1.</summary>
    static float Noise(float x, float y)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y);
        float fx = x - xi, fy = y - yi;
        fx = fx * fx * (3 - 2 * fx);
        fy = fy * fy * (3 - 2 * fy);
        float a = Hash(xi, yi), b = Hash(xi + 1, yi), c = Hash(xi, yi + 1), d = Hash(xi + 1, yi + 1);
        return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
    }

    static float Hash(int x, int y)
    {
        uint h = (uint)(x * 374761393 + y * 668265263);
        h = (h ^ (h >> 13)) * 1274126177u;
        return ((h ^ (h >> 16)) & 0xffffff) / (float)0xffffff;
    }
}
