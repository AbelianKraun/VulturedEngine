using System.Text;

namespace Vultured;

/// <summary>Font measurements in units of the text size: multiply by the size in pixels.</summary>
public interface IFontMetrics
{
    /// <summary>Distance from the top of a line to its baseline.</summary>
    float Ascent { get; }

    /// <summary>Distance from the baseline to the bottom of a line, positive.</summary>
    float Descent { get; }

    /// <summary>Extra space between the descent of one line and the ascent of the next.</summary>
    float LineGap { get; }

    /// <summary>Horizontal advance of a character.</summary>
    float Advance(char character);

    /// <summary>Extra horizontal advance for <paramref name="left"/> when <paramref name="right"/> follows it, usually negative.</summary>
    float Kerning(char left, char right) => 0f;

    /// <summary>As <see cref="Advance(char)"/>, for any character of Unicode.</summary>
    float Advance(Rune rune) => Advance(rune.IsBmp ? (char)rune.Value : '\uFFFD');

    /// <summary>As <see cref="Kerning(char, char)"/>, for any characters of Unicode.</summary>
    float Kerning(Rune left, Rune right) => left.IsBmp && right.IsBmp ? Kerning((char)left.Value, (char)right.Value) : 0;

    /// <summary>Whether the font can draw the character. Without this, joined Arabic letters keep their separate shapes.</summary>
    bool Has(Rune rune) => false;

    /// <summary>Where the character's shape is around the pen. Without this, combining marks go where the pen is.</summary>
    GlyphBox Box(Rune rune) => default;

    /// <summary>Changes when the same text can lay out in another way than before.</summary>
    int Version => 0;
}

internal static class FontMetrics
{
    /// <summary>The character, or the replacement character for half of a surrogate pair.</summary>
    internal static Rune RuneOf(char character) => Rune.TryCreate(character, out var rune) ? rune : Rune.ReplacementChar;
}

/// <summary>A visible character placed relative to the top left of the text block. <c>Y</c> is its baseline.</summary>
public readonly record struct PlacedGlyph(Rune Rune, float X, float Y)
{
    /// <summary><see cref="Rune"/> as one UTF-16 unit, or the replacement character when it needs two.</summary>
    public char Character => Rune.IsBmp ? (char)Rune.Value : '\uFFFD';
}

/// <param name="Width">Width of the line without its trailing spaces.</param>
public readonly record struct TextLine(int FirstGlyph, int GlyphCount, float Width);

/// <summary>The result of laying out a string: where each glyph goes, and the lines they form.</summary>
public sealed class TextBlock
{
    public List<PlacedGlyph> Glyphs { get; } = [];
    public List<TextLine> Lines { get; } = [];

    /// <summary>Width of the widest line.</summary>
    public float Width { get; internal set; }

    public float Height { get; internal set; }

    internal void Clear()
    {
        Glyphs.Clear();
        Lines.Clear();
        Width = Height = 0;
    }
}

/// <summary>
/// Breaks text into lines and positions its glyphs. Pure computation, no GPU needed. Latin, Greek and Cyrillic, Chinese,
/// Japanese and Korean, Hebrew and Arabic (with Persian and Urdu) are laid out as they are written: combining marks sit on
/// their letter, Arabic letters join, and right-to-left runs are put in visual order. Indic, Thai, Khmer, Burmese, Tibetan and
/// other scripts that reorder or stack letters need rules the engine does not have.
/// </summary>
public static class TextLayout
{
    /// <summary>
    /// Lays out <paramref name="text"/> in pixels. Lines break at <c>'\n'</c> and, when <paramref name="maxWidth"/>
    /// is finite, at spaces, or between Chinese and Japanese characters, so no line is wider than it; a word longer than the
    /// limit is split. A line that begins from right to left starts at the right with <see cref="TextAlign.Left"/>. Alignment is
    /// within <paramref name="maxWidth"/>, or within the widest line when it is infinite.
    /// </summary>
    public static void Layout(TextBlock result, IFontMetrics font, string text, float size,
        float maxWidth = float.PositiveInfinity, TextAlign align = TextAlign.Left)
    {
        result.Clear();
        if (text.Length == 0) return;
        if (!TextShaping.IsSimple(text))
        {
            TextShaping.Layout(result, font, text, size, maxWidth, align);
            return;
        }

        var ranges = new List<(int Start, int End, float Width)>();
        var paragraphStart = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] != '\n') continue;
            WrapParagraph(font, text, paragraphStart, i, size, maxWidth, ranges);
            paragraphStart = i + 1;
        }

        var widest = 0f;
        foreach (var range in ranges) widest = Math.Max(widest, range.Width);
        var boxWidth = float.IsFinite(maxWidth) ? maxWidth : widest;
        var lineHeight = (font.Ascent + font.Descent + font.LineGap) * size;

        for (var line = 0; line < ranges.Count; line++)
        {
            var (start, end, width) = ranges[line];
            var x = align switch
            {
                TextAlign.Center => (boxWidth - width) / 2,
                TextAlign.Right => boxWidth - width,
                _ => 0f,
            };
            var baseline = font.Ascent * size + line * lineHeight;
            var first = result.Glyphs.Count;
            for (var i = start; i < end; i++)
            {
                if (text[i] != ' ' && text[i] != '\r') result.Glyphs.Add(new PlacedGlyph(new Rune(text[i]), x, baseline));
                x += Advance(font, text, i, end, size);
            }
            result.Lines.Add(new TextLine(first, result.Glyphs.Count - first, width));
        }
        result.Width = widest;
        result.Height = ranges.Count * lineHeight;
    }

    /// <summary>Width of the widest line of <paramref name="text"/>.</summary>
    public static float MeasureWidth(IFontMetrics font, string text, float size, float maxWidth = float.PositiveInfinity)
    {
        var block = new TextBlock();
        Layout(block, font, text, size, maxWidth);
        return block.Width;
    }

    /// <summary>
    /// X of each caret position in a single line: <c>offsets[i]</c> is where character <c>i</c> starts, as
    /// <see cref="Layout"/> places it, and <c>offsets[text.Length]</c> is the end of the line. Returns text.Length + 1 values,
    /// which go down along right-to-left text.
    /// </summary>
    public static float[] CaretOffsets(IFontMetrics font, string text, float size)
    {
        if (!TextShaping.IsSimple(text)) return TextShaping.CaretOffsets(font, text, size);
        var offsets = new float[text.Length + 1];
        for (var i = 0; i < text.Length; i++) offsets[i + 1] = offsets[i] + Advance(font, text, i, text.Length, size);
        return offsets;
    }

    /// <summary>
    /// The stretches of a single line that the characters from <paramref name="start"/> to <paramref name="end"/> cover, from
    /// left to right: one, or more where text of both directions meets.
    /// </summary>
    public static IReadOnlyList<(float Left, float Right)> SelectionSpans(IFontMetrics font, string text, float size, int start, int end)
    {
        if (start >= end) return [];
        if (!TextShaping.IsSimple(text)) return TextShaping.SelectionSpans(font, text, size, start, end);
        var offsets = CaretOffsets(font, text, size);
        return [(offsets[start], offsets[end])];
    }

    private static float Advance(IFontMetrics font, char c, float size) => c == '\r' ? 0 : font.Advance(c) * size;

    /// <summary>Advance of <c>text[i]</c> plus its kerning with the next character, when that is still inside the range ending at <paramref name="end"/>.</summary>
    private static float Advance(IFontMetrics font, string text, int i, int end, float size)
    {
        var advance = Advance(font, text[i], size);
        return i + 1 < end && text[i] != '\r' && text[i + 1] != '\r' ? advance + font.Kerning(text[i], text[i + 1]) * size : advance;
    }

    /// <summary>Splits one paragraph (no newlines) into ranges of the text, each with its width.</summary>
    private static void WrapParagraph(IFontMetrics font, string text, int start, int end, float size, float maxWidth,
        List<(int Start, int End, float Width)> ranges)
    {
        var lineStart = start;
        var pen = 0f;       // Width from lineStart up to the current character.
        var lastSpace = -1; // Index of the last space in the current line.
        for (var i = start; i < end; i++)
        {
            var c = text[i];
            var advance = Advance(font, text, i, end, size);
            if (c != ' ' && i > lineStart && pen + advance > maxWidth)
            {
                // Break at the last space when there is one; otherwise split the word here.
                var breakAt = lastSpace > lineStart ? lastSpace : i;
                ranges.Add((lineStart, breakAt, TrimmedWidth(font, text, lineStart, breakAt, size)));
                lineStart = breakAt == i ? i : breakAt + 1;
                lastSpace = -1;
                pen = 0;
                for (var j = lineStart; j < i; j++) pen += Advance(font, text, j, end, size);
                // After moving to the next line the character may still not fit: look at it again.
                if (breakAt != i)
                {
                    i--;
                    continue;
                }
            }
            if (c == ' ') lastSpace = i;
            pen += advance;
        }
        ranges.Add((lineStart, end, TrimmedWidth(font, text, lineStart, end, size)));
    }

    /// <summary>Width of a range ignoring the spaces at its end, which are not visible.</summary>
    private static float TrimmedWidth(IFontMetrics font, string text, int start, int end, float size)
    {
        while (end > start && text[end - 1] == ' ') end--;
        var width = 0f;
        for (var i = start; i < end; i++) width += Advance(font, text, i, end, size);
        return width;
    }
}
