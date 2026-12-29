namespace Ephir.Sandbox;

/// <summary>
/// Generates the sandbox's placeholder pixel art. <see cref="EnsureSprites"/> writes the PNGs into Assets/Sprites
/// the first time, after which they are ordinary assets you can repaint in any image editor.
/// </summary>
static class Procedural
{
    public static readonly (string Path, Func<(int W, int H, byte[] Rgba)> Make)[] Sprites =
    [
        ("Sprites/grass_a.png", () => Grass(1)),
        ("Sprites/grass_b.png", () => Grass(2)),
        ("Sprites/stone.png", Stone),
        ("Sprites/tree.png", Tree),
        ("Sprites/shadow.png", Shadow),
        ("Sprites/highlight.png", Highlight),
        ("Sprites/puff.png", Puff),
        ("Sprites/chips.png", Chips),
        ("Sprites/flame.png", Flame),
    ];

    public static void EnsureSprites()
    {
        foreach (var (path, make) in Sprites)
        {
            var full = Assets.Path(path);
            if (File.Exists(full)) continue;
            var (w, h, rgba) = make();
            Png.Write(full, w, h, rgba);
            Log.Info($"Generated {path}");
        }
    }

    static (int, int, byte[]) Make(int w, int h, Func<int, int, Random, (int r, int g, int b, int a)> pixel, int seed = 1)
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
        return (w, h, data);
    }

    static byte Clamp(int v) => (byte)Math.Clamp(v, 0, 255);

    static bool Edge(int x, int y, int size) => x == 0 || y == 0 || x == size - 1 || y == size - 1;

    static (int, int, byte[]) Grass(int seed) => Make(16, 16, (x, y, rng) =>
    {
        int n = rng.Next(-14, 15);
        bool blade = rng.NextDouble() < 0.08;
        int shade = Edge(x, y, 16) ? -18 : 0;
        return blade ? (70 + n, 125 + n, 55, 255) : (92 + n + shade, 158 + n + shade, 72 + n / 2 + shade, 255);
    }, seed);

    static (int, int, byte[]) Stone() => Make(16, 16, (x, y, rng) =>
    {
        int n = rng.Next(-12, 13);
        bool crack = (x + y * 3) % 11 == 0 && rng.NextDouble() < 0.6;
        int shade = Edge(x, y, 16) ? -22 : 0;
        int v = crack ? 105 : 150 + n + shade;
        return (v + 4, v, v - 8, 255);
    }, 7);

    static (int, int, byte[]) Tree() => Make(16, 24, (x, y, rng) =>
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

    static (int, int, byte[]) Shadow() => Make(16, 8, (x, y, _) =>
    {
        float dx = (x - 7.5f) / 8f, dy = (y - 3.5f) / 4f;
        float r = dx * dx + dy * dy;
        return r < 1f ? (0, 0, 0, (int)(110 * (1f - r * r))) : (0, 0, 0, 0);
    });

    /// <summary>A tile-sized frame for the hovered-tile highlight.</summary>
    static (int, int, byte[]) Highlight() => Make(16, 16, (x, y, _) =>
        Edge(x, y, 16) || x == 1 || y == 1 || x == 14 || y == 14 ? (255, 255, 255, 230) : (255, 255, 255, 70));

    // ---------------------------------------------------------------- particle sheets (one row of frames each)

    /// <summary>4 frames of a white cloud puff that swells and breaks up; tinted by the particle color.</summary>
    static (int, int, byte[]) Puff() => Make(64, 16, (x, y, rng) =>
    {
        int frame = x / 16;
        float fx = x % 16 - 7.5f, fy = y - 7.5f;
        float r = 4.5f + frame * 0.9f;
        // Three overlapping blobs make a lumpy cloud; later frames get holes.
        float d = MathF.Min(MathF.Sqrt(fx * fx + fy * fy) / r,
                  MathF.Min(MathF.Sqrt((fx + 2.5f) * (fx + 2.5f) + (fy - 1.5f) * (fy - 1.5f)) / (r * 0.7f),
                            MathF.Sqrt((fx - 2.5f) * (fx - 2.5f) + (fy - 2f) * (fy - 2f)) / (r * 0.65f)));
        if (d >= 1f || rng.NextDouble() < frame * 0.12) return (0, 0, 0, 0);
        int shade = fy > 1 ? -28 : 0; // darker underside
        return (255 + shade, 255 + shade, 255 + shade, (int)(255 * (1f - d * d)));
    }, 11);

    /// <summary>4 small stone chips, one per frame, for debris.</summary>
    static (int, int, byte[]) Chips() => Make(32, 8, (x, y, rng) =>
    {
        int frame = x / 8;
        int lx = x % 8, ly = y;
        bool inside = frame switch
        {
            0 => lx is >= 2 and <= 5 && ly is >= 2 and <= 5,
            1 => lx + ly is >= 4 and <= 9 && lx is >= 1 and <= 6 && ly is >= 2 and <= 6,
            2 => lx is >= 1 and <= 6 && ly is >= 3 and <= 5,
            _ => MathF.Abs(lx - 3.5f) + MathF.Abs(ly - 3.5f) <= 3f,
        };
        if (!inside) return (0, 0, 0, 0);
        int n = rng.Next(-12, 13);
        int light = lx + ly < 7 ? 20 : -10;
        int v = 140 + n + light;
        return (v + 4, v, v - 8, 255);
    }, 5);

    /// <summary>4 frames of a flame tongue that shrinks to an ember; white-hot core, tinted by the particle color.</summary>
    static (int, int, byte[]) Flame() => Make(64, 16, (x, y, rng) =>
    {
        int frame = x / 16;
        float fx = (x % 16 - 7.5f) / (6f - frame), fy = (y - 9f) / (7f - frame * 1.2f);
        // A teardrop: round at the bottom, pointed at the top.
        float width = fy < 0 ? 1f + fy * 0.85f : 1f;
        float d = MathF.Sqrt(fx * fx / MathF.Max(width * width, 0.01f) + fy * fy);
        if (d >= 1f) return (0, 0, 0, 0);
        int core = (int)(255 * (1f - d));
        return (255, 200 + core / 5, 120 + core / 2, (int)(255 * MathF.Min(1f, (1f - d) * 2.2f)));
    }, 13);
}
