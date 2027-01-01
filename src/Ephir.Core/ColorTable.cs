using System.Globalization;
using System.Text;

namespace Ephir;

/// <summary>
/// A table of colors (LUT): for each shade of red, green and blue that goes in, the one that comes out. As an image whose
/// slices of blue lie side by side: red goes right inside a slice, green down.
/// </summary>
public sealed class ColorTable
{
    /// <summary>Shades per color. The image is <c>Size * Size</c> × <c>Size</c> pixels.</summary>
    public required int Size { get; init; }
    /// <summary>RGBA, 8 bits each.</summary>
    public required byte[] Pixels { get; init; }

    /// <summary>The biggest table whose image every GPU takes.</summary>
    const int MaxSize = 90;

    /// <summary>Reads a .cube file (Adobe's, 3D) or an image with the slices side by side.</summary>
    /// <exception cref="FormatException">It isn't a table of colors; the message says why.</exception>
    public static ColorTable Parse(byte[] file, string path)
    {
        if (path.EndsWith(".cube", StringComparison.OrdinalIgnoreCase)) return ParseCube(Encoding.UTF8.GetString(file));
        var image = TextureImporter.Import(file, TextureImportSettings.Default, canCompress: false);
        if (image.Height < 2 || image.Width != image.Height * image.Height)
            throw new FormatException($"a table of colors is as wide as its height times its height, such as 256×16 or 1024×32, not {image.Width}×{image.Height}");
        if (image.Height > MaxSize) throw new FormatException($"it has {image.Height} shades per color; at most {MaxSize} work");
        return new ColorTable { Size = image.Height, Pixels = image.Levels[0] };
    }

    static ColorTable ParseCube(string text)
    {
        int size = 0, count = 0, number = 0;
        byte[] pixels = [];
        foreach (var raw in text.Split('\n'))
        {
            number++;
            var line = raw.Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (char.IsLetter(line[0]))
            {
                switch (words[0])
                {
                    case "LUT_3D_SIZE":
                        if (words.Length != 2 || !int.TryParse(words[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out size) || size is < 2 or > MaxSize)
                            throw new FormatException($"line {number}: its size must be 2 to {MaxSize}");
                        pixels = new byte[size * size * size * 4];
                        break;
                    case "LUT_1D_SIZE": throw new FormatException("it is a 1D table; only 3D ones work");
                    case "DOMAIN_MIN" when !Numbers(words.AsSpan(1), number).SequenceEqual([0f, 0f, 0f]):
                    case "DOMAIN_MAX" when !Numbers(words.AsSpan(1), number).SequenceEqual([1f, 1f, 1f]):
                        throw new FormatException("it is for colors outside of 0 to 1, which don't work");
                }
                continue;
            }
            if (size == 0) throw new FormatException($"line {number}: colors before LUT_3D_SIZE");
            if (count == size * size * size) throw new FormatException($"line {number}: more colors than {size}×{size}×{size}");
            var color = Numbers(words, number);
            int r = count % size, g = count / size % size, b = count / (size * size), at = (g * size * size + b * size + r) * 4;
            for (int c = 0; c < 3; c++) pixels[at + c] = (byte)MathF.Round(Math.Clamp(color[c], 0, 1) * 255);
            pixels[at + 3] = 255;
            count++;
        }
        if (size == 0) throw new FormatException("LUT_3D_SIZE is missing");
        if (count < size * size * size) throw new FormatException($"it has {count} colors instead of {size * size * size}");
        return new ColorTable { Size = size, Pixels = pixels };
    }

    static float[] Numbers(ReadOnlySpan<string> words, int line)
    {
        var result = new float[3];
        if (words.Length != 3) throw new FormatException($"line {line}: three numbers expected");
        for (int i = 0; i < 3; i++)
            if (!float.TryParse(words[i], NumberStyles.Float, CultureInfo.InvariantCulture, out result[i]) || !float.IsFinite(result[i]))
                throw new FormatException($"line {line}: \"{words[i]}\" isn't a number");
        return result;
    }
}
