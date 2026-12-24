using System.Globalization;

namespace Vultured;

/// <summary>The forms a word takes with a number. English has <see cref="One"/> and <see cref="Other"/>; every language has <see cref="Other"/>.</summary>
public enum PluralForm { Zero, One, Two, Few, Many, Other }

/// <summary>Which plural form a language uses for a number, after the rules of Unicode CLDR for the languages games are most often translated to.</summary>
public static class PluralRules
{
    private static readonly PluralForm[] Single = [PluralForm.Other];
    private static readonly PluralForm[] Two = [PluralForm.One, PluralForm.Other];
    private static readonly PluralForm[] Romance = [PluralForm.One, PluralForm.Many, PluralForm.Other];
    private static readonly PluralForm[] SouthSlavic = [PluralForm.One, PluralForm.Few, PluralForm.Other];
    private static readonly PluralForm[] Slavic = [PluralForm.One, PluralForm.Few, PluralForm.Many, PluralForm.Other];

    /// <summary>The forms <paramref name="language"/> needs, <see cref="PluralForm.Other"/> last. A language without rules here has those of English.</summary>
    public static IReadOnlyList<PluralForm> Forms(string language) => Primary(language) switch
    {
        "ja" or "zh" or "ko" or "vi" or "th" or "id" or "ms" or "lo" or "my" or "yue" => Single,
        "fr" or "it" or "es" or "pt" or "ca" => Romance,
        "sr" or "hr" or "bs" or "ro" or "mo" => SouthSlavic,
        "ru" or "uk" or "be" or "pl" or "cs" or "sk" or "lt" => Slavic,
        "lv" => [PluralForm.Zero, PluralForm.One, PluralForm.Other],
        "sl" => [PluralForm.One, PluralForm.Two, PluralForm.Few, PluralForm.Other],
        "he" or "iw" => [PluralForm.One, PluralForm.Two, PluralForm.Other],
        "ga" or "mt" => [PluralForm.One, PluralForm.Two, PluralForm.Few, PluralForm.Many, PluralForm.Other],
        "ar" or "cy" => [PluralForm.Zero, PluralForm.One, PluralForm.Two, PluralForm.Few, PluralForm.Many, PluralForm.Other],
        _ => Two,
    };

    /// <summary>The form for <paramref name="count"/>. A negative number has that of its positive one.</summary>
    public static PluralForm Of(string language, double count)
    {
        if (!double.IsFinite(count)) return PluralForm.Other;
        var n = Math.Abs((decimal)Math.Clamp(count, -1e15, 1e15));
        var i = decimal.Truncate(n);
        var whole = n == i;
        // The digits after the decimal point, as they are written.
        var written = whole ? "" : n.ToString("0.############", CultureInfo.InvariantCulture);
        var f = written.Contains('.') ? long.Parse(written[(written.IndexOf('.') + 1)..], CultureInfo.InvariantCulture) : 0;
        var (tens, hundreds) = ((int)(i % 10), (int)(i % 100));
        var millions = whole && i != 0 && i % 1_000_000 == 0;

        return Primary(language) switch
        {
            "ja" or "zh" or "ko" or "vi" or "th" or "id" or "ms" or "lo" or "my" or "yue" => PluralForm.Other,
            "fr" => i <= 1 ? PluralForm.One : millions ? PluralForm.Many : PluralForm.Other,
            "pt" when !language.EndsWith("-PT", StringComparison.OrdinalIgnoreCase) => i <= 1 ? PluralForm.One : millions ? PluralForm.Many : PluralForm.Other,
            "it" or "es" or "pt" or "ca" => n == 1 ? PluralForm.One : millions ? PluralForm.Many : PluralForm.Other,
            "hy" => i <= 1 ? PluralForm.One : PluralForm.Other,
            "hi" or "bn" or "fa" or "gu" or "kn" or "am" or "zu" => i == 0 || n == 1 ? PluralForm.One : PluralForm.Other,
            "da" => n == 1 || !whole && i <= 1 ? PluralForm.One : PluralForm.Other,
            "is" or "mk" => tens == 1 && hundreds != 11 && whole || f % 10 == 1 && f % 100 != 11 ? PluralForm.One : PluralForm.Other,
            "ru" or "uk" or "be" => !whole ? PluralForm.Other
                : tens == 1 && hundreds != 11 ? PluralForm.One
                : tens is >= 2 and <= 4 && hundreds is not (>= 12 and <= 14) ? PluralForm.Few : PluralForm.Many,
            "sr" or "hr" or "bs" => (whole ? tens : f % 10) == 1 && (whole ? hundreds : f % 100) != 11 ? PluralForm.One
                : (whole ? tens : f % 10) is >= 2 and <= 4 && (whole ? hundreds : f % 100) is not (>= 12 and <= 14) ? PluralForm.Few : PluralForm.Other,
            "pl" => n == 1 ? PluralForm.One : !whole ? PluralForm.Other
                : tens is >= 2 and <= 4 && hundreds is not (>= 12 and <= 14) ? PluralForm.Few : PluralForm.Many,
            "cs" or "sk" => n == 1 ? PluralForm.One : !whole ? PluralForm.Many : i is >= 2 and <= 4 ? PluralForm.Few : PluralForm.Other,
            "lt" => !whole ? PluralForm.Many : hundreds is >= 11 and <= 19 || tens == 0 ? PluralForm.Other : tens == 1 ? PluralForm.One : PluralForm.Few,
            "lv" => whole ? hundreds is >= 11 and <= 19 || tens == 0 ? PluralForm.Zero : tens == 1 ? PluralForm.One : PluralForm.Other
                : f % 10 == 1 && f % 100 != 11 ? PluralForm.One : PluralForm.Other,
            "ro" or "mo" => n == 1 ? PluralForm.One : !whole || n == 0 || hundreds is >= 1 and <= 19 ? PluralForm.Few : PluralForm.Other,
            "sl" => !whole ? PluralForm.Few : hundreds switch { 1 => PluralForm.One, 2 => PluralForm.Two, 3 or 4 => PluralForm.Few, _ => PluralForm.Other },
            "he" or "iw" => n == 1 || !whole && i == 0 ? PluralForm.One : n == 2 ? PluralForm.Two : PluralForm.Other,
            "ga" => !whole ? PluralForm.Other : i switch { 1 => PluralForm.One, 2 => PluralForm.Two, >= 3 and <= 6 => PluralForm.Few, >= 7 and <= 10 => PluralForm.Many, _ => PluralForm.Other },
            "mt" => !whole ? PluralForm.Other : n == 1 ? PluralForm.One : n == 2 ? PluralForm.Two
                : n == 0 || hundreds is >= 3 and <= 10 ? PluralForm.Few : hundreds is >= 11 and <= 19 ? PluralForm.Many : PluralForm.Other,
            "cy" => !whole ? PluralForm.Other : i switch { 0 => PluralForm.Zero, 1 => PluralForm.One, 2 => PluralForm.Two, 3 => PluralForm.Few, 6 => PluralForm.Many, _ => PluralForm.Other },
            "ar" => !whole ? PluralForm.Other : i switch { 0 => PluralForm.Zero, 1 => PluralForm.One, 2 => PluralForm.Two, _ => hundreds switch { >= 3 and <= 10 => PluralForm.Few, >= 11 => PluralForm.Many, _ => PluralForm.Other } },
            _ => n == 1 ? PluralForm.One : PluralForm.Other,
        };
    }

    /// <summary>The language of a code such as <c>pt-BR</c>, in lower case.</summary>
    internal static string Primary(string language)
    {
        var end = language.IndexOf('-');
        return (end < 0 ? language : language[..end]).ToLowerInvariant();
    }
}
