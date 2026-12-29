using System.Numerics;
using System.Text;

namespace Ephir.Render2D.Text;

public enum TextAlign { Left, Center, Right }

/// <summary>One character in the atlas. Plane values are in em (1 = the font size); y goes up from the baseline.</summary>
public readonly record struct GlyphInfo(float Advance, float PlaneLeft, float PlaneTop, float PlaneWidth, float PlaneHeight,
    Vector2 UvMin, Vector2 UvMax)
{
    public bool HasImage => PlaneWidth > 0 && PlaneHeight > 0;
}

/// <summary>A positioned character quad, in pixels of the requested size, y down from the top-left of the text block.</summary>
public readonly record struct GlyphQuad(Vector2 Min, Vector2 Max, Vector2 UvMin, Vector2 UvMax);

/// <summary>Laid-out text: quads to draw plus the block's size.</summary>
public sealed class TextLayout
{
    public List<GlyphQuad> Quads { get; } = [];
    public Vector2 Size { get; internal set; }
    public int LineCount { get; internal set; }
}

/// <summary>
/// A font rasterized into a signed distance field atlas (on the CPU; <see cref="Font"/> puts it on the GPU). Distance
/// fields stay sharp at any size and allow outlines: each texel stores the distance to the glyph's edge, 0.5 on it.
/// </summary>
public sealed class FontAtlas
{
    /// <summary>Basic Latin, Latin-1, Cyrillic and a few symbols (dashes, ellipsis, arrows, bullets).</summary>
    public static IEnumerable<int> DefaultCharacters =>
        Enumerable.Range(32, 95)
            .Concat(Enumerable.Range(0xA0, 0x60))
            .Concat(Enumerable.Range(0x400, 0x60))
            .Concat([0x2013, 0x2014, 0x2018, 0x2019, 0x201C, 0x201D, 0x2022, 0x2026, 0x2190, 0x2191, 0x2192, 0x2193, 0x2116, 0x20AC]);

    readonly Dictionary<int, GlyphInfo> _glyphs = [];

    public int Width { get; }
    public int Height { get; }
    /// <summary>Distance values, one byte per texel (0.5 = 128 on the edge, higher inside).</summary>
    public byte[] Pixels { get; }
    /// <summary>Size in pixels the glyphs were rasterized at.</summary>
    public int PixelSize { get; }
    /// <summary>How far, in atlas pixels, the distance field reaches outside the glyph (limits outline width).</summary>
    public int Spread { get; }

    public float Ascent { get; }
    public float Descent { get; }
    /// <summary>Baseline-to-baseline distance in em.</summary>
    public float LineHeight { get; }
    public string Name { get; }
    public IReadOnlyDictionary<int, GlyphInfo> Glyphs => _glyphs;

    FontAtlas(string name, int width, int height, byte[] pixels, int pixelSize, int spread, float ascent, float descent, float lineHeight)
    {
        (Name, Width, Height, Pixels, PixelSize, Spread) = (name, width, height, pixels, pixelSize, spread);
        (Ascent, Descent, LineHeight) = (ascent, descent, lineHeight);
    }

    /// <summary>Rasterizes <paramref name="characters"/> (default: <see cref="DefaultCharacters"/>) from TrueType data.</summary>
    public static FontAtlas Build(byte[] ttf, IEnumerable<int>? characters = null, int pixelSize = 40, int spread = 6, string? name = null)
    {
        var font = new TrueTypeFont(ttf);
        float scale = pixelSize / (float)font.UnitsPerEm;
        var codes = (characters ?? DefaultCharacters).Distinct().ToArray();

        // Rasterize each glyph's distance field in parallel.
        var images = new (int Code, int Glyph, int W, int H, float Left, float Top, byte[]? Data)[codes.Length];
        Parallel.For(0, codes.Length, i =>
        {
            int glyph = font.GlyphIndex(codes[i]);
            if (glyph == 0 && codes[i] != '?') { images[i] = (codes[i], -1, 0, 0, 0, 0, null); return; }
            var segments = font.Segments(glyph);
            if (segments.Count == 0) { images[i] = (codes[i], glyph, 0, 0, 0, 0, null); return; }
            var (w, h, left, top, data) = Rasterize(segments, scale, spread);
            images[i] = (codes[i], glyph, w, h, left, top, data);
        });

        // Shelf packing: tallest first into rows of a fixed width.
        const int atlasWidth = 1024, gap = 1;
        var placed = new Dictionary<int, (int X, int Y)>();
        int x = gap, y = gap, rowHeight = 0;
        foreach (int i in Enumerable.Range(0, images.Length).Where(i => images[i].Data is not null).OrderByDescending(i => images[i].H))
        {
            var img = images[i];
            if (x + img.W + gap > atlasWidth) { x = gap; y += rowHeight + gap; rowHeight = 0; }
            placed[i] = (x, y);
            x += img.W + gap;
            rowHeight = Math.Max(rowHeight, img.H);
        }
        int atlasHeight = 64;
        while (atlasHeight < y + rowHeight + gap) atlasHeight *= 2;

        var pixels = new byte[atlasWidth * atlasHeight];
        var atlas = new FontAtlas(name ?? font.FamilyName, atlasWidth, atlasHeight, pixels, pixelSize, spread,
            font.Ascender / (float)font.UnitsPerEm, -font.Descender / (float)font.UnitsPerEm,
            (font.Ascender - font.Descender + font.LineGap) / (float)font.UnitsPerEm);

        for (int i = 0; i < images.Length; i++)
        {
            var img = images[i];
            if (img.Glyph < 0) continue;
            float advance = font.HorizontalMetrics(img.Glyph).Advance / (float)font.UnitsPerEm;
            if (img.Data is null || !placed.TryGetValue(i, out var at))
            {
                atlas._glyphs[img.Code] = new GlyphInfo(advance, 0, 0, 0, 0, default, default);
                continue;
            }
            for (int row = 0; row < img.H; row++)
                Array.Copy(img.Data, row * img.W, pixels, (at.Y + row) * atlasWidth + at.X, img.W);
            atlas._glyphs[img.Code] = new GlyphInfo(advance,
                img.Left / pixelSize, img.Top / pixelSize, img.W / (float)pixelSize, img.H / (float)pixelSize,
                new Vector2(at.X / (float)atlasWidth, at.Y / (float)atlasHeight),
                new Vector2((at.X + img.W) / (float)atlasWidth, (at.Y + img.H) / (float)atlasHeight));
        }
        return atlas;
    }

    /// <summary>A signed distance field of one glyph. Returns its size and the top-left corner relative to the pen (pixels, y up).</summary>
    static (int W, int H, float Left, float Top, byte[] Data) Rasterize(List<(Vector2 A, Vector2 B)> fontSegments, float scale, int spread)
    {
        var segs = fontSegments.Select(s => (A: s.A * scale, B: s.B * scale)).ToArray();
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var (a, b) in segs)
        {
            minX = MathF.Min(minX, MathF.Min(a.X, b.X)); maxX = MathF.Max(maxX, MathF.Max(a.X, b.X));
            minY = MathF.Min(minY, MathF.Min(a.Y, b.Y)); maxY = MathF.Max(maxY, MathF.Max(a.Y, b.Y));
        }
        int left = (int)MathF.Floor(minX) - spread, top = (int)MathF.Ceiling(maxY) + spread;
        int w = (int)MathF.Ceiling(maxX) + spread - left, h = top - ((int)MathF.Floor(minY) - spread);
        var data = new byte[w * h];

        for (int j = 0; j < h; j++)
        {
            float py = top - j - 0.5f;
            for (int i = 0; i < w; i++)
            {
                float px = left + i + 0.5f;
                float best = float.MaxValue;
                int winding = 0;
                foreach (var (a, b) in segs)
                {
                    // Distance to the segment.
                    var ab = b - a;
                    float len2 = ab.LengthSquared();
                    float t = len2 > 0 ? Math.Clamp(((px - a.X) * ab.X + (py - a.Y) * ab.Y) / len2, 0f, 1f) : 0f;
                    float dx = a.X + ab.X * t - px, dy = a.Y + ab.Y * t - py;
                    best = MathF.Min(best, dx * dx + dy * dy);
                    // Non-zero winding: count crossings of a ray going right.
                    if ((a.Y <= py) != (b.Y <= py))
                    {
                        float xi = a.X + (py - a.Y) * ab.X / ab.Y;
                        if (xi > px) winding += b.Y > a.Y ? 1 : -1;
                    }
                }
                float d = MathF.Sqrt(best) * (winding != 0 ? 1 : -1);
                data[j * w + i] = (byte)Math.Clamp((int)MathF.Round((0.5f + d / (2f * spread)) * 255f), 0, 255);
            }
        }
        return (w, h, left, top, data);
    }

    // ---------------------------------------------------------------- layout

    public bool TryGetGlyph(int codepoint, out GlyphInfo glyph) =>
        _glyphs.TryGetValue(codepoint, out glyph) || _glyphs.TryGetValue('?', out glyph);

    static IEnumerable<int> Codepoints(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                yield return char.ConvertToUtf32(s[i], s[i + 1]);
                i++;
            }
            else yield return s[i];
        }
    }

    float Advance(int c) => c == '\t' ? Advance(' ') * 4 : TryGetGlyph(c, out var g) ? g.Advance : 0f;

    /// <summary>Width of one line of text, in pixels at <paramref name="size"/>.</summary>
    public float MeasureLine(string line, float size) => Codepoints(line).Sum(Advance) * size;

    /// <summary>Splits text into lines: at newlines, and between words to fit <paramref name="maxWidth"/>.</summary>
    public List<string> WrapLines(string text, float size, float maxWidth = float.PositiveInfinity)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (float.IsInfinity(maxWidth) || MeasureLine(paragraph, size) <= maxWidth)
            {
                lines.Add(paragraph);
                continue;
            }
            var line = new StringBuilder();
            foreach (var word in paragraph.Split(' '))
            {
                var candidate = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && MeasureLine(candidate, size) > maxWidth)
                {
                    lines.Add(line.ToString());
                    line.Clear().Append(word);
                }
                else line.Clear().Append(candidate);
            }
            lines.Add(line.ToString());
        }
        return lines;
    }

    /// <summary>Size of the laid-out text block in pixels.</summary>
    public Vector2 Measure(string text, float size, float maxWidth = float.PositiveInfinity, float lineSpacing = 1f)
    {
        var lines = WrapLines(text, size, maxWidth);
        return new Vector2(lines.Count == 0 ? 0 : lines.Max(l => MeasureLine(l, size)), lines.Count * LineHeight * size * lineSpacing);
    }

    /// <summary>
    /// Places every character. Coordinates are pixels at <paramref name="size"/> (the font size, roughly the height of
    /// a line), y down from the block's top-left. Lines are aligned within <paramref name="maxWidth"/> when it's finite,
    /// otherwise within the widest line.
    /// </summary>
    public TextLayout Layout(string text, float size, float maxWidth = float.PositiveInfinity, TextAlign align = TextAlign.Left,
        float lineSpacing = 1f)
    {
        var layout = new TextLayout();
        var lines = WrapLines(text ?? "", size, maxWidth);
        var widths = lines.Select(l => MeasureLine(l, size)).ToArray();
        float blockWidth = float.IsInfinity(maxWidth) ? (widths.Length == 0 ? 0 : widths.Max()) : maxWidth;
        float lineHeight = LineHeight * size * lineSpacing;

        for (int li = 0; li < lines.Count; li++)
        {
            float pen = align switch
            {
                TextAlign.Center => (blockWidth - widths[li]) * 0.5f,
                TextAlign.Right => blockWidth - widths[li],
                _ => 0f,
            };
            float baseline = Ascent * size + li * lineHeight;
            foreach (int c in Codepoints(lines[li]))
            {
                if (c == '\t') { pen += Advance(c); continue; }
                if (!TryGetGlyph(c, out var g)) continue;
                if (g.HasImage)
                {
                    var min = new Vector2(pen + g.PlaneLeft * size, baseline - g.PlaneTop * size);
                    layout.Quads.Add(new GlyphQuad(min, min + new Vector2(g.PlaneWidth, g.PlaneHeight) * size, g.UvMin, g.UvMax));
                }
                pen += g.Advance * size;
            }
        }
        layout.Size = new Vector2(widths.Length == 0 ? 0 : widths.Max(), lines.Count * lineHeight);
        layout.LineCount = lines.Count;
        return layout;
    }

    // ---------------------------------------------------------------- the built-in font

    static byte[]? _defaultTtf;

    /// <summary>The engine's built-in font (Noto Sans Bold, SIL Open Font License), as TrueType data.</summary>
    public static byte[] DefaultFontData
    {
        get
        {
            if (_defaultTtf is not null) return _defaultTtf;
            using var stream = typeof(FontAtlas).Assembly.GetManifestResourceStream("Ephir.Fonts.NotoSans-Bold.ttf")
                               ?? throw new InvalidOperationException("The built-in font is missing from Ephir.Render2D.");
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return _defaultTtf = ms.ToArray();
        }
    }
}
