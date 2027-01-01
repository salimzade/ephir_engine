using StbImageSharp;

namespace Ephir;

/// <summary>An image whose pixels are light without an upper end (a .hdr file), with its smaller copies, ready for the GPU.</summary>
public sealed class HdrImage
{
    public const string Extension = ".hdr";

    public required int Width { get; init; }
    public required int Height { get; init; }
    /// <summary>RGBA, linear, biggest first. Each level has half the size of the one before, down to 1×1.</summary>
    public required Half[][] Levels { get; init; }

    /// <summary>The brightest that a pixel can be: a sun in the picture is far brighter, but the GPU's numbers end here.</summary>
    const float Brightest = 60000;

    /// <summary>Reads a Radiance file (.hdr).</summary>
    /// <param name="maxSize">It is halved until its longest side has at most this many pixels.</param>
    public static HdrImage Parse(byte[] file, int maxSize)
    {
        using var stream = new MemoryStream(file);
        var image = ImageResultFloat.FromStream(stream, ColorComponents.RedGreenBlue);
        return FromPixels(image.Width, image.Height, image.Data, maxSize);
    }

    /// <param name="rgb">Linear, top row first.</param>
    public static HdrImage FromPixels(int width, int height, float[] rgb, int maxSize)
    {
        for (int i = 0; i < rgb.Length; i++) rgb[i] = rgb[i] >= 0 ? MathF.Min(rgb[i], Brightest) : 0; // also what is no number
        while (Math.Max(width, height) > Math.Max(maxSize, 1)) (rgb, width, height) = Halve(rgb, width, height);
        var (fullWidth, fullHeight) = (width, height);
        var levels = new List<Half[]>();
        while (true)
        {
            var level = new Half[width * height * 4];
            int w = width;
            var pixels = rgb;
            Parallel.For(0, height, y =>
            {
                for (int x = 0; x < w; x++)
                {
                    int from = (y * w + x) * 3, to = (y * w + x) * 4;
                    for (int c = 0; c < 3; c++) level[to + c] = (Half)pixels[from + c];
                    level[to + 3] = Half.One;
                }
            });
            levels.Add(level);
            if (width == 1 && height == 1) break;
            (rgb, width, height) = Halve(rgb, width, height);
        }
        return new HdrImage { Width = fullWidth, Height = fullHeight, Levels = [.. levels] };
    }

    static (float[] Rgb, int Width, int Height) Halve(float[] rgb, int width, int height)
    {
        int w = Math.Max(width / 2, 1), h = Math.Max(height / 2, 1);
        var result = new float[w * h * 3];
        Parallel.For(0, h, y =>
        {
            int y0 = Math.Min(y * 2, height - 1), y1 = Math.Min(y * 2 + 1, height - 1);
            for (int x = 0; x < w; x++)
            {
                int x0 = Math.Min(x * 2, width - 1), x1 = Math.Min(x * 2 + 1, width - 1);
                for (int c = 0; c < 3; c++)
                    result[(y * w + x) * 3 + c] = 0.25f * (rgb[(y0 * width + x0) * 3 + c] + rgb[(y0 * width + x1) * 3 + c] + rgb[(y1 * width + x0) * 3 + c] + rgb[(y1 * width + x1) * 3 + c]);
            }
        });
        return (result, w, h);
    }
}
