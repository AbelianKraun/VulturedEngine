using Vultured;

namespace Vultured.Tests;

public class TextLayoutTests
{
    /// <summary>Every character is half a size wide; a line is exactly one size tall.</summary>
    private sealed class MonospaceFont : IFontMetrics
    {
        public float Ascent => 0.8f;
        public float Descent => 0.2f;
        public float LineGap => 0f;
        public float Advance(char character) => 0.5f;
    }

    private static TextBlock Layout(string text, float maxWidth = float.PositiveInfinity, TextAlign align = TextAlign.Left)
    {
        var block = new TextBlock();
        TextLayout.Layout(block, new MonospaceFont(), text, 10f, maxWidth, align);
        return block;
    }

    private static string LineText(TextBlock block, int line) =>
        new(block.Glyphs.Skip(block.Lines[line].FirstGlyph).Take(block.Lines[line].GlyphCount).Select(g => g.Character).ToArray());

    [Fact]
    public void Measures_width_as_the_sum_of_advances()
    {
        var block = Layout("hello");
        Assert.Equal(25f, block.Width);
        Assert.Equal(10f, block.Height);
        Assert.Equal(25f, TextLayout.MeasureWidth(new MonospaceFont(), "hello", 10f));
    }

    [Fact]
    public void Empty_text_has_no_lines()
    {
        var block = Layout("");
        Assert.Empty(block.Lines);
        Assert.Equal(0f, block.Width);
        Assert.Equal(0f, block.Height);
    }

    [Fact]
    public void Newlines_start_new_lines_and_baselines_step_down()
    {
        var block = Layout("ab\ncde\n\nf");
        Assert.Equal(4, block.Lines.Count);
        Assert.Equal(["ab", "cde", "", "f"], Enumerable.Range(0, 4).Select(i => LineText(block, i)));
        Assert.Equal(15f, block.Width);
        Assert.Equal(40f, block.Height);
        Assert.Equal(8f, block.Glyphs[0].Y);
        Assert.Equal(18f, block.Glyphs[2].Y);
    }

    [Fact]
    public void Wraps_at_spaces_and_drops_the_break()
    {
        // 30 px holds six characters.
        var block = Layout("one two three", maxWidth: 30f);
        Assert.Equal(["one","two","three"], Enumerable.Range(0, block.Lines.Count).Select(i => LineText(block, i)));
        Assert.All(block.Lines, line => Assert.True(line.Width <= 30f));
    }

    [Fact]
    public void Splits_a_word_longer_than_the_limit()
    {
        var block = Layout("abcdefghijkl", maxWidth: 25f); // five characters per line
        Assert.Equal(["abcde", "fghij", "kl"], Enumerable.Range(0, block.Lines.Count).Select(i => LineText(block, i)));
    }

    [Fact]
    public void Long_word_after_a_short_one_moves_down_then_splits()
    {
        var block = Layout("ab cdefghijkl", maxWidth: 25f);
        Assert.Equal(["ab", "cdefg", "hijkl"], Enumerable.Range(0, block.Lines.Count).Select(i => LineText(block, i)));
    }

    [Fact]
    public void Trailing_spaces_do_not_count_towards_the_width()
    {
        var block = Layout("ab   ", maxWidth: 100f);
        Assert.Equal(10f, block.Lines[0].Width);
    }

    [Theory]
    [InlineData(TextAlign.Left, 0f)]
    [InlineData(TextAlign.Center, 35f)]
    [InlineData(TextAlign.Right, 70f)]
    public void Aligns_within_the_given_width(TextAlign align, float expectedX)
    {
        var block = Layout("abcd", maxWidth: 90f, align); // the text is 20 px wide
        Assert.Equal(expectedX, block.Glyphs[0].X);
    }

    [Fact]
    public void Aligns_lines_within_the_widest_line_when_unbounded()
    {
        var block = Layout("abcd\nab", align: TextAlign.Right);
        Assert.Equal(0f, block.Glyphs[0].X);
        Assert.Equal(10f, block.Glyphs[4].X); // "ab" is 10 px narrower than "abcd".
    }

    [Fact]
    public void Spaces_advance_the_pen_but_produce_no_glyph()
    {
        var block = Layout("a b");
        Assert.Equal(2, block.Glyphs.Count);
        Assert.Equal(10f, block.Glyphs[1].X);
    }

    [Fact]
    public void Baked_system_font_has_sane_metrics()
    {
        string path;
        try { path = SystemFonts.FindDefault(); }
        catch (FileNotFoundException) { return; } // Fonts are never bundled: nothing to test without a system font.

        var font = new BakedFont(File.ReadAllBytes(path), [16, 32]);
        Assert.InRange(font.Ascent, 0.5f, 1.2f);
        Assert.True(font.Advance('W') > font.Advance('i'));
        Assert.True(font.TryGetGlyph(font.NearestSizeIndex(30), new('A'), out var glyph));
        Assert.True(glyph.Width > 0 && glyph.U1 <= 1f && glyph.V1 <= 1f);
        Assert.Equal(font.Width * font.Height * 4, font.Pixels.Length);
        Assert.Equal(1, font.NearestSizeIndex(30));
    }
}
