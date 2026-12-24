using System.Text.RegularExpressions;

namespace Vultured.Editor;

/// <summary>A cell of the Strings window while it is typed in, or the comment of the key when <paramref name="Language"/> is empty.</summary>
/// <param name="Text">On one line, as <see cref="StringTableEditing.ToLine"/> writes it.</param>
internal sealed record StringCell(string Table, string Key, PluralForm? Plural, string Language, string Text)
{
    public bool Is(string table, StringRow row, string language) => Table == table && Key == row.Key && Plural == row.Plural && Language == language;
}

/// <summary>The changes the Strings panel and the command line make to a string table.</summary>
internal static partial class StringTableEditing
{
    /// <summary>Gives a text plural forms: those its languages need, with the text it had as the form for any other number.</summary>
    public static void MakePlural(StringTable table, string key)
    {
        var rows = Existing(table, key);
        if (rows[0].IsAsset) throw new ArgumentException($"The asset '{key}' cannot have plural forms.");
        if (rows[0].Plural is not null) return;
        Rebuild(table, key, () =>
        {
            foreach (var form in table.Languages.SelectMany(PluralRules.Forms).Append(PluralForm.Other).Distinct().Order())
                Copy(table, form == PluralForm.Other ? rows[0] : null, table.AddRow(key, form));
        });
        table.Find(key)[0].Comment = rows[0].Comment;
    }

    /// <summary>Takes the plural forms away and keeps the text for any other number.</summary>
    public static void MakeSingle(StringTable table, string key)
    {
        var rows = Existing(table, key);
        if (rows[0].Plural is null) return;
        var other = rows.FirstOrDefault(row => row.Plural == PluralForm.Other) ?? rows[^1];
        var comment = rows.Select(row => row.Comment).FirstOrDefault(text => text is not null);
        Rebuild(table, key, () => Copy(table, other, table.AddRow(key)));
        table.Find(key)[0].Comment = comment;
    }

    /// <summary>
    /// Adds the languages, keys and texts of <paramref name="source"/>. Its texts replace those of the table; an empty cell
    /// leaves the one of the table, and keys only the table has stay.
    /// </summary>
    /// <returns>How many cells changed.</returns>
    /// <exception cref="ArgumentException">A key is a text in one of them and an asset, or has plural forms, in the other.</exception>
    public static int Merge(StringTable table, StringTable source)
    {
        foreach (var row in source.Rows)
            if (table.Find(row.Key) is { Count: > 0 } mine && (mine[0].IsAsset != row.IsAsset || mine[0].Plural is null != row.Plural is null))
                throw new ArgumentException($"'{row.Key}' is not the same kind of entry in both: one has plural forms or is an asset.");
        foreach (var language in source.Languages)
            if (!table.HasLanguage(language)) table.AddLanguage(language);
        var changed = 0;
        foreach (var row in source.Rows)
        {
            var mine = table.Find(row.Key).FirstOrDefault(other => other.Plural == row.Plural) ?? table.AddRow(row.Key, row.Plural, row.IsAsset);
            if (row.Comment is not null) mine.Comment = row.Comment;
            foreach (var language in source.Languages)
            {
                if (row[language] is not { } text || mine[language] == text) continue;
                mine[language] = text;
                changed++;
            }
        }
        return changed;
    }

    /// <summary>Whether a language needs the text of this row: a plural form it does not use can stay empty.</summary>
    public static bool Needs(StringRow row, string language) => row.Plural is not { } form || PluralRules.Forms(language).Contains(form);

    /// <summary>Puts a typed text into the table, whatever else changed in it meanwhile. Returns whether it is another text than before.</summary>
    /// <exception cref="ArgumentException">The table lost the row or the language.</exception>
    public static bool Apply(StringTable table, StringCell cell)
    {
        var row = table.Find(cell.Key).FirstOrDefault(row => row.Plural == cell.Plural) ?? throw new ArgumentException($"The table has no key '{cell.Key}' any more, so its text is lost: {cell.Text}");
        var text = cell.Text.Length == 0 ? null : cell.Text;
        if (cell.Language.Length == 0)
        {
            if (row.Comment == text) return false;
            row.Comment = text;
            return true;
        }
        if (!table.HasLanguage(cell.Language)) throw new ArgumentException($"The table has no language '{cell.Language}' any more, so the text of '{cell.Key}' is lost: {cell.Text}");
        if (text is not null) text = FromLine(text);
        if (row[cell.Language] == text) return false;
        row[cell.Language] = text;
        return true;
    }

    /// <summary>The names in braces, such as <c>count</c> in <c>{count:0} coins</c>.</summary>
    public static IEnumerable<string> Arguments(string text) =>
        Argument().Matches(text.Replace("{{", "").Replace("}}", "")).Select(match => match.Groups[1].Value).Distinct();

    /// <summary>A text as one line of a grid, and back.</summary>
    public static string ToLine(string text) => text.Replace(@"\", @"\\").Replace("\n", @"\n");
    public static string FromLine(string line) => Escape().Replace(line, match => match.Value == @"\n" ? "\n" : @"\");

    private static IReadOnlyList<StringRow> Existing(StringTable table, string key) =>
        table.Find(key) is { Count: > 0 } rows ? [.. rows] : throw new ArgumentException($"The table has no key '{key}'.");

    /// <summary>Replaces the rows of a key where they are.</summary>
    private static void Rebuild(StringTable table, string key, Action add)
    {
        table.Remove(key, out var at);
        add();
        table.Move(key, at);
    }

    private static void Copy(StringTable table, StringRow? from, StringRow to)
    {
        if (from is null) return;
        foreach (var language in table.Languages) to[language] = from[language];
    }

    [GeneratedRegex(@"\{\s*([^{}:]+?)\s*(?::[^{}]*)?\}")]
    private static partial Regex Argument();
    [GeneratedRegex(@"\\[n\\]")]
    private static partial Regex Escape();
}
