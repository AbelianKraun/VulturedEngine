using System.Globalization;
using System.Text;

namespace Vultured;

/// <summary>
/// The direction of text after the Unicode Bidirectional Algorithm (UAX #9): the paragraph takes the direction of its first
/// letter, and the rules for numbers (W1 to W7), neutral characters (N1 and N2) and levels (I1 and I2) follow. Brackets count
/// as other neutral characters (no N0), and the embedding, override and isolate controls are left out.
/// </summary>
internal static class TextDirection
{
    internal enum Kind : byte { Left, Right, Arabic, Number, ArabicNumber, Sign, Terminator, Separator, Mark, Neutral, Ignored }

    internal static Kind KindOf(Rune rune)
    {
        var c = rune.Value;
        switch (c)
        {
            case >= '0' and <= '9' or >= 0x06F0 and <= 0x06F9: return Kind.Number;
            case >= 0x0660 and <= 0x0669 or 0x066B or 0x066C: return Kind.ArabicNumber;
            case '+' or '-' or 0x2212: return Kind.Sign;
            case '#' or '$' or '%' or 0x00A2 or 0x00A3 or 0x00A4 or 0x00A5 or 0x00B0 or 0x00B1 or 0x066A or 0x2030 or 0x2031 or >= 0x20A0 and <= 0x20CF: return Kind.Terminator;
            case ',' or '.' or '/' or ':' or 0x00A0 or 0x060C or 0x202F or 0x2044: return Kind.Separator;
            case 0x200E: return Kind.Left;
            case 0x200F: return Kind.Right;
            case 0x061C: return Kind.Arabic;
            case >= 0x200B and <= 0x200D or >= 0x202A and <= 0x202E or >= 0x2060 and <= 0x206F or 0xFEFF: return Kind.Ignored;
        }
        var category = Rune.GetUnicodeCategory(rune);
        if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark) return Kind.Mark;
        if (c is >= 0x0590 and <= 0x05FF or >= 0x07C0 and <= 0x085F or >= 0xFB1D and <= 0xFB4F or >= 0x10800 and <= 0x10FFF or >= 0x1E800 and <= 0x1EDFF) return Kind.Right;
        if (c is >= 0x0600 and <= 0x07BF or >= 0x0860 and <= 0x08FF or >= 0xFB50 and <= 0xFDFF or >= 0xFE70 and <= 0xFEFE or >= 0x1EE00 and <= 0x1EEFF) return Kind.Arabic;
        return category is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter
            or UnicodeCategory.OtherLetter or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber
            or UnicodeCategory.PrivateUse ? Kind.Left : Kind.Neutral;
    }

    /// <summary>Whether the first letter of the text belongs to a writing that runs from right to left.</summary>
    internal static bool IsRightToLeft(string text)
    {
        foreach (var rune in text.EnumerateRunes())
            if (KindOf(rune) is var kind && kind is Kind.Left or Kind.Right or Kind.Arabic) return kind != Kind.Left;
        return false;
    }

    /// <summary>The level of each character: even runs from left to right and odd from right to left. Returns that of the paragraph.</summary>
    internal static int Resolve(ReadOnlySpan<Kind> source, Span<byte> levels)
    {
        var paragraph = 0;
        foreach (var kind in source)
            if (kind is Kind.Left or Kind.Right or Kind.Arabic)
            {
                paragraph = kind == Kind.Left ? 0 : 1;
                break;
            }
        var embedding = paragraph == 0 ? Kind.Left : Kind.Right;

        // Ignored characters take no part in the rules, so the rest is resolved on its own.
        var at = new List<int>(source.Length);
        for (var i = 0; i < source.Length; i++)
            if (source[i] != Kind.Ignored) at.Add(i);
        var kinds = new Kind[at.Count];
        for (var i = 0; i < kinds.Length; i++) kinds[i] = source[at[i]];

        var (strong, previous) = (embedding, embedding);
        for (var i = 0; i < kinds.Length; i++) // W1 to W3
        {
            if (kinds[i] == Kind.Mark) kinds[i] = previous;
            previous = kinds[i];
            if (kinds[i] is Kind.Left or Kind.Right or Kind.Arabic) strong = kinds[i];
            else if (kinds[i] == Kind.Number && strong == Kind.Arabic) kinds[i] = Kind.ArabicNumber;
        }
        for (var i = 0; i < kinds.Length; i++)
            if (kinds[i] == Kind.Arabic) kinds[i] = Kind.Right;
        for (var i = 1; i + 1 < kinds.Length; i++) // W4
            if (kinds[i - 1] == kinds[i + 1] && (kinds[i - 1], kinds[i]) is (Kind.Number, Kind.Sign or Kind.Separator) or (Kind.ArabicNumber, Kind.Separator))
                kinds[i] = kinds[i - 1];
        for (var i = 0; i < kinds.Length; i++) // W5
        {
            if (kinds[i] != Kind.Terminator) continue;
            var end = i;
            while (end < kinds.Length && kinds[end] == Kind.Terminator) end++;
            if (i > 0 && kinds[i - 1] == Kind.Number || end < kinds.Length && kinds[end] == Kind.Number) kinds.AsSpan(i, end - i).Fill(Kind.Number);
            i = end - 1;
        }
        strong = embedding;
        for (var i = 0; i < kinds.Length; i++) // W6 and W7
        {
            if (kinds[i] is Kind.Sign or Kind.Separator or Kind.Terminator) kinds[i] = Kind.Neutral;
            else if (kinds[i] is Kind.Left or Kind.Right) strong = kinds[i];
            else if (kinds[i] == Kind.Number && strong == Kind.Left) kinds[i] = Kind.Left;
        }
        for (var i = 0; i < kinds.Length; i++) // N1 and N2
        {
            if (kinds[i] != Kind.Neutral) continue;
            var end = i;
            while (end < kinds.Length && kinds[end] == Kind.Neutral) end++;
            var before = i == 0 ? embedding : Side(kinds[i - 1]);
            var after = end == kinds.Length ? embedding : Side(kinds[end]);
            kinds.AsSpan(i, end - i).Fill(before == after ? before : embedding);
            i = end - 1;
        }

        levels.Fill((byte)paragraph);
        for (var i = 0; i < kinds.Length; i++) // I1 and I2
            levels[at[i]] = (byte)(paragraph == 0
                ? kinds[i] switch { Kind.Left => 0, Kind.Right => 1, _ => 2 }
                : kinds[i] == Kind.Right ? 1 : 2);
        return paragraph;

        static Kind Side(Kind kind) => kind == Kind.Left ? Kind.Left : Kind.Right; // A number counts as right to left here.
    }

    /// <summary>The character with the shape <paramref name="codePoint"/> has in right-to-left text.</summary>
    internal static int Mirror(int codePoint) => codePoint switch
    {
        '(' => ')', ')' => '(', '[' => ']', ']' => '[', '{' => '}', '}' => '{', '<' => '>', '>' => '<',
        0x00AB => 0x00BB, 0x00BB => 0x00AB, 0x2039 => 0x203A, 0x203A => 0x2039, 0x2264 => 0x2265, 0x2265 => 0x2264,
        0x2045 => 0x2046, 0x2046 => 0x2045, >= 0x3008 and <= 0x3011 or >= 0x3014 and <= 0x301B => codePoint ^ 1,
        _ => codePoint,
    };
}
