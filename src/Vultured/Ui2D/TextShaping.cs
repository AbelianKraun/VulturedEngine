using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Vultured;

/// <summary>
/// Lays out text that is not one simple letter after another: combining marks, Arabic joining, both directions in one line,
/// characters outside the basic plane, and line breaks between Chinese and Japanese characters.
/// </summary>
internal static class TextShaping
{
    /// <summary>A combining mark, moved from the pen position of its letter. Y points down.</summary>
    private readonly record struct Mark(Rune Rune, float X, float Y);

    /// <summary>What stays together in a line: a letter with its marks. The measures are for a text size of 1.</summary>
    private sealed class Unit
    {
        public required Rune Rune { get; set; }
        /// <summary>Where its characters start in the text, one for each it stands for; marks are left out.</summary>
        public required List<int> Starts { get; init; }
        public required int End { get; set; }
        public TextDirection.Kind Kind { get; init; }
        public byte Level { get; set; }
        public float Advance { get; set; }
        public List<Mark>? Marks { get; set; }
        public bool IsHidden { get; init; }
        public bool IsSpace => Rune.Value == ' ';
        public float X { get; set; }
    }

    /// <summary>
    /// Whether every character is drawn on its own from left to right, as in Latin, Greek, Cyrillic, punctuation and symbols.
    /// </summary>
    internal static bool IsSimple(string text)
    {
        foreach (var c in text)
            if (c >= 0x0300 && !(c is >= (char)0x0370 and <= (char)0x0482 or >= (char)0x048A and <= (char)0x058F or >= (char)0x1E00 and <= (char)0x1FFF
                or >= (char)0x2010 and <= (char)0x2027 or >= (char)0x2030 and <= (char)0x205E or >= (char)0x20A0 and <= (char)0x20CF or >= (char)0x2100 and <= (char)0x2BFF))
                return false;
        return true;
    }

    private const int MostLayouts = 256;
    /// <summary>The last layouts of each font. A GUI lays the same text out several times in every frame.</summary>
    private static readonly ConditionalWeakTable<IFontMetrics, Dictionary<(string Text, float Size, float MaxWidth, TextAlign Align, int Version), TextBlock>> Layouts = [];

    internal static void Layout(TextBlock result, IFontMetrics font, string text, float size, float maxWidth, TextAlign align)
    {
        var known = Layouts.GetOrCreateValue(font);
        var key = (text, size, maxWidth, align, font.Version);
        TextBlock? block;
        lock (known) known.TryGetValue(key, out block);
        if (block is null)
        {
            Shape(block = new(), font, text, size, maxWidth, align);
            lock (known)
            {
                if (known.Count >= MostLayouts) known.Clear();
                known[key] = block;
            }
        }
        result.Glyphs.AddRange(block.Glyphs);
        result.Lines.AddRange(block.Lines);
        (result.Width, result.Height) = (block.Width, block.Height);
    }

    private static void Shape(TextBlock result, IFontMetrics font, string text, float size, float maxWidth, TextAlign align)
    {
        var lines = new List<(List<Unit> Units, int Start, int End, float Width, int Direction)>();
        var start = 0;
        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && text[i] != '\n') continue;
            var units = Shape(font, text, start, i, out var direction);
            Wrap(units, size, maxWidth, (from, to) =>
            {
                while (to > from && units[to - 1].IsSpace) to--;
                lines.Add((units, from, to, Place(units, from, to, direction) * size, direction));
            });
            start = i + 1;
        }

        var widest = 0f;
        foreach (var line in lines) widest = Math.Max(widest, line.Width);
        var boxWidth = float.IsFinite(maxWidth) ? maxWidth : widest;
        var lineHeight = (font.Ascent + font.Descent + font.LineGap) * size;
        for (var index = 0; index < lines.Count; index++)
        {
            var (units, from, to, width, direction) = lines[index];
            var x = align switch
            {
                TextAlign.Center => (boxWidth - width) / 2,
                TextAlign.Right => boxWidth - width,
                _ when direction == 1 => boxWidth - width, // Where a right-to-left line begins.
                _ => 0f,
            };
            var baseline = font.Ascent * size + index * lineHeight;
            var first = result.Glyphs.Count;
            foreach (var unit in units.GetRange(from, to - from).OrderBy(unit => unit.X))
            {
                if (unit.IsHidden || unit.IsSpace) continue;
                result.Glyphs.Add(new PlacedGlyph(unit.Rune, x + unit.X * size, baseline));
                foreach (var mark in unit.Marks ?? [])
                    result.Glyphs.Add(new PlacedGlyph(mark.Rune, x + (unit.X + mark.X) * size, baseline + mark.Y * size));
            }
            result.Lines.Add(new TextLine(first, result.Glyphs.Count - first, width));
        }
        result.Width = widest;
        result.Height = lines.Count * lineHeight;
    }

    /// <summary>The left and right edges of each character in a single line, and the direction it runs in.</summary>
    private static (float Left, float Right, bool Reversed)[] Characters(IFontMetrics font, string text, float size)
    {
        var units = Shape(font, text, 0, text.Length, out var direction);
        Place(units, 0, units.Count, direction);
        var edges = new (float, float, bool)[text.Length];
        foreach (var unit in units)
        {
            var reversed = (unit.Level & 1) != 0;
            var (left, right) = (unit.X * size, (unit.X + unit.Advance) * size);
            // Letters drawn as one share its width. What has no width of its own, such as a mark, is at the far end.
            var share = (right - left) / unit.Starts.Count;
            for (var i = unit.Starts[0]; i < unit.End; i++)
            {
                var place = unit.Starts.IndexOf(i);
                edges[i] = place < 0 ? reversed ? (left, left, true) : (right, right, false)
                    : reversed ? (right - (place + 1) * share, right - place * share, true) : (left + place * share, left + (place + 1) * share, false);
            }
        }
        return edges;
    }

    internal static float[] CaretOffsets(IFontMetrics font, string text, float size)
    {
        var edges = Characters(font, text, size);
        var offsets = new float[text.Length + 1];
        for (var i = 0; i < edges.Length; i++) offsets[i] = edges[i].Reversed ? edges[i].Right : edges[i].Left;
        offsets[^1] = edges[^1].Reversed ? edges[^1].Left : edges[^1].Right;
        return offsets;
    }

    internal static List<(float Left, float Right)> SelectionSpans(IFontMetrics font, string text, float size, int start, int end)
    {
        var spans = new List<(float Left, float Right)>();
        foreach (var (left, right, _) in Characters(font, text, size)[start..end].Where(edge => edge.Right > edge.Left).OrderBy(edge => edge.Left))
            if (spans.Count > 0 && left - spans[^1].Right < 0.01f) spans[^1] = (spans[^1].Left, right);
            else spans.Add((left, right));
        return spans;
    }

    /// <summary>Turns a paragraph into units in the order it is read.</summary>
    /// <param name="direction">0 when the paragraph runs from left to right and 1 when from right to left.</param>
    private static List<Unit> Shape(IFontMetrics font, string text, int start, int end, out int direction)
    {
        var units = new List<Unit>();
        for (var i = start; i < end;)
        {
            if (Rune.DecodeFromUtf16(text.AsSpan(i, end - i), out var rune, out var length) != System.Buffers.OperationStatus.Done) length = 1;
            var kind = TextDirection.KindOf(rune);
            if (units.Count > 0 && units[^1] is { IsHidden: false, IsSpace: false } last)
            {
                if (Compose(last, rune) is { } composed && font.Has(composed))
                {
                    last.Rune = composed;
                    last.End = i += length;
                    continue;
                }
                if (kind == TextDirection.Kind.Mark)
                {
                    if (!IsVariationSelector(rune)) (last.Marks ??= []).Add(new(rune, 0, 0));
                    last.End = i += length;
                    continue;
                }
            }
            units.Add(new() { Rune = rune, Starts = [i], End = i + length, Kind = kind, IsHidden = rune.Value is '\r' or 0x200E or 0x200F or 0x061C || kind == TextDirection.Kind.Ignored || IsVariationSelector(rune) });
            i += length;
        }

        var levels = new byte[units.Count];
        direction = TextDirection.Resolve(units.Select(unit => unit.Kind).ToArray(), levels);
        for (var i = 0; i < units.Count; i++) units[i].Level = levels[i];
        Join(font, units);

        for (var i = 0; i < units.Count; i++)
        {
            var unit = units[i];
            if (unit.IsHidden) continue;
            if ((unit.Level & 1) != 0 && TextDirection.Mirror(unit.Rune.Value) is var mirrored && mirrored != unit.Rune.Value) unit.Rune = new(mirrored);
            unit.Advance = font.Advance(unit.Rune);
            if (unit.Marks is not null) PlaceMarks(font, unit);
            if (i > 0 && !units[i - 1].IsHidden && (unit.Level & 1) == 0 && units[i - 1].Level == unit.Level)
                units[i - 1].Advance += font.Kerning(units[i - 1].Rune, unit.Rune);
        }
        return units;
    }

    private static bool IsVariationSelector(Rune rune) => rune.Value is >= 0xFE00 and <= 0xFE0F or >= 0xE0100 and <= 0xE01EF;

    /// <summary>The one character that stands for a letter and what follows it, or null.</summary>
    private static Rune? Compose(Unit unit, Rune next)
    {
        if (unit.Marks is not null) return null;
        var (first, second) = (unit.Rune.Value, next.Value);
        // Korean letters stack into syllables by a formula.
        if (first is >= 0x1100 and <= 0x1112 && second is >= 0x1161 and <= 0x1175) return new(0xAC00 + ((first - 0x1100) * 21 + second - 0x1161) * 28);
        if (first is >= 0xAC00 and <= 0xD7A3 && (first - 0xAC00) % 28 == 0 && second is > 0x11A7 and <= 0x11C2) return new(first + second - 0x11A7);
        if (Rune.GetUnicodeCategory(next) != UnicodeCategory.NonSpacingMark) return null;
        string joined;
        try { joined = $"{unit.Rune}{next}".Normalize(NormalizationForm.FormC); }
        catch (Exception error) when (error is PlatformNotSupportedException or ArgumentException) { return null; } // The mark is placed by hand then.
        return Rune.DecodeFromUtf16(joined, out var composed, out var length) == System.Buffers.OperationStatus.Done && length == joined.Length ? composed : null;
    }

    /// <summary>Gives Arabic letters the shape that joins them to their neighbours, where the font has it.</summary>
    private static void Join(IFontMetrics font, List<Unit> units)
    {
        var shapes = new Dictionary<Unit, ArabicJoining.Forms>();
        for (var i = 0; i < units.Count; i++)
        {
            if (units[i].Rune.Value == ArabicJoining.Lam && i + 1 < units.Count && ArabicJoining.TryLamAlef(units[i + 1].Rune.Value, out var pair) && font.Has(new(pair.Isolated)) && font.Has(new(pair.Final)))
            {
                units[i].Starts.AddRange(units[i + 1].Starts);
                units[i].End = units[i + 1].End;
                if (units[i + 1].Marks is { } marks) (units[i].Marks ??= []).AddRange(marks);
                units.RemoveAt(i + 1);
                shapes.Add(units[i], pair);
            }
            else if (ArabicJoining.TryGet(units[i].Rune.Value, out var forms)) shapes.Add(units[i], forms);
        }
        if (shapes.Count == 0) return;
        var joined = new List<(Unit Unit, Rune Rune)>();
        for (var i = 0; i < units.Count; i++)
        {
            if (!shapes.TryGetValue(units[i], out var forms)) continue;
            var before = i > 0 && (IsConnector(units[i - 1]) || shapes.TryGetValue(units[i - 1], out var previous) && previous.JoinsNext);
            var after = forms.JoinsNext && i + 1 < units.Count && (IsConnector(units[i + 1]) || shapes.ContainsKey(units[i + 1]));
            var shape = (before, after) switch { (true, true) => forms.Medial, (true, false) => forms.Final, (false, true) => forms.Initial, _ => forms.Isolated };
            if (font.Has(new(shape))) joined.Add((units[i], new(shape)));
        }
        foreach (var (unit, rune) in joined) unit.Rune = rune;

        static bool IsConnector(Unit unit) => unit.Rune.Value is ArabicJoining.Tatweel or ArabicJoining.ZeroWidthJoiner;
    }

    /// <summary>
    /// Centres the marks on their letter and moves them clear of it and of each other. Fonts have better places in tables that
    /// need a full shaping engine to read.
    /// </summary>
    private static void PlaceMarks(IFontMetrics font, Unit unit)
    {
        const float gap = 0.02f;
        var letter = font.Box(unit.Rune);
        var (top, bottom) = (letter.Top, letter.Bottom);
        for (var i = 0; i < unit.Marks!.Count; i++)
        {
            var rune = unit.Marks[i].Rune;
            var box = font.Box(rune);
            if (box.IsEmpty || letter.IsEmpty) continue;
            var x = letter.CenterX - box.CenterX;
            var up = 0f;
            // Strokes through a letter, and the points inside Hebrew letters, stay where they are drawn.
            if (rune.Value is not (>= 0x0334 and <= 0x0338 or 0x05BC or >= 0x20D2 and <= 0x20D3))
            {
                if (box.CenterY > letter.CenterY)
                {
                    up = MathF.Max(0, top + gap - box.Bottom);
                    top = box.Top + up;
                }
                else
                {
                    up = MathF.Min(0, bottom - gap - box.Top);
                    bottom = box.Bottom + up;
                }
            }
            unit.Marks[i] = new(rune, x, -up);
        }
    }

    /// <summary>Calls <paramref name="add"/> with the first unit of each line and the one after its last.</summary>
    private static void Wrap(List<Unit> units, float size, float maxWidth, Action<int, int> add)
    {
        var line = 0;
        var pen = 0f;
        var breakAt = -1; // The last place in this line where another can start.
        for (var i = 0; i < units.Count; i++)
        {
            if (i > line && CanBreak(units, i)) breakAt = i;
            var advance = units[i].Advance * size;
            if (!units[i].IsSpace && i > line && pen + advance > maxWidth)
            {
                var next = breakAt > line ? breakAt : i;
                add(line, next);
                line = next;
                breakAt = -1;
                pen = 0;
                for (var j = line; j < i; j++) pen += units[j].Advance * size;
                // After moving to the next line the unit may still not fit: look at it again.
                if (next != i)
                {
                    i--;
                    continue;
                }
            }
            pen += advance;
        }
        add(line, units.Count);
    }

    /// <summary>Whether a line may start with unit <paramref name="i"/>.</summary>
    private static bool CanBreak(List<Unit> units, int i)
    {
        var (before, after) = (units[i - 1].Rune.Value, units[i].Rune.Value);
        if (after == ' ') return false;
        if (before is ' ' or 0x200B) return true;
        if (!IsIdeographic(before) && !IsIdeographic(after)) return false;
        return !StartsNoLine.Contains((char)Math.Min(after, 0xFFFF)) && !EndsNoLine.Contains((char)Math.Min(before, 0xFFFF)) && after != 0x00A0 && before != 0x00A0;
    }

    private const string StartsNoLine = "、。，．・：；？！)]}〉》」』】〕〗〙〛）］｝ーぁぃぅぇぉっゃゅょゎァィゥェォッャュョヮヵヶ々ゝゞヽヾ‥…,.:;?!%’”";
    private const string EndsNoLine = "([{〈《「『【〔〖〘〚（［｛‘“";

    /// <summary>Characters written without spaces between words. Korean has spaces, but its lines may also break anywhere.</summary>
    private static bool IsIdeographic(int c) => c is >= 0x2E80 and <= 0x9FFF or >= 0xAC00 and <= 0xD7A3 or >= 0xF900 and <= 0xFAFF or >= 0xFF00 and <= 0xFFEF or >= 0x20000 and <= 0x3FFFF;

    /// <summary>Gives the units of a line their places from left to right (rule L2). Returns its width.</summary>
    private static float Place(List<Unit> units, int from, int to, int direction)
    {
        var order = units.GetRange(from, to - from);
        // Spaces at the end belong to the paragraph (rule L1).
        for (var i = order.Count - 1; i >= 0 && order[i].IsSpace; i--) order[i].Level = (byte)direction;
        for (var level = 2; level > 0; level--)
            for (var i = 0; i < order.Count; i++)
            {
                if (order[i].Level < level) continue;
                var end = i;
                while (end < order.Count && order[end].Level >= level) end++;
                order.Reverse(i, end - i);
                i = end;
            }
        var pen = 0f;
        foreach (var unit in order)
        {
            unit.X = pen;
            pen += unit.Advance;
        }
        return pen;
    }
}
