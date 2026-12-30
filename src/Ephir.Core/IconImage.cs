namespace Ephir;

/// <summary>Makes the sizes an icon needs from one picture.</summary>
public static class IconImage
{
    /// <summary>
    /// The picture centered in a transparent <paramref name="size"/> × <paramref name="size"/> square (RGBA).
    /// Smaller sizes average the pixels; larger ones repeat them, so pixel art stays sharp.
    /// </summary>
    public static byte[] Square(int width, int height, ReadOnlySpan<byte> rgba, int size)
    {
        if (width <= 0 || height <= 0 || rgba.Length != width * height * 4) throw new ArgumentException("Expected width × height × 4 bytes.", nameof(rgba));
        var result = new byte[size * size * 4];
        int side = Math.Max(width, height);
        int left = (side - width) / 2, top = (side - height) / 2;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                // The source pixels this one covers: at least one.
                int x0 = (int)((long)x * side / size), x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * side / size));
                int y0 = (int)((long)y * side / size), y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * side / size));
                long r = 0, g = 0, b = 0, a = 0;
                for (int sy = y0; sy < y1; sy++)
                    for (int sx = x0; sx < x1; sx++)
                    {
                        int px = sx - left, py = sy - top;
                        if (px < 0 || py < 0 || px >= width || py >= height) continue;
                        int i = (py * width + px) * 4;
                        int alpha = rgba[i + 3];
                        r += rgba[i] * alpha; // weighted, or see-through pixels would darken the edges
                        g += rgba[i + 1] * alpha;
                        b += rgba[i + 2] * alpha;
                        a += alpha;
                    }
                if (a == 0) continue;
                int o = (y * size + x) * 4;
                result[o] = (byte)(r / a);
                result[o + 1] = (byte)(g / a);
                result[o + 2] = (byte)(b / a);
                result[o + 3] = (byte)(a / ((long)(x1 - x0) * (y1 - y0)));
            }
        return result;
    }
}
