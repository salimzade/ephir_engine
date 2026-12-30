using HarfBuzzSharp;
using Buffer = HarfBuzzSharp.Buffer;

namespace Ephir.Render2D.Text;

/// <summary>One glyph of a shaped line, in em: where it sits relative to the pen and how far the pen moves after it.</summary>
internal readonly record struct ShapedGlyph(int Glyph, float Advance, float OffsetX, float OffsetY);

/// <summary>A shaped line: its glyphs from left to right.</summary>
/// <param name="Width">Total width in em.</param>
/// <param name="End">Where the text ends in reading order, in em (the left edge of the last word in Arabic).</param>
internal sealed record ShapedLine(ShapedGlyph[] Glyphs, float Width, float End);

/// <summary>
/// Turns characters into positioned glyphs with HarfBuzz: kerning, ligatures, joined Arabic letters, accents placed on
/// their letters. Not thread-safe; <see cref="FontAtlas"/> guards it.
/// </summary>
internal sealed class TextShaper
{
    static readonly Language Neutral = new("en"); // fixed, so text looks the same whatever the computer's language is

    readonly HarfBuzzSharp.Font _font;
    readonly float _toEm;
    readonly int _question;
    readonly float _questionAdvance, _tab;

    public unsafe TextShaper(byte[] ttf, TrueTypeFont font)
    {
        // HarfBuzz keeps its own copy. (Blob.FromStream would keep a pointer into an array the garbage collector moves.)
        Blob copy;
        fixed (byte* data = ttf) copy = new Blob((IntPtr)data, ttf.Length, MemoryMode.Duplicate);
        using var blob = copy;
        using var face = new Face(blob, 0);
        _font = new HarfBuzzSharp.Font(face);
        _font.SetFunctionsOpenType();
        _font.SetScale(font.UnitsPerEm, font.UnitsPerEm);
        _toEm = 1f / font.UnitsPerEm;
        _question = font.GlyphIndex('?');
        _questionAdvance = font.HorizontalMetrics(_question).Advance * _toEm;
        _tab = font.HorizontalMetrics(font.GlyphIndex(' ')).Advance * _toEm * 4;
    }

    static uint ScriptOf(int codepoint)
    {
        var script = UnicodeFunctions.Default.GetScript(codepoint);
        return script == Script.Common || script == Script.Inherited || script == Script.Unknown ? 0 : (uint)script;
    }

    public ShapedLine Shape(string line)
    {
        var (runs, _) = BidiRuns.Split(line, ScriptOf);
        var glyphs = new List<ShapedGlyph>(line.Length);
        float pen = 0, end = 0;
        using var buffer = new Buffer();
        foreach (var run in runs)
        {
            float start = pen;
            if (run.IsTab)
            {
                glyphs.Add(new ShapedGlyph(-1, _tab, 0, 0));
                pen += _tab;
            }
            else
            {
                buffer.ClearContents();
                // The whole line is passed as context, so letters still join across the edges of a run.
                buffer.AddUtf16(line, run.Start, run.Length);
                buffer.Direction = run.RightToLeft ? Direction.RightToLeft : Direction.LeftToRight;
                buffer.Language = Neutral;
                buffer.GuessSegmentProperties(); // the script, from the letters
                _font.Shape(buffer);
                var infos = buffer.GetGlyphInfoSpan();
                var positions = buffer.GetGlyphPositionSpan();
                for (int i = 0; i < infos.Length; i++)
                {
                    int glyph = (int)infos[i].Codepoint;
                    var shaped = glyph == 0
                        ? new ShapedGlyph(_question, _questionAdvance, 0, 0) // not in the font
                        : new ShapedGlyph(glyph, positions[i].XAdvance * _toEm, positions[i].XOffset * _toEm, positions[i].YOffset * _toEm);
                    glyphs.Add(shaped);
                    pen += shaped.Advance;
                }
            }
            if (run.Start + run.Length == line.Length) end = run.RightToLeft ? start : pen;
        }
        return new ShapedLine([.. glyphs], pen, end);
    }
}
