using System.Text.Json.Nodes;
using StbImageSharp;

namespace Ephir;

/// <summary>How a texture is imported. Kept in the <c>"texture"</c> part of the asset's meta file.</summary>
public sealed record TextureImportSettings
{
    /// <summary>Smooth (linear) filtering; off gives crisp pixels, the right choice for pixel art.</summary>
    public bool Smooth { get; init; }

    /// <summary>Smaller copies for far away or zoomed-out views: less shimmer, a third more memory.</summary>
    public bool Mipmaps { get; init; }

    /// <summary>The longest side is scaled down to this many pixels. 0: the image's own size.</summary>
    public int MaxSize { get; init; }

    /// <summary>Block compression (BC1 or BC3): a quarter to an eighth of the memory, slight loss of quality.</summary>
    public bool Compress { get; init; }

    /// <summary>The image repeats outside 0..1 instead of stretching its edge.</summary>
    public bool Repeat { get; init; }

    /// <summary>
    /// The pixels are numbers (normals, roughness), not colors: smaller copies are plain averages, and nothing is compressed.
    /// Not a setting of the file, but of what uses it.
    /// </summary>
    public bool Linear { get; init; }

    public static readonly TextureImportSettings Default = new();

    public static readonly int[] Sizes = [0, 32, 64, 128, 256, 512, 1024, 2048, 4096, 8192];

    /// <summary>The settings in an asset's meta file (defaults when it has none).</summary>
    public static TextureImportSettings For(string assetPath) => FromJson(AssetDatabase.ReadMeta(assetPath)["texture"]);

    public static TextureImportSettings FromJson(JsonNode? node)
    {
        if (node is not JsonObject o) return Default;
        return new TextureImportSettings
        {
            Smooth = string.Equals(o["filter"]?.GetValue<string>(), "linear", StringComparison.OrdinalIgnoreCase),
            Mipmaps = o["mipmaps"]?.GetValue<bool>() ?? false,
            MaxSize = Math.Max(0, o["maxSize"]?.GetValue<int>() ?? 0),
            Compress = string.Equals(o["compression"]?.GetValue<string>(), "bc", StringComparison.OrdinalIgnoreCase),
            Repeat = string.Equals(o["wrap"]?.GetValue<string>(), "repeat", StringComparison.OrdinalIgnoreCase),
        };
    }

    public JsonObject ToJson() => new()
    {
        ["filter"] = Smooth ? "linear" : "nearest",
        ["mipmaps"] = Mipmaps,
        ["maxSize"] = MaxSize,
        ["compression"] = Compress ? "bc" : "none",
        ["wrap"] = Repeat ? "repeat" : "clamp",
    };

    /// <summary>Writes the settings into the asset's meta file (other parts of it are kept).</summary>
    public void Save(string assetPath)
    {
        var meta = AssetDatabase.ReadMeta(assetPath);
        meta["texture"] = ToJson();
        AssetDatabase.WriteMeta(assetPath, meta);
    }

    /// <summary>What changes the imported pixels (filtering and wrapping only change the sampler).</summary>
    internal string PixelKey => $"m{(Mipmaps ? 1 : 0)}s{MaxSize}c{(Compress ? 1 : 0)}{(Linear ? "l" : "")}";
}

public enum TexturePixelFormat
{
    Rgba8,
    /// <summary>BC1: 4×4 blocks of 8 bytes, opaque (or cut-out) RGB.</summary>
    Bc1,
    /// <summary>BC3: 4×4 blocks of 16 bytes, RGB plus smooth alpha.</summary>
    Bc3,
}

/// <summary>A texture ready for the GPU: its mip levels, biggest first, in one pixel format.</summary>
public sealed class ImportedTexture
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required TexturePixelFormat Format { get; init; }
    public required byte[][] Levels { get; init; }

    public int LevelWidth(int level) => Math.Max(1, Width >> level);
    public int LevelHeight(int level) => Math.Max(1, Height >> level);

    /// <summary>Bytes on the GPU.</summary>
    public long Bytes => Levels.Sum(l => (long)l.Length);

    public bool IsCompressed => Format != TexturePixelFormat.Rgba8;

    const int Magic = 0x58455445; // "ETEX"
    const int Version = 1;

    public void Write(Stream stream, string key)
    {
        using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write(Magic);
        w.Write(Version);
        w.Write(key);
        w.Write(Width);
        w.Write(Height);
        w.Write((int)Format);
        w.Write(Levels.Length);
        foreach (var level in Levels)
        {
            w.Write(level.Length);
            w.Write(level);
        }
    }

    /// <summary>Reads a texture written with <see cref="Write"/>; null when it isn't one or was made from something else (<paramref name="key"/>).</summary>
    public static ImportedTexture? Read(Stream stream, string? key)
    {
        try
        {
            using var r = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            if (r.ReadInt32() != Magic || r.ReadInt32() != Version) return null;
            var stored = r.ReadString();
            if (key is not null && stored != key) return null;
            int width = r.ReadInt32(), height = r.ReadInt32();
            var format = (TexturePixelFormat)r.ReadInt32();
            int count = r.ReadInt32();
            if (width <= 0 || height <= 0 || count is <= 0 or > 16) return null;
            var levels = new byte[count][];
            for (int i = 0; i < count; i++) levels[i] = r.ReadBytes(r.ReadInt32());
            return new ImportedTexture { Width = width, Height = height, Format = format, Levels = levels };
        }
        catch (EndOfStreamException) { return null; }
    }
}

/// <summary>
/// Turns image files into <see cref="ImportedTexture"/>s with their <see cref="TextureImportSettings"/>: scaled down,
/// with mipmaps, block-compressed. Results are cached in the project's <c>.ephir/cache</c> folder and made again when the
/// image or its settings change; a built game finds them in its pack.
/// </summary>
public static class TextureImporter
{
    const int ImporterVersion = 2;

    /// <summary>Imports an image file's bytes (PNG, JPG, BMP, TGA, GIF).</summary>
    /// <param name="canCompress">The GPU reads BC formats; without it compression is skipped.</param>
    public static ImportedTexture Import(byte[] file, TextureImportSettings settings, bool canCompress = true)
    {
        var image = ImageResult.FromMemory(file, ColorComponents.RedGreenBlueAlpha);
        return Import(image.Width, image.Height, image.Data, settings, canCompress);
    }

    public static ImportedTexture Import(int width, int height, byte[] rgba, TextureImportSettings settings, bool canCompress = true)
    {
        if (settings.MaxSize > 0 && Math.Max(width, height) > settings.MaxSize)
        {
            float scale = (float)settings.MaxSize / Math.Max(width, height);
            int w = Math.Max(1, (int)MathF.Round(width * scale)), h = Math.Max(1, (int)MathF.Round(height * scale));
            rgba = Scale(rgba, width, height, w, h);
            (width, height) = (w, h);
        }
        byte[] Scale(byte[] from, int oldW, int oldH, int w, int h) =>
            settings.Linear ? ResampleNumbers(from, oldW, oldH, w, h) : Resample(from, oldW, oldH, w, h);

        // The GPU wants whole 4×4 blocks for the biggest level.
        var format = TexturePixelFormat.Rgba8;
        if (settings.Compress && !settings.Linear && canCompress && width % 4 == 0 && height % 4 == 0)
            format = IsOpaque(rgba) ? TexturePixelFormat.Bc1 : TexturePixelFormat.Bc3;

        // Each level is made from the one before it, which isn't needed any more once it is compressed.
        var levels = new List<byte[]>();
        for (int w = width, h = height; ;)
        {
            levels.Add(format == TexturePixelFormat.Rgba8 ? rgba : BlockCompression.Encode(rgba, w, h, format == TexturePixelFormat.Bc3));
            if (!settings.Mipmaps || w == 1 && h == 1) break;
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            rgba = Scale(rgba, w, h, nw, nh);
            (w, h) = (nw, nh);
        }
        return new ImportedTexture { Width = width, Height = height, Format = format, Levels = [.. levels] };
    }

    static bool IsOpaque(byte[] rgba)
    {
        for (int i = 3; i < rgba.Length; i += 4)
            if (rgba[i] != 255) return false;
        return true;
    }

    /// <summary>Whether compression can be used for an image of this size (whole 4×4 blocks).</summary>
    public static bool CanCompress(int width, int height, TextureImportSettings settings)
    {
        if (settings.MaxSize > 0 && Math.Max(width, height) > settings.MaxSize)
        {
            float scale = (float)settings.MaxSize / Math.Max(width, height);
            (width, height) = (Math.Max(1, (int)MathF.Round(width * scale)), Math.Max(1, (int)MathF.Round(height * scale)));
        }
        return width % 4 == 0 && height % 4 == 0;
    }

    /// <summary>Default settings need no work: the image is used as it is.</summary>
    public static bool NeedsImport(TextureImportSettings settings) => settings.Mipmaps || settings.MaxSize > 0 || settings.Compress;

    // ---------------------------------------------------------------- cache

    /// <summary>The project's cache folder (next to Assets), or null in a built game.</summary>
    public static string? CacheFolder => Assets.IsPacked ? null : Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Assets.Root))!, ".ephir", "cache");

    /// <summary>Where a built game keeps an imported texture in its pack.</summary>
    public static string PackedPath(Guid id) => $".imported/{id:N}.etex";

    /// <summary>What the cached file must have been made from: the image (size and time), the settings and this importer.</summary>
    static string Key(string assetPath, TextureImportSettings settings, bool canCompress)
    {
        var full = Assets.Path(assetPath);
        var info = new FileInfo(full);
        return $"v{ImporterVersion}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{settings.PixelKey}|{(canCompress ? "bc" : "rgba")}";
    }

    /// <summary>
    /// The imported texture for an asset: from the pack (a built game), from the cache, or imported now (and cached).
    /// Null when the asset's settings need no import (use the image as it is).
    /// </summary>
    public static ImportedTexture? Load(string assetPath, TextureImportSettings settings, bool canCompress)
    {
        if (!NeedsImport(settings)) return null;
        var id = AssetDatabase.IdOf(assetPath);

        if (Assets.IsPacked)
        {
            if (id is { } packedId && Assets.Exists(PackedPath(packedId)))
            {
                using var stream = Assets.OpenRead(PackedPath(packedId));
                if (ImportedTexture.Read(stream, null) is { } packed && (canCompress || !packed.IsCompressed)) return packed;
            }
            return Import(Assets.ReadBytes(assetPath), settings, canCompress);
        }

        var key = Key(assetPath, settings, canCompress);
        var cache = id is { } cacheId && CacheFolder is { } folder ? Path.Combine(folder, $"{cacheId:N}.etex") : null;
        if (ReadCache(cache, key) is { } cached) return cached;

        var started = DateTime.UtcNow;
        var imported = Import(Assets.ReadBytes(assetPath), settings, canCompress);
        WriteCache(cache, key, imported);
        Log.Info($"Imported {assetPath}: {imported.Width}×{imported.Height} {imported.Format}, {imported.Levels.Length} level(s) " +
                 $"in {(DateTime.UtcNow - started).TotalMilliseconds:0} ms");
        return imported;
    }

    /// <summary>Imports a texture for a build's pack, using the cache when it's up to date. Null when nothing needs importing.</summary>
    public static byte[]? ForPack(string assetPath)
    {
        var settings = TextureImportSettings.For(assetPath);
        if (Load(assetPath, settings, canCompress: true) is not { } imported) return null;
        using var stream = new MemoryStream();
        imported.Write(stream, "");
        return stream.ToArray();
    }

    /// <summary>Where a built game keeps an imported image that is inside another asset (a model) in its pack.</summary>
    public static string PackedPath(Guid id, int part) => $".imported/{id:N}-{part}.etex";

    /// <summary>
    /// Imports an image that is inside another asset, such as a model's texture: from the pack or the cache like
    /// <see cref="Load"/>, or now. What it was made from is known by its content, as the image has no file of its own.
    /// </summary>
    /// <param name="asset">The asset's id, or null to import without a cache.</param>
    /// <param name="part">Which of the asset's images it is.</param>
    public static ImportedTexture LoadEmbedded(Guid? asset, int part, byte[] file, TextureImportSettings settings, bool canCompress)
    {
        var key = EmbeddedKey(file, settings, canCompress);
        if (Assets.IsPacked)
        {
            if (asset is { } packedId && Assets.Exists(PackedPath(packedId, part)))
            {
                using var stream = Assets.OpenRead(PackedPath(packedId, part));
                if (ImportedTexture.Read(stream, key) is { } packed) return packed;
            }
            return Import(file, settings, canCompress);
        }
        var cache = asset is { } id && CacheFolder is { } folder ? Path.Combine(folder, $"{id:N}-{part}.etex") : null;
        if (ReadCache(cache, key) is { } cached) return cached;
        var imported = Import(file, settings, canCompress);
        WriteCache(cache, key, imported);
        return imported;
    }

    /// <summary>What an embedded image's import must have been made from, to be used again.</summary>
    public static string EmbeddedKey(byte[] file, TextureImportSettings settings, bool canCompress) =>
        $"v{ImporterVersion}|{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file))}|{settings.PixelKey}|{(canCompress ? "bc" : "rgba")}";

    static ImportedTexture? ReadCache(string? cache, string key)
    {
        if (cache is null || !File.Exists(cache)) return null;
        try
        {
            using var stream = File.OpenRead(cache);
            return ImportedTexture.Read(stream, key);
        }
        catch (IOException) { return null; }
    }

    static void WriteCache(string? cache, string key, ImportedTexture imported)
    {
        if (cache is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            using var stream = new MemoryStream();
            imported.Write(stream, key);
            SafeFile.WriteAllBytes(cache, stream.ToArray());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Texture cache: could not write {cache}: {e.Message}");
        }
    }

    // ---------------------------------------------------------------- resampling

    static readonly float[] ToLinear = Enumerable.Range(0, 256).Select(i =>
    {
        float c = i / 255f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }).ToArray();

    static byte ToSrgbExact(float linear)
    {
        linear = Math.Clamp(linear, 0f, 1f);
        float c = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1 / 2.4f) - 0.055f;
        return (byte)Math.Clamp((int)MathF.Round(c * 255f), 0, 255);
    }

    const int SrgbSteps = 4096;

    /// <summary>The sRGB value at the start of each of <see cref="SrgbSteps"/> equal steps of linear light.</summary>
    static readonly byte[] SrgbStart = Enumerable.Range(0, SrgbSteps + 1).Select(i => ToSrgbExact((float)i / SrgbSteps)).ToArray();

    /// <summary>The smallest linear light that rounds to each sRGB value; the last one is never reached.</summary>
    static readonly float[] SrgbFrom = Enumerable.Range(0, 257).Select(value =>
    {
        if (value == 0) return 0f;
        if (value == 256) return float.PositiveInfinity;
        int low = 0, high = BitConverter.SingleToInt32Bits(1f); // positive floats are in the order of their bits
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (ToSrgbExact(BitConverter.Int32BitsToSingle(middle)) >= value) high = middle;
            else low = middle + 1;
        }
        return BitConverter.Int32BitsToSingle(low);
    }).ToArray();

    /// <summary>The same as <see cref="ToSrgbExact"/> without its slow power: looked up, then corrected.</summary>
    internal static byte ToSrgb(float linear)
    {
        linear = Math.Clamp(linear, 0f, 1f);
        int value = SrgbStart[(int)(linear * SrgbSteps)];
        while (linear >= SrgbFrom[value + 1]) value++;
        return (byte)value;
    }

    /// <summary>Runs <paramref name="row"/> for each row, on all cores when there is enough to do.</summary>
    internal static void Rows(int count, long pixels, Action<int> row)
    {
        if (pixels < 128 * 128)
            for (int i = 0; i < count; i++) row(i);
        else Parallel.For(0, count, row);
    }

    /// <summary>
    /// Scales an sRGB image to a smaller size by averaging the pixels each new pixel covers, in linear light and weighted
    /// by alpha, so edges don't get dark fringes.
    /// </summary>
    public static byte[] Resample(byte[] rgba, int width, int height, int newWidth, int newHeight)
    {
        var result = new byte[newWidth * newHeight * 4];
        float sx = (float)width / newWidth, sy = (float)height / newHeight;
        if (width == newWidth * 2 && height == newHeight * 2)
        {
            Rows(newHeight, rgba.LongLength / 4, y => HalveRow(rgba, width, y, result.AsSpan(y * newWidth * 4, newWidth * 4)));
            return result;
        }
        Rows(newHeight, rgba.LongLength / 4, y =>
        {
            float y0 = y * sy, y1 = Math.Min(height, y0 + Math.Max(1f, sy));
            for (int x = 0; x < newWidth; x++)
            {
                float x0 = x * sx, x1 = Math.Min(width, x0 + Math.Max(1f, sx));
                float r = 0, g = 0, b = 0, a = 0, weight = 0;
                for (int py = (int)y0; py < (int)MathF.Ceiling(y1); py++)
                {
                    float wy = Math.Min(py + 1, y1) - Math.Max(py, y0);
                    for (int px = (int)x0; px < (int)MathF.Ceiling(x1); px++)
                    {
                        float w = wy * (Math.Min(px + 1, x1) - Math.Max(px, x0));
                        if (w <= 0) continue;
                        int i = (Math.Min(py, height - 1) * width + Math.Min(px, width - 1)) * 4;
                        float alpha = rgba[i + 3] / 255f;
                        float wa = w * alpha;
                        r += ToLinear[rgba[i]] * wa;
                        g += ToLinear[rgba[i + 1]] * wa;
                        b += ToLinear[rgba[i + 2]] * wa;
                        a += wa;
                        weight += w;
                    }
                }
                int o = (y * newWidth + x) * 4;
                if (a > 0)
                {
                    result[o] = ToSrgb(r / a);
                    result[o + 1] = ToSrgb(g / a);
                    result[o + 2] = ToSrgb(b / a);
                }
                result[o + 3] = weight > 0 ? (byte)Math.Clamp((int)MathF.Round(a / weight * 255f), 0, 255) : (byte)0;
            }
        });
        return result;
    }

    /// <summary>Scales an image of numbers to a smaller size: each channel by itself is the average of what a new pixel covers.</summary>
    internal static byte[] ResampleNumbers(byte[] rgba, int width, int height, int newWidth, int newHeight)
    {
        var result = new byte[newWidth * newHeight * 4];
        float sx = (float)width / newWidth, sy = (float)height / newHeight;
        Rows(newHeight, rgba.LongLength / 4, y =>
        {
            int y0 = Math.Min((int)(y * sy), height - 1), y1 = Math.Clamp((int)MathF.Ceiling((y + 1) * sy), y0 + 1, height);
            Span<int> sum = stackalloc int[4];
            for (int x = 0; x < newWidth; x++)
            {
                int x0 = Math.Min((int)(x * sx), width - 1), x1 = Math.Clamp((int)MathF.Ceiling((x + 1) * sx), x0 + 1, width);
                sum.Clear();
                for (int py = y0; py < y1; py++)
                for (int i = (py * width + x0) * 4, end = (py * width + x1) * 4; i < end; i++) sum[i & 3] += rgba[i];
                int n = (y1 - y0) * (x1 - x0), o = (y * newWidth + x) * 4;
                for (int c = 0; c < 4; c++) result[o + c] = (byte)((sum[c] + n / 2) / n);
            }
        });
        return result;
    }

    /// <summary>One row of <see cref="Resample"/> for half the size, where each new pixel is exactly four old ones.</summary>
    static void HalveRow(byte[] rgba, int width, int y, Span<byte> to)
    {
        var upper = rgba.AsSpan(y * 2 * width * 4, width * 4);
        var lower = rgba.AsSpan((y * 2 + 1) * width * 4, width * 4);
        for (int o = 0; o < to.Length; o += 4)
        {
            float r = 0, g = 0, b = 0, a = 0;
            Add(upper.Slice(o * 2, 4));
            Add(upper.Slice(o * 2 + 4, 4));
            Add(lower.Slice(o * 2, 4));
            Add(lower.Slice(o * 2 + 4, 4));
            if (a > 0)
            {
                to[o] = ToSrgb(r / a);
                to[o + 1] = ToSrgb(g / a);
                to[o + 2] = ToSrgb(b / a);
            }
            to[o + 3] = (byte)Math.Clamp((int)MathF.Round(a / 4 * 255f), 0, 255);

            void Add(ReadOnlySpan<byte> pixel)
            {
                float alpha = pixel[3] / 255f;
                r += ToLinear[pixel[0]] * alpha;
                g += ToLinear[pixel[1]] * alpha;
                b += ToLinear[pixel[2]] * alpha;
                a += alpha;
            }
        }
    }
}

/// <summary>A simple, fast BC1/BC3 encoder: the end colors span each block's range along its main color axis.</summary>
public static class BlockCompression
{
    /// <summary>Encodes RGBA8 pixels into BC1 (8 bytes per 4×4 block) or BC3 (16 bytes). Edge blocks repeat the last pixels.</summary>
    public static byte[] Encode(byte[] rgba, int width, int height, bool alpha)
    {
        int bw = (width + 3) / 4, bh = (height + 3) / 4;
        int blockSize = alpha ? 16 : 8;
        var output = new byte[bw * bh * blockSize];
        TextureImporter.Rows(bh, (long)width * height, by =>
        {
            Span<byte> block = stackalloc byte[64];
            for (int bx = 0; bx < bw; bx++)
            {
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 4; x++)
                    {
                        int px = Math.Min(bx * 4 + x, width - 1), py = Math.Min(by * 4 + y, height - 1);
                        int s = (py * width + px) * 4, d = (y * 4 + x) * 4;
                        block[d] = rgba[s];
                        block[d + 1] = rgba[s + 1];
                        block[d + 2] = rgba[s + 2];
                        block[d + 3] = rgba[s + 3];
                    }
                var dst = output.AsSpan((by * bw + bx) * blockSize, blockSize);
                if (alpha)
                {
                    EncodeAlpha(block, dst[..8]);
                    EncodeColor(block, dst[8..], allowTransparent: false);
                }
                else EncodeColor(block, dst, allowTransparent: true);
            }
        });
        return output;
    }

    static void EncodeColor(ReadOnlySpan<byte> block, Span<byte> dst, bool allowTransparent)
    {
        // Cut-out pixels in BC1 use the 3-color mode, where index 3 is transparent black.
        bool cutout = false;
        if (allowTransparent)
            for (int i = 0; i < 16; i++)
                if (block[i * 4 + 3] < 128) { cutout = true; break; }
        // Pixels that can't be seen don't get a say in the colors (with BC3 their alpha hides them anyway).
        int hidden = cutout ? 128 : allowTransparent ? 0 : 1;

        // Mean and main axis (by power iteration on the covariance) of the opaque pixels.
        float mr = 0, mg = 0, mb = 0;
        int n = 0;
        for (int i = 0; i < 16; i++)
        {
            if (block[i * 4 + 3] < hidden) continue;
            mr += block[i * 4]; mg += block[i * 4 + 1]; mb += block[i * 4 + 2];
            n++;
        }
        if (n == 0)
        {
            // Fully transparent: both colors black, every index 3.
            dst.Clear();
            dst[4] = dst[5] = dst[6] = dst[7] = 0xFF;
            return;
        }
        mr /= n; mg /= n; mb /= n;
        float crr = 0, crg = 0, crb = 0, cgg = 0, cgb = 0, cbb = 0;
        for (int i = 0; i < 16; i++)
        {
            if (block[i * 4 + 3] < hidden) continue;
            float r = block[i * 4] - mr, g = block[i * 4 + 1] - mg, b = block[i * 4 + 2] - mb;
            crr += r * r; crg += r * g; crb += r * b; cgg += g * g; cgb += g * b; cbb += b * b;
        }
        float ar = 1, ag = 1, ab = 1;
        for (int k = 0; k < 6; k++)
        {
            float nr = crr * ar + crg * ag + crb * ab, ng = crg * ar + cgg * ag + cgb * ab, nb = crb * ar + cgb * ag + cbb * ab;
            float len = MathF.Max(MathF.Max(MathF.Abs(nr), MathF.Abs(ng)), MathF.Abs(nb));
            if (len < 1e-6f) { ar = ag = ab = 0; break; }
            (ar, ag, ab) = (nr / len, ng / len, nb / len);
        }
        float min = float.MaxValue, max = float.MinValue;
        for (int i = 0; i < 16; i++)
        {
            if (block[i * 4 + 3] < hidden) continue;
            float t = (block[i * 4] - mr) * ar + (block[i * 4 + 1] - mg) * ag + (block[i * 4 + 2] - mb) * ab;
            min = MathF.Min(min, t);
            max = MathF.Max(max, t);
        }
        ushort c0 = To565(mr + ar * max, mg + ag * max, mb + ab * max);
        ushort c1 = To565(mr + ar * min, mg + ag * min, mb + ab * min);

        // 4-color mode needs c0 > c1, 3-color mode c0 <= c1.
        if (!cutout && c0 < c1 || cutout && c0 > c1) (c0, c1) = (c1, c0);
        if (!cutout && c0 == c1)
        {
            // One flat color: every index 0.
            dst[0] = (byte)c0; dst[1] = (byte)(c0 >> 8); dst[2] = (byte)c1; dst[3] = (byte)(c1 >> 8);
            dst[4] = dst[5] = dst[6] = dst[7] = 0;
            return;
        }

        Span<int> palette = stackalloc int[12];
        From565(c0, palette[..3]);
        From565(c1, palette.Slice(3, 3));
        int colors = cutout ? 3 : 4;
        for (int c = 0; c < 3; c++)
        {
            if (cutout)
            {
                palette[6 + c] = (palette[c] + palette[3 + c]) / 2;
            }
            else
            {
                palette[6 + c] = (2 * palette[c] + palette[3 + c]) / 3;
                palette[9 + c] = (palette[c] + 2 * palette[3 + c]) / 3;
            }
        }

        uint indices = 0;
        for (int i = 0; i < 16; i++)
        {
            int index;
            if (cutout && block[i * 4 + 3] < 128) index = 3;
            else
            {
                index = 0;
                int best = int.MaxValue;
                for (int p = 0; p < colors; p++)
                {
                    int dr = block[i * 4] - palette[p * 3], dg = block[i * 4 + 1] - palette[p * 3 + 1], db = block[i * 4 + 2] - palette[p * 3 + 2];
                    int d = dr * dr + dg * dg + db * db;
                    if (d < best) { best = d; index = p; }
                }
            }
            indices |= (uint)index << (i * 2);
        }
        dst[0] = (byte)c0; dst[1] = (byte)(c0 >> 8); dst[2] = (byte)c1; dst[3] = (byte)(c1 >> 8);
        dst[4] = (byte)indices; dst[5] = (byte)(indices >> 8); dst[6] = (byte)(indices >> 16); dst[7] = (byte)(indices >> 24);
    }

    static void EncodeAlpha(ReadOnlySpan<byte> block, Span<byte> dst)
    {
        byte min = 255, max = 0;
        for (int i = 0; i < 16; i++)
        {
            min = Math.Min(min, block[i * 4 + 3]);
            max = Math.Max(max, block[i * 4 + 3]);
        }
        dst[0] = max;
        dst[1] = min;
        ulong bits = 0;
        if (max != min)
        {
            // 8-value mode (a0 > a1): a0, a1, then six steps from a0 to a1.
            Span<int> values = stackalloc int[8];
            values[0] = max; values[1] = min;
            for (int k = 1; k <= 6; k++) values[k + 1] = ((7 - k) * max + k * min) / 7;
            for (int i = 0; i < 16; i++)
            {
                int a = block[i * 4 + 3], index = 0, best = int.MaxValue;
                for (int v = 0; v < 8; v++)
                {
                    int d = Math.Abs(a - values[v]);
                    if (d < best) { best = d; index = v; }
                }
                bits |= (ulong)index << (i * 3);
            }
        }
        for (int i = 0; i < 6; i++) dst[2 + i] = (byte)(bits >> (i * 8));
    }

    static ushort To565(float r, float g, float b)
    {
        int ri = Math.Clamp((int)MathF.Round(r * 31f / 255f), 0, 31);
        int gi = Math.Clamp((int)MathF.Round(g * 63f / 255f), 0, 63);
        int bi = Math.Clamp((int)MathF.Round(b * 31f / 255f), 0, 31);
        return (ushort)(ri << 11 | gi << 5 | bi);
    }

    static void From565(ushort c, Span<int> rgb)
    {
        int r = c >> 11 & 31, g = c >> 5 & 63, b = c & 31;
        rgb[0] = r << 3 | r >> 2;
        rgb[1] = g << 2 | g >> 4;
        rgb[2] = b << 3 | b >> 2;
    }

    /// <summary>Decodes BC1 or BC3 back to RGBA8 (for tests and previews).</summary>
    public static byte[] Decode(byte[] data, int width, int height, bool alpha)
    {
        var rgba = new byte[width * height * 4];
        int bw = (width + 3) / 4, bh = (height + 3) / 4, blockSize = alpha ? 16 : 8;
        Span<int> palette = stackalloc int[12];
        Span<int> alphas = stackalloc int[8];
        for (int by = 0; by < bh; by++)
            for (int bx = 0; bx < bw; bx++)
            {
                var block = data.AsSpan((by * bw + bx) * blockSize, blockSize);
                ulong abits = 0;
                if (alpha)
                {
                    int a0 = block[0], a1 = block[1];
                    alphas[0] = a0; alphas[1] = a1;
                    if (a0 > a1) for (int k = 1; k <= 6; k++) alphas[k + 1] = ((7 - k) * a0 + k * a1) / 7;
                    else
                    {
                        for (int k = 1; k <= 4; k++) alphas[k + 1] = ((5 - k) * a0 + k * a1) / 5;
                        alphas[6] = 0; alphas[7] = 255;
                    }
                    for (int i = 0; i < 6; i++) abits |= (ulong)block[2 + i] << (i * 8);
                    block = block[8..];
                }
                ushort c0 = (ushort)(block[0] | block[1] << 8), c1 = (ushort)(block[2] | block[3] << 8);
                From565(c0, palette[..3]);
                From565(c1, palette.Slice(3, 3));
                bool four = c0 > c1 || alpha;
                for (int c = 0; c < 3; c++)
                {
                    if (four)
                    {
                        palette[6 + c] = (2 * palette[c] + palette[3 + c]) / 3;
                        palette[9 + c] = (palette[c] + 2 * palette[3 + c]) / 3;
                    }
                    else
                    {
                        palette[6 + c] = (palette[c] + palette[3 + c]) / 2;
                        palette[9 + c] = 0;
                    }
                }
                uint indices = (uint)(block[4] | block[5] << 8 | block[6] << 16 | block[7] << 24);
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 4; x++)
                    {
                        int px = bx * 4 + x, py = by * 4 + y;
                        if (px >= width || py >= height) continue;
                        int i = y * 4 + x, index = (int)(indices >> (i * 2) & 3), o = (py * width + px) * 4;
                        rgba[o] = (byte)palette[index * 3];
                        rgba[o + 1] = (byte)palette[index * 3 + 1];
                        rgba[o + 2] = (byte)palette[index * 3 + 2];
                        rgba[o + 3] = alpha ? (byte)alphas[(int)(abits >> (i * 3) & 7)] : (byte)(!four && index == 3 ? 0 : 255);
                    }
            }
        return rgba;
    }
}
