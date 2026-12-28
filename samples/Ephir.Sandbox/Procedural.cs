using Ephir.Graphics;

namespace Ephir.Sandbox;

/// <summary>Generates the sandbox's placeholder pixel art in code, so the demo needs no art files.</summary>
static class Procedural
{
    public static Texture2D Make(GraphicsDevice device, int w, int h, string name, Func<int, int, Random, (int r, int g, int b, int a)> pixel, int seed = 1)
    {
        var rng = new Random(seed);
        var data = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var (r, g, b, a) = pixel(x, y, rng);
            int i = (y * w + x) * 4;
            data[i] = Clamp(r); data[i + 1] = Clamp(g); data[i + 2] = Clamp(b); data[i + 3] = Clamp(a);
        }
        return Texture2D.FromPixels(device, w, h, data, TextureFilter.Nearest, name: name);
    }

    static byte Clamp(int v) => (byte)Math.Clamp(v, 0, 255);

    static bool Edge(int x, int y, int size) => x == 0 || y == 0 || x == size - 1 || y == size - 1;

    public static Texture2D Grass(GraphicsDevice d, int seed) => Make(d, 16, 16, $"grass{seed}", (x, y, rng) =>
    {
        int n = rng.Next(-14, 15);
        bool blade = rng.NextDouble() < 0.08;
        int shade = Edge(x, y, 16) ? -18 : 0;
        return blade ? (70 + n, 125 + n, 55, 255) : (92 + n + shade, 158 + n + shade, 72 + n / 2 + shade, 255);
    }, seed);

    public static Texture2D Stone(GraphicsDevice d) => Make(d, 16, 16, "stone", (x, y, rng) =>
    {
        int n = rng.Next(-12, 13);
        bool crack = (x + y * 3) % 11 == 0 && rng.NextDouble() < 0.6;
        int shade = Edge(x, y, 16) ? -22 : 0;
        int v = crack ? 105 : 150 + n + shade;
        return (v + 4, v, v - 8, 255);
    }, 7);

    public static Texture2D Tree(GraphicsDevice d) => Make(d, 16, 24, "tree", (x, y, rng) =>
    {
        float dx = x - 7.5f, dy = y - 7.5f;
        if (dx * dx + dy * dy < 52)
        {
            int n = rng.Next(-16, 17);
            int light = dx + dy < -2 ? 22 : 0; // lit from top-left
            return (40 + n + light, 112 + n + light, 48 + n / 2, 255);
        }
        if (y >= 13 && x is >= 6 and <= 9) return (98 + rng.Next(-8, 9), 64, 38, 255);
        return (0, 0, 0, 0);
    }, 3);

    public static Texture2D Shadow(GraphicsDevice d) => Make(d, 16, 8, "shadow", (x, y, _) =>
    {
        float dx = (x - 7.5f) / 8f, dy = (y - 3.5f) / 4f;
        float r = dx * dx + dy * dy;
        return r < 1f ? (0, 0, 0, (int)(110 * (1f - r * r))) : (0, 0, 0, 0);
    });
}
