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
