using System.Text;

namespace Vultured.Tests;

/// <summary>Text beyond Latin letters in a row: other scripts, marks, both directions, and fonts that stand in for one another.</summary>
public sealed class WideTextTests
{
    private static readonly byte[] Inter = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", "Inter-Regular.ttf"));

    /// <summary>A font with every character half as wide as the text is tall, except marks, which have no width.</summary>
    private sealed class EveryCharacter(Func<int, bool>? has = null) : IFontMetrics
    {
        public float Ascent => 0.8f;
        public float Descent => 0.2f;
        public float LineGap => 0;
        public float Advance(char character) => Advance(new Rune(character));
        public float Advance(Rune rune) => Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.NonSpacingMark ? 0 : 0.5f;
        public bool Has(Rune rune) => has?.Invoke(rune.Value) ?? true;
        public GlyphBox Box(Rune rune) => Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.NonSpacingMark ? new(-0.1f, 0.5f, 0, 0.6f) : new(0.05f, 0, 0.45f, 0.7f);
    }

    /// <summary>The characters of the first line in the order they are seen, from the left.</summary>
    private static string Seen(string text, IFontMetrics? font = null, float width = float.PositiveInfinity) => string.Concat(Lines(text, font, width)[0]);

    private static string[] Lines(string text, IFontMetrics? font = null, float width = float.PositiveInfinity)
    {
        var block = new TextBlock();
        TextLayout.Layout(block, font ?? new EveryCharacter(), text, 1, width);
        return [.. block.Lines.Select(line => string.Concat(block.Glyphs.GetRange(line.FirstGlyph, line.GlyphCount).Select(glyph => glyph.Rune.ToString())))];
    }

    private static string Codes(string text) => string.Join(' ', text.EnumerateRunes().Select(rune => rune.Value.ToString("X4")));

    [Fact]
    public void Arabic_letters_join_and_run_from_the_right()
    {
        // Beh, yeh, teh: a letter that joins at both ends takes its first, middle and last shape.
        Assert.Equal("FE96 FEF4 FE91", Codes(Seen("\u0628\u064A\u062A")));
        // Dal joins only to the letter before it, so beh after it starts again.
        Assert.Equal("FE8F FEAA FE91", Codes(Seen("\u0628\u062F\u0628")));
        // Lam and alef are written as one letter, here after another one.
        Assert.Equal("FEFC FEB3", Codes(Seen("\u0633\u0644\u0627")));
        // Persian: peh and gaf come from another part of Unicode.
        Assert.Equal("FB93 FB58", Codes(Seen("\u067E\u06AF")));
    }

    [Fact]
    public void Letters_keep_their_plain_shape_in_a_font_without_the_joined_ones() =>
        Assert.Equal("062A 064A 0628", Codes(Seen("\u0628\u064A\u062A", new EveryCharacter(code => code < 0xFB50))));

    [Theory]
    [InlineData("\u05D0\u05D1\u05D2", "\u05D2\u05D1\u05D0")]
    [InlineData("abc \u05D0\u05D1\u05D2 def", "abc\u05D2\u05D1\u05D0def")]
    // Numbers and Latin words inside keep their own direction, and brackets turn round.
    [InlineData("\u05D0\u05D1 123 (ab) \u05D2", "\u05D2(ab)123\u05D1\u05D0")]
    [InlineData("\u05D0\u05D1!", "!\u05D1\u05D0")]
    [InlineData("a!", "a!")]
    [InlineData("\u05D0 1,234.5", "1,234.5\u05D0")]
    [InlineData("\u05D0-5%", "5%-\u05D0")]
    public void Both_directions_share_a_line(string text, string seen) => Assert.Equal(seen, Seen(text));

    [Fact]
    public void A_right_to_left_line_starts_at_the_right_of_its_box()
    {
        var block = new TextBlock();
        TextLayout.Layout(block, new EveryCharacter(), "\u05D0\u05D1", 1, 10);
        Assert.Equal([9f, 9.5f], block.Glyphs.Select(glyph => glyph.X));
        TextLayout.Layout(block, new EveryCharacter(), "\u05D0\u05D1", 1);
        Assert.Equal(0, block.Glyphs[0].X);
    }

    [Fact]
    public void Lines_of_a_right_to_left_text_are_read_from_the_top()
    {
        var lines = Lines("\u05D0\u05D0 \u05D1\u05D1 \u05D2\u05D2", width: 2.6f);
        Assert.Equal(["\u05D1\u05D1\u05D0\u05D0", "\u05D2\u05D2"], lines);
    }

    [Fact]
    public void Marks_join_their_letter_or_sit_on_it()
    {
        // e and an acute accent are one character; x has none with a tilde.
        Assert.Equal("\u00E9", Seen("e\u0301"));
        var block = new TextBlock();
        TextLayout.Layout(block, new EveryCharacter(), "x\u0303y", 1);
        Assert.Equal(["x", "\u0303", "y"], block.Glyphs.Select(glyph => glyph.Rune.ToString()));
        Assert.Equal(1, block.Width);
        // The mark is over the middle of its letter and clear of it.
        Assert.Equal(0.25f - -0.05f, block.Glyphs[1].X, 3);
        Assert.True(block.Glyphs[1].Y < block.Glyphs[0].Y - 0.2f, "The mark is above the letter.");
        // Hangul letters make a syllable.
        Assert.Equal("\uD55C", Seen("\u1112\u1161\u11AB"));
    }

    [Fact]
    public void Chinese_and_Japanese_lines_break_between_characters_but_not_before_a_full_stop()
    {
        Assert.Equal(["日本", "語の", "文章"], Lines("日本語の文章", width: 1));
        Assert.Equal(["日", "本。", "語"], Lines("日本。語", width: 1));
        Assert.Equal(["新しい", "game"], Lines("新しいgame", width: 2));
    }

    [Fact]
    public void A_character_outside_the_basic_plane_is_one_glyph()
    {
        var block = new TextBlock();
        TextLayout.Layout(block, new EveryCharacter(), "a\U00020BB7b", 1);
        Assert.Equal([0x61, 0x20BB7, 0x62], block.Glyphs.Select(glyph => glyph.Rune.Value));
        Assert.Equal(1.5f, block.Width);
    }

    [Fact]
    public void A_font_draws_accents_Greek_and_Cyrillic_that_were_never_baked()
    {
        using var font = new BakedFont(Inter, [16], new() { UseSystemFonts = false });
        foreach (var letter in "éłőşΩθЖщ€")
        {
            Assert.True(font.TryGetGlyph(0, new(letter), out var glyph) && glyph.Width > 2, $"'{letter}' is drawn.");
            Assert.NotEqual(font.Advance('?'), font.Advance(letter));
        }
        Assert.False(font.Has(new('語')));
        // The question mark stands for what no font has.
        Assert.Equal(font.Advance('?'), font.Advance(new Rune('語')));
    }

    [Fact]
    public void Fonts_stand_in_for_one_another_in_their_order_and_a_removed_one_no_longer_does()
    {
        var fallbacks = new FontFallbacks { UseSystemFonts = false };
        using var font = new BakedFont(Inter, [16], fallbacks);
        var icon = Enum.GetValues<Editor.EditorIcon>().Select(value => new Rune((int)value)).First(rune => !font.Has(rune));
        var version = font.Version;
        fallbacks.Add("icons", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", "lucide.ttf")));
        fallbacks.Add("inter", Inter);
        Assert.True(font.Has(icon) && font.TryGetGlyph(0, icon, out var glyph) && glyph.Width > 2);
        Assert.NotEqual(version, font.Version);
        Assert.Equal(("icons", "inter"), (fallbacks.Find(icon.ToString()), fallbacks.Find("Ж")));
        fallbacks.Remove("icons");
        Assert.False(font.Has(icon));
        Assert.Throws<InvalidDataException>(() => fallbacks.Add("no font", [1, 2, 3]));
    }

    [Fact]
    public void Glyph_pages_take_thousands_of_characters_and_make_room_for_more()
    {
        using var font = new BakedFont(Inter, [64], new() { UseSystemFonts = false });
        var drawn = 0;
        for (var round = 0; round < 40; round++)
        {
            // Text that is on the screen for a while is still there after others came and went.
            font.BeginFrame();
            for (var code = 0x100; code < 0x530; code++)
                if (Rune.TryCreate(code, out var rune) && font.Has(rune) && font.TryGetGlyph(0, rune, out _)) drawn++;
        }
        Assert.True(drawn > 40 * 500, $"Drew {drawn}.");
        Assert.InRange(font.Pages.Count(), 1, 8);
    }

    [Fact]
    public void The_caret_and_the_selection_follow_the_direction_of_each_run()
    {
        var font = new EveryCharacter();
        // ab אב: the caret walks right over ab, then from the right edge back over the Hebrew letters.
        var offsets = TextLayout.CaretOffsets(font, "ab\u05D0\u05D1", 1);
        Assert.Equal([0f, 0.5f, 2, 1.5f, 1], offsets);
        // From b to alef: two stretches that do not touch.
        Assert.Equal([(0.5f, 1f), (1.5f, 2f)], TextLayout.SelectionSpans(font, "ab\u05D0\u05D1", 1, 1, 3));
    }
}
