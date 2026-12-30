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
    /// <summary>Where typing continues on the last line: its right end, or its left end for Arabic and Hebrew.</summary>
    public float EndX { get; internal set; }
    /// <summary>The atlas height the texture coordinates were made for; the atlas can grow later.</summary>
    public int AtlasHeight { get; internal set; }
}

/// <summary>
/// A font rasterized into a signed distance field atlas (on the CPU; <see cref="Font"/> puts it on the GPU). Distance
/// fields stay sharp at any size and allow outlines: each texel stores the distance to the glyph's edge, 0.5 on it.
/// <para>
/// Text is shaped with HarfBuzz, so kerning, ligatures and joined scripts like Arabic come out as the font intends. Glyphs
/// that weren't rasterized up front are added the first time text needs them.
/// </para>
/// </summary>
public sealed class FontAtlas
{
    /// <summary>Basic Latin, Latin-1, Cyrillic and a few symbols (dashes, ellipsis, arrows, bullets).</summary>
    public static IEnumerable<int> DefaultCharacters =>
        Enumerable.Range(32, 95)
            .Concat(Enumerable.Range(0xA0, 0x60))
            .Concat(Enumerable.Range(0x400, 0x60))
            .Concat([0x2013, 0x2014, 0x2018, 0x2019, 0x201C, 0x201D, 0x2022, 0x2026, 0x2190, 0x2191, 0x2192, 0x2193, 0x2116, 0x20AC]);

    const int AtlasWidth = 1024, Gap = 1, MaxHeight = 8192;

    readonly Dictionary<int, GlyphInfo> _glyphs = [];
    readonly Dictionary<int, GlyphInfo> _byIndex = []; // by glyph number in the font
    readonly Dictionary<string, ShapedLine> _shaped = [];
    readonly TrueTypeFont _font;
    readonly TextShaper _shaper;
    readonly Lock _lock = new();
    int _x = Gap, _y = Gap, _rowHeight; // the shelf being filled

    public int Width { get; }
    /// <summary>Doubles when new glyphs no longer fit.</summary>
    public int Height { get; private set; }
    /// <summary>Distance values, one byte per texel (0.5 = 128 on the edge, higher inside).</summary>
    public byte[] Pixels { get; private set; }
    /// <summary>Goes up when glyphs are added, so the texture can be refreshed.</summary>
    public int Version { get; private set; }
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

    FontAtlas(byte[] ttf, TrueTypeFont font, string name, int pixelSize, int spread)
    {
        (_font, _shaper, Name, PixelSize, Spread) = (font, new TextShaper(ttf, font), name, pixelSize, spread);
        (Width, Height, Pixels) = (AtlasWidth, 64, new byte[AtlasWidth * 64]);
        float em = font.UnitsPerEm;
        (Ascent, Descent, LineHeight) = (font.Ascender / em, -font.Descender / em, (font.Ascender - font.Descender + font.LineGap) / em);
    }

    /// <summary>
    /// Makes an atlas from TrueType data, with <paramref name="characters"/> (default: <see cref="DefaultCharacters"/>)
    /// rasterized right away. Other characters of the font are added when text uses them.
    /// </summary>
    public static FontAtlas Build(byte[] ttf, IEnumerable<int>? characters = null, int pixelSize = 40, int spread = 6, string? name = null)
    {
        var font = new TrueTypeFont(ttf);
        var atlas = new FontAtlas(ttf, font, name ?? font.FamilyName, pixelSize, spread);
        var codes = (characters ?? DefaultCharacters).Distinct()
            .Select(c => (Code: c, Glyph: font.GlyphIndex(c))).Where(c => c.Glyph != 0 || c.Code == '?').ToArray();
        atlas.AddGlyphs(codes.Select(c => c.Glyph));
        foreach (var (code, glyph) in codes) atlas._glyphs[code] = atlas._byIndex[glyph];
        return atlas;
    }

    /// <summary>Rasterizes the glyphs (by number in the font) that aren't in the atlas yet.</summary>
    void AddGlyphs(IEnumerable<int> glyphs)
    {
        var missing = glyphs.Where(g => g >= 0 && !_byIndex.ContainsKey(g)).Distinct().ToArray();
        if (missing.Length == 0) return;

        var images = new (int W, int H, float Left, float Top, byte[]? Data)[missing.Length];
        float scale = PixelSize / (float)_font.UnitsPerEm;
        Parallel.For(0, missing.Length, i =>
        {
            var segments = _font.Segments(missing[i]);
            if (segments.Count > 0) images[i] = Rasterize(segments, scale, Spread);
        });

        // Shelf packing: tallest first into rows of a fixed width.
        foreach (int i in Enumerable.Range(0, missing.Length).OrderByDescending(i => images[i].H))
        {
            var img = images[i];
            float advance = _font.HorizontalMetrics(missing[i]).Advance / (float)_font.UnitsPerEm;
            if (img.Data is null || !Place(img.W, img.H, out int x, out int y))
            {
                _byIndex[missing[i]] = new GlyphInfo(advance, 0, 0, 0, 0, default, default);
                continue;
            }
            for (int row = 0; row < img.H; row++)
                Array.Copy(img.Data, row * img.W, Pixels, (y + row) * Width + x, img.W);
            float size = PixelSize;
            _byIndex[missing[i]] = new GlyphInfo(advance, img.Left / size, img.Top / size, img.W / size, img.H / size,
                new Vector2(x / (float)Width, y / (float)Height),
                new Vector2((x + img.W) / (float)Width, (y + img.H) / (float)Height));
        }
        Version++;
    }

    /// <summary>Finds room for an image, growing the atlas when it's full. False when it can't grow any more.</summary>
    bool Place(int w, int h, out int x, out int y)
    {
        if (_x + w + Gap > Width) { _x = Gap; _y += _rowHeight + Gap; _rowHeight = 0; }
        (x, y) = (_x, _y);
        int needed = y + h + Gap;
        if (w + 2 * Gap > Width || needed > MaxHeight) return false;
        if (needed > Height)
        {
            int height = Height;
            while (height < needed) height *= 2;
            var pixels = new byte[Width * height];
            Pixels.CopyTo(pixels, 0);
            // Texture coordinates are fractions of the height, so the ones handed out so far shrink.
            float ratio = Height / (float)height;
            GlyphInfo Rescale(GlyphInfo g) => g with { UvMin = g.UvMin with { Y = g.UvMin.Y * ratio }, UvMax = g.UvMax with { Y = g.UvMax.Y * ratio } };
            foreach (int key in _byIndex.Keys.ToArray()) _byIndex[key] = Rescale(_byIndex[key]);
            foreach (int key in _glyphs.Keys.ToArray()) _glyphs[key] = Rescale(_glyphs[key]);
            (Pixels, Height) = (pixels, height);
        }
        _x += w + Gap;
        _rowHeight = Math.Max(_rowHeight, h);
        return true;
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

    /// <summary>The image of a single character rasterized up front; '?' for others.</summary>
    public bool TryGetGlyph(int codepoint, out GlyphInfo glyph) =>
        _glyphs.TryGetValue(codepoint, out glyph) || _glyphs.TryGetValue('?', out glyph);

    ShapedLine Shape(string line)
    {
        lock (_lock)
        {
            if (_shaped.TryGetValue(line, out var shaped)) return shaped;
            if (_shaped.Count >= 512) _shaped.Clear();
            return _shaped[line] = _shaper.Shape(line);
        }
    }

    /// <summary>Width of one line of text, in pixels at <paramref name="size"/>.</summary>
    public float MeasureLine(string line, float size) => Shape(line).Width * size;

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
    /// Places every glyph. Coordinates are pixels at <paramref name="size"/> (the font size, roughly the height of
    /// a line), y down from the block's top-left. Lines are aligned within <paramref name="maxWidth"/> when it's finite,
    /// otherwise within the widest line.
    /// </summary>
    public TextLayout Layout(string text, float size, float maxWidth = float.PositiveInfinity, TextAlign align = TextAlign.Left,
        float lineSpacing = 1f)
    {
        var layout = new TextLayout();
        var lines = WrapLines(text ?? "", size, maxWidth);
        var shaped = lines.Select(Shape).ToArray();
        var widths = shaped.Select(l => l.Width * size).ToArray();
        float blockWidth = float.IsInfinity(maxWidth) ? (widths.Length == 0 ? 0 : widths.Max()) : maxWidth;
        float lineHeight = LineHeight * size * lineSpacing;

        lock (_lock)
        {
            AddGlyphs(shaped.SelectMany(l => l.Glyphs).Select(g => g.Glyph));
            layout.AtlasHeight = Height;
            for (int li = 0; li < lines.Count; li++)
            {
                float pen = align switch
                {
                    TextAlign.Center => (blockWidth - widths[li]) * 0.5f,
                    TextAlign.Right => blockWidth - widths[li],
                    _ => 0f,
                };
                float baseline = Ascent * size + li * lineHeight;
                layout.EndX = pen + shaped[li].End * size;
                foreach (var g in shaped[li].Glyphs)
                {
                    if (g.Glyph >= 0 && _byIndex[g.Glyph] is { HasImage: true } image)
                    {
                        var min = new Vector2(pen + (g.OffsetX + image.PlaneLeft) * size, baseline - (g.OffsetY + image.PlaneTop) * size);
                        layout.Quads.Add(new GlyphQuad(min, min + new Vector2(image.PlaneWidth, image.PlaneHeight) * size, image.UvMin, image.UvMax));
                    }
                    pen += g.Advance * size;
                }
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
