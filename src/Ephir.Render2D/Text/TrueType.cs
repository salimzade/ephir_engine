using System.Buffers.Binary;
using System.Numerics;

namespace Ephir.Render2D.Text;

/// <summary>
/// Reads the parts of a TrueType font (<c>.ttf</c> with <c>glyf</c> outlines) that text rendering needs: character
/// mapping, metrics and glyph outlines. OpenType fonts with CFF outlines (most <c>.otf</c>) are not supported.
/// </summary>
public sealed class TrueTypeFont
{
    readonly byte[] _data;
    readonly int _glyf, _loca, _hmtx, _cmap;
    readonly bool _longLoca;
    readonly int _hMetricCount;

    public int UnitsPerEm { get; }
    public int GlyphCount { get; }
    /// <summary>Height above the baseline, in font units.</summary>
    public int Ascender { get; }
    /// <summary>Depth below the baseline (negative), in font units.</summary>
    public int Descender { get; }
    public int LineGap { get; }
    public string FamilyName { get; } = "";

    public TrueTypeFont(byte[] data)
    {
        _data = data;
        if (data.Length < 12) throw new FormatException("Not a font file: too short.");
        uint version = U32(0);
        if (version == 0x4F54544F) throw new FormatException("This is an OpenType font with CFF outlines (.otf); Ephir reads TrueType (.ttf) fonts.");
        if (version != 0x00010000 && version != 0x74727565) throw new FormatException("Not a TrueType font file.");

        var tables = new Dictionary<string, int>();
        int count = U16(4);
        for (int i = 0; i < count; i++)
        {
            int rec = 12 + i * 16;
            var tag = System.Text.Encoding.ASCII.GetString(data, rec, 4);
            tables[tag] = (int)U32(rec + 8);
        }
        int Table(string tag) => tables.TryGetValue(tag, out var o) ? o : throw new FormatException($"The font has no '{tag}' table.");

        int head = Table("head"), hhea = Table("hhea"), maxp = Table("maxp");
        _glyf = Table("glyf");
        _loca = Table("loca");
        _hmtx = Table("hmtx");
        _cmap = FindCmap(Table("cmap"));
        UnitsPerEm = U16(head + 18);
        _longLoca = S16(head + 50) == 1;
        GlyphCount = U16(maxp + 4);
        Ascender = S16(hhea + 4);
        Descender = S16(hhea + 6);
        LineGap = S16(hhea + 8);
        _hMetricCount = U16(hhea + 34);
        if (tables.TryGetValue("name", out var name)) FamilyName = ReadName(name, 1) ?? "";
    }

    // ---------------------------------------------------------------- reading

    ushort U16(int o) => BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(o));
    short S16(int o) => BinaryPrimitives.ReadInt16BigEndian(_data.AsSpan(o));
    uint U32(int o) => BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(o));

    string? ReadName(int table, int id)
    {
        int count = U16(table + 2), strings = table + U16(table + 4);
        for (int i = 0; i < count; i++)
        {
            int rec = table + 6 + i * 12;
            if (U16(rec + 6) != id) continue;
            int platform = U16(rec), length = U16(rec + 8), offset = U16(rec + 10);
            if (platform is 0 or 3) return System.Text.Encoding.BigEndianUnicode.GetString(_data, strings + offset, length);
            if (platform == 1) return System.Text.Encoding.ASCII.GetString(_data, strings + offset, length);
        }
        return null;
    }

    /// <summary>The best Unicode subtable: format 12 (full Unicode) over format 4 (basic plane).</summary>
    int FindCmap(int cmap)
    {
        int best = -1, bestScore = 0;
        int count = U16(cmap + 2);
        for (int i = 0; i < count; i++)
        {
            int rec = cmap + 4 + i * 8;
            int platform = U16(rec), encoding = U16(rec + 2);
            int sub = cmap + (int)U32(rec + 4);
            int format = U16(sub);
            bool unicode = platform == 0 || (platform == 3 && encoding is 1 or 10);
            if (!unicode || format is not (4 or 12)) continue;
            int score = format == 12 ? 2 : 1;
            if (score > bestScore) (best, bestScore) = (sub, score);
        }
        return best >= 0 ? best : throw new FormatException("The font has no Unicode character map.");
    }

    /// <summary>The glyph for a character, or 0 (the "missing" glyph).</summary>
    public int GlyphIndex(int codepoint)
    {
        int format = U16(_cmap);
        if (format == 12)
        {
            int groups = (int)U32(_cmap + 12);
            int lo = 0, hi = groups - 1;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2, g = _cmap + 16 + mid * 12;
                uint start = U32(g), end = U32(g + 4);
                if (codepoint < start) hi = mid - 1;
                else if (codepoint > end) lo = mid + 1;
                else return (int)(U32(g + 8) + (codepoint - start));
            }
            return 0;
        }
        if (codepoint > 0xFFFF) return 0;
        int segX2 = U16(_cmap + 6);
        int ends = _cmap + 14, starts = ends + segX2 + 2, deltas = starts + segX2, ranges = deltas + segX2;
        for (int i = 0; i < segX2; i += 2)
        {
            int end = U16(ends + i);
            if (codepoint > end) continue;
            int start = U16(starts + i);
            if (codepoint < start) return 0;
            int delta = S16(deltas + i), range = U16(ranges + i);
            if (range == 0) return (codepoint + delta) & 0xFFFF;
            int glyph = U16(ranges + i + range + (codepoint - start) * 2);
            return glyph == 0 ? 0 : (glyph + delta) & 0xFFFF;
        }
        return 0;
    }

    /// <summary>Horizontal advance and left side bearing, in font units.</summary>
    public (int Advance, int LeftBearing) HorizontalMetrics(int glyph)
    {
        if (glyph < _hMetricCount) return (U16(_hmtx + glyph * 4), S16(_hmtx + glyph * 4 + 2));
        int advance = U16(_hmtx + (_hMetricCount - 1) * 4);
        return (advance, S16(_hmtx + _hMetricCount * 4 + (glyph - _hMetricCount) * 2));
    }

    (int Offset, int Length) GlyphLocation(int glyph)
    {
        if (glyph < 0 || glyph >= GlyphCount) return (0, 0);
        int a, b;
        if (_longLoca) { a = (int)U32(_loca + glyph * 4); b = (int)U32(_loca + glyph * 4 + 4); }
        else { a = U16(_loca + glyph * 2) * 2; b = U16(_loca + glyph * 2 + 2) * 2; }
        return (_glyf + a, b - a);
    }

    /// <summary>One closed outline: points in font units (y up) and whether each lies on the curve.</summary>
    public readonly record struct Contour(Vector2[] Points, bool[] OnCurve);

    /// <summary>The glyph's outline contours, with composite glyphs expanded. Empty for spaces.</summary>
    public List<Contour> Outline(int glyph) => Outline(glyph, Matrix3x2.Identity, 0);

    List<Contour> Outline(int glyph, Matrix3x2 transform, int depth)
    {
        var result = new List<Contour>();
        var (o, length) = GlyphLocation(glyph);
        if (length <= 0 || depth > 8) return result;
        int contours = S16(o);
        if (contours >= 0) ReadSimple(o, contours, transform, result);
        else ReadComposite(o, transform, depth, result);
        return result;
    }

    void ReadSimple(int o, int contourCount, Matrix3x2 transform, List<Contour> result)
    {
        var endPoints = new int[contourCount];
        for (int i = 0; i < contourCount; i++) endPoints[i] = U16(o + 10 + i * 2);
        int pointCount = contourCount == 0 ? 0 : endPoints[^1] + 1;
        int p = o + 10 + contourCount * 2;
        p += 2 + U16(p); // skip instructions

        var flags = new byte[pointCount];
        for (int i = 0; i < pointCount;)
        {
            byte f = _data[p++];
            flags[i++] = f;
            if ((f & 8) != 0)
                for (int r = _data[p++]; r > 0 && i < pointCount; r--) flags[i++] = f;
        }

        var xs = new int[pointCount];
        int x = 0;
        for (int i = 0; i < pointCount; i++)
        {
            byte f = flags[i];
            if ((f & 2) != 0) { int d = _data[p++]; x += (f & 16) != 0 ? d : -d; }
            else if ((f & 16) == 0) { x += S16(p); p += 2; }
            xs[i] = x;
        }
        int y = 0;
        var points = new Vector2[pointCount];
        for (int i = 0; i < pointCount; i++)
        {
            byte f = flags[i];
            if ((f & 4) != 0) { int d = _data[p++]; y += (f & 32) != 0 ? d : -d; }
            else if ((f & 32) == 0) { y += S16(p); p += 2; }
            points[i] = Vector2.Transform(new Vector2(xs[i], y), transform);
        }

        int start = 0;
        foreach (int end in endPoints)
        {
            int n = end - start + 1;
            if (n > 1)
            {
                var pts = new Vector2[n];
                var on = new bool[n];
                for (int i = 0; i < n; i++)
                {
                    pts[i] = points[start + i];
                    on[i] = (flags[start + i] & 1) != 0;
                }
                result.Add(new Contour(pts, on));
            }
            start = end + 1;
        }
    }

    void ReadComposite(int o, Matrix3x2 transform, int depth, List<Contour> result)
    {
        int p = o + 10;
        while (true)
        {
            int flags = U16(p), glyph = U16(p + 2);
            p += 4;
            float dx, dy;
            if ((flags & 1) != 0) { dx = S16(p); dy = S16(p + 2); p += 4; }
            else { dx = (sbyte)_data[p]; dy = (sbyte)_data[p + 1]; p += 2; }
            // Point-matching placement (flag 2 off) is rare in text fonts; it's treated as no offset.
            if ((flags & 2) == 0) dx = dy = 0;

            float a = 1, b = 0, c = 0, d = 1;
            static float F2Dot14(short v) => v / 16384f;
            if ((flags & 8) != 0) { a = d = F2Dot14(S16(p)); p += 2; }
            else if ((flags & 0x40) != 0) { a = F2Dot14(S16(p)); d = F2Dot14(S16(p + 2)); p += 4; }
            else if ((flags & 0x80) != 0) { a = F2Dot14(S16(p)); b = F2Dot14(S16(p + 2)); c = F2Dot14(S16(p + 4)); d = F2Dot14(S16(p + 6)); p += 8; }

            var local = new Matrix3x2(a, b, c, d, dx, dy);
            result.AddRange(Outline(glyph, local * transform, depth + 1));
            if ((flags & 0x20) == 0) break;
        }
    }

    /// <summary>
    /// The outline as straight line segments (quadratic curves split into <paramref name="curveSteps"/> pieces),
    /// in font units, y up.
    /// </summary>
    public List<(Vector2 A, Vector2 B)> Segments(int glyph, int curveSteps = 6)
    {
        var segments = new List<(Vector2, Vector2)>();
        foreach (var contour in Outline(glyph)) Flatten(contour, curveSteps, segments);
        return segments;
    }

    static void Flatten(Contour c, int steps, List<(Vector2, Vector2)> segments)
    {
        var pts = c.Points;
        var on = c.OnCurve;
        int n = pts.Length;

        // Start at an on-curve point; with none, at the implied point between the first two off-curve points.
        int first = Array.IndexOf(on, true);
        Vector2 start;
        Vector2? control = null;
        IEnumerable<int> order;
        if (first >= 0)
        {
            start = pts[first];
            order = Enumerable.Range(1, n - 1).Select(k => (first + k) % n);
        }
        else
        {
            start = (pts[0] + pts[1]) * 0.5f;
            control = pts[1];
            order = Enumerable.Range(2, n - 1).Select(k => k % n);
        }

        var current = start;
        foreach (int i in order)
        {
            var p = pts[i];
            if (on[i])
            {
                if (control is { } ctrl) AddCurve(current, ctrl, p, steps, segments);
                else segments.Add((current, p));
                current = p;
                control = null;
            }
            else if (control is { } ctrl)
            {
                var mid = (ctrl + p) * 0.5f; // implied on-curve point between two off-curve points
                AddCurve(current, ctrl, mid, steps, segments);
                current = mid;
                control = p;
            }
            else control = p;
        }

        // Close the contour.
        if (control is { } last) AddCurve(current, last, start, steps, segments);
        else if (current != start) segments.Add((current, start));
    }

    static void AddCurve(Vector2 a, Vector2 ctrl, Vector2 b, int steps, List<(Vector2, Vector2)> segments)
    {
        var prev = a;
        for (int s = 1; s <= steps; s++)
        {
            float t = s / (float)steps, u = 1 - t;
            var p = u * u * a + 2 * u * t * ctrl + t * t * b;
            segments.Add((prev, p));
            prev = p;
        }
    }
}
