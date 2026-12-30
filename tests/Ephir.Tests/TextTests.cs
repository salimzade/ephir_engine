using System.Numerics;
using Ephir.Platform;
using Ephir.Render2D.Text;
using Xunit;

namespace Ephir.Tests;

public class TextTests
{
    static readonly Lazy<FontAtlas> Atlas = new(() =>
        FontAtlas.Build(FontAtlas.DefaultFontData, "ABHIOWabcdefghijklmnopqrstuvwxyz ?.Жж".Select(c => (int)c), pixelSize: 32));

    [Fact]
    public void Built_in_font_parses_with_latin_and_cyrillic_glyphs()
    {
        var font = new TrueTypeFont(FontAtlas.DefaultFontData);
        Assert.Equal("Noto Sans", font.FamilyName);
        Assert.True(font.UnitsPerEm > 0);
        Assert.True(font.Ascender > 0 && font.Descender < 0);
        Assert.NotEqual(0, font.GlyphIndex('A'));
        Assert.NotEqual(0, font.GlyphIndex('Ж'));
        Assert.Equal(0, font.GlyphIndex(0xE000)); // private use: not in the font
        Assert.NotEmpty(font.Segments(font.GlyphIndex('O')));
    }

    [Fact]
    public void Atlas_holds_a_distance_field_inside_out_and_on_the_edge()
    {
        var atlas = Atlas.Value;
        Assert.True(atlas.TryGetGlyph('I', out var glyph) && glyph.HasImage);
        var info = atlas.Glyphs['I'];
        Assert.Equal(glyph, info);

        // Sample one row through the middle of the "I" quad: low outside, high in the stem, crossing 0.5 at the edges.
        var quad = atlas.Layout("I", atlas.PixelSize).Quads.Single();
        int y = (int)((quad.UvMin.Y + quad.UvMax.Y) * 0.5f * atlas.Height);
        int x0 = (int)(quad.UvMin.X * atlas.Width), x1 = (int)(quad.UvMax.X * atlas.Width);
        var row = Enumerable.Range(x0, x1 - x0).Select(x => atlas.Pixels[y * atlas.Width + x]).ToArray();
        Assert.True(row[0] < 100, $"outside {row[0]}");
        Assert.True(row.Max() > 150, $"inside {row.Max()}");
        Assert.Contains(row, v => v is > 100 and < 160);
    }

    [Fact]
    public void Missing_characters_fall_back_to_question_mark()
    {
        var atlas = Atlas.Value;
        Assert.True(atlas.TryGetGlyph('Ω', out var omega));
        Assert.Equal(atlas.Glyphs['?'], omega);
    }

    [Fact]
    public void Measure_scales_with_size_and_counts_lines()
    {
        var atlas = Atlas.Value;
        float w = atlas.MeasureLine("Hello", 20);
        Assert.Equal(w * 2, atlas.MeasureLine("Hello", 40), 3);
        var two = atlas.Measure("ab\ncd", 20);
        Assert.Equal(2 * atlas.LineHeight * 20, two.Y, 3);
    }

    [Fact]
    public void Wrapping_breaks_at_spaces_and_keeps_lines_within_the_width()
    {
        var atlas = Atlas.Value;
        float max = atlas.MeasureLine("hello world", 20) * 0.7f;
        var lines = atlas.WrapLines("hello world again", 20, max);
        Assert.True(lines.Count >= 2);
        Assert.Equal("hello", lines[0]);
        Assert.All(lines, l => Assert.True(atlas.MeasureLine(l, 20) <= max + 0.01f || !l.Contains(' ')));
        Assert.Equal(lines.Count, atlas.Layout("hello world again", 20, max).LineCount);
    }

    [Fact]
    public void Alignment_moves_short_lines_within_the_block()
    {
        var atlas = Atlas.Value;
        const string text = "WWWW\nI";
        float left = atlas.Layout(text, 20, align: TextAlign.Left).Quads.Last().Min.X;
        float center = atlas.Layout(text, 20, align: TextAlign.Center).Quads.Last().Min.X;
        float right = atlas.Layout(text, 20, align: TextAlign.Right).Quads.Last().Min.X;
        Assert.True(left < center && center < right);
        Assert.Equal((right - left) / 2, center - left, 1);
    }

    [Fact]
    public void Spaces_advance_without_a_quad()
    {
        var atlas = Atlas.Value;
        var spaced = atlas.Layout("a b", 20);
        var tight = atlas.Layout("ab", 20);
        Assert.Equal(2, spaced.Quads.Count);
        Assert.True(atlas.TryGetGlyph(' ', out var space));
        Assert.Equal(space.Advance * 20, spaced.Quads[1].Min.X - tight.Quads[1].Min.X, 2);
    }

    static FontAtlas Arabic() => FontAtlas.Build(
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "../../../Data/NotoSansArabic-Regular.ttf")), "?".Select(c => (int)c), pixelSize: 24);

    [Fact]
    public void Kerning_pulls_letter_pairs_together()
    {
        var atlas = Atlas.Value;
        Assert.True(atlas.MeasureLine("AV", 100) < atlas.MeasureLine("A", 100) + atlas.MeasureLine("V", 100) - 1);
        Assert.Equal(atlas.MeasureLine("HH", 100), atlas.MeasureLine("H", 100) * 2, 2);
    }

    [Fact]
    public void Arabic_letters_join_and_change_shape()
    {
        var atlas = Arabic();
        // Joined forms of beh are narrower than three separate ones.
        Assert.True(atlas.MeasureLine("ببب", 100) < atlas.MeasureLine("ب", 100) * 3 - 5);
        Assert.True(atlas.MeasureLine("لا", 100) < atlas.MeasureLine("ل", 100) + atlas.MeasureLine("ا", 100) - 5);
        // Heh looks different at the start, in the middle and at the end of a word.
        Assert.Equal(3, atlas.Layout("ههه", 100).Quads.Select(q => q.UvMin).Distinct().Count());
    }

    [Fact]
    public void Fonts_survive_garbage_collection()
    {
        // HarfBuzz is native code: it must not depend on managed memory that moves or goes away.
        var fonts = Enumerable.Range(0, 4).Select(_ => FontAtlas.Build(FontAtlas.DefaultFontData.ToArray(), "?"u8.ToArray().Select(b => (int)b), pixelSize: 16)).ToArray();
        float width = Atlas.Value.MeasureLine("AVATAR", 100);
        for (int round = 0; round < 5; round++)
        {
            var noise = Enumerable.Range(0, 200).Select(i => new byte[10_000 + i]).ToArray();
            foreach (var n in noise) n.AsSpan().Fill(0xAB);
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            foreach (var f in fonts) Assert.Equal(width, f.MeasureLine("AVATAR" + new string(' ', round), 100) - f.MeasureLine(new string(' ', round), 100), 1);
        }
    }

    [Fact]
    public void Right_to_left_text_ends_on_the_left()
    {
        var atlas = Arabic();
        var layout = atlas.Layout("سلام", 40);
        Assert.Equal(0, layout.EndX, 3);
        Assert.True(layout.Size.X > 0);
    }

    [Theory]
    [InlineData("abc", "abc")]
    [InlineData("abc אבג def", "abc |<אבג| def")]
    [InlineData("אבג 123 דה", "<\u0020דה|123|<אבג\u0020")]
    [InlineData("אבג abc", "abc|<אבג\u0020")]
    [InlineData("x 12 y", "x 12 y")]
    [InlineData("אב 3.5%", "3.5%|<אב\u0020")]
    public void Mixed_directions_are_put_in_visual_order(string text, string expected)
    {
        var (runs, _) = BidiRuns.Split(text, _ => 0);
        Assert.Equal(expected, string.Join("|", runs.Select(r => (r.RightToLeft ? "<" : "") + text.Substring(r.Start, r.Length))));
    }

    [Fact]
    public void Characters_outside_the_first_set_are_added_when_used()
    {
        var atlas = FontAtlas.Build(FontAtlas.DefaultFontData, "?A".Select(c => (int)c), pixelSize: 32);
        int version = atlas.Version, height = atlas.Height;
        var before = atlas.Layout("A", 32);
        var all = atlas.Layout(string.Concat(Enumerable.Range(0x410, 64).Select(c => (char)c)) + "ΩΨΣЉЊabcdefghijklmnopqrstuvwxyz", 32);
        Assert.True(atlas.Version > version);
        Assert.True(atlas.Height > height, "the atlas grows");
        Assert.All(all.Quads, q => Assert.InRange(q.UvMax.Y, 0, 1));

        // The old layout points at the same texels once its height is taken into account.
        var after = atlas.Layout("A", 32);
        Assert.Equal(after.Quads[0].UvMin.Y * after.AtlasHeight, before.Quads[0].UvMin.Y * before.AtlasHeight, 2);
        Assert.Equal(after.Quads[0].Max, before.Quads[0].Max);
    }

    [Fact]
    public void Typed_text_lasts_one_frame()
    {
        var input = new Input();
        input.BeginFrame();
        input.SimulateText("Hé");
        input.EndFrame();
        Assert.Equal("Hé", input.TypedText);
        input.BeginFrame();
        input.EndFrame();
        Assert.Equal("", input.TypedText);
    }

    [Fact]
    public void Unscaled_delta_time_defaults_to_delta_time_and_can_differ()
    {
        var t = new GameTime(0.016f, 1, 1, 60);
        Assert.Equal(0.016f, t.UnscaledDeltaTime);
        var paused = t with { DeltaTime = 0 };
        Assert.Equal(0f, paused.DeltaTime);
        Assert.Equal(0.016f, paused.UnscaledDeltaTime);
    }
}
