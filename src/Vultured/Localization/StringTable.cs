using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Vultured;

/// <summary>One text of a <see cref="StringTable"/>, or one plural form of it, in every language.</summary>
public sealed class StringRow
{
    private readonly Dictionary<string, string> _cells = new(StringComparer.OrdinalIgnoreCase);

    internal StringRow(string key, PluralForm? plural, bool isAsset) => (Key, Plural, IsAsset) = (key, plural, isAsset);

    public string Key { get; internal set; }
    /// <summary>The form this row has the text for, or null when the text is the same with any number.</summary>
    public PluralForm? Plural { get; }
    /// <summary>Whether the cells are paths of assets, such as a texture or a sound for each language.</summary>
    public bool IsAsset { get; }
    /// <summary>A note for translators.</summary>
    public string? Comment { get; set; }

    /// <summary>The text in <paramref name="language"/>, or null when it is missing.</summary>
    public string? this[string language]
    {
        get => _cells.GetValueOrDefault(language);
        set
        {
            if (string.IsNullOrEmpty(value)) _cells.Remove(language);
            else _cells[language] = value;
        }
    }
}

/// <summary>
/// The texts of a game in its languages, kept as a <c>.strings.csv</c> or <c>.strings.json</c> asset. A key has a text for
/// each language, or one for each plural form, or the path of an asset. The project's tables are read when the game starts;
/// <see cref="Localization"/> looks the keys up.
/// </summary>
public sealed partial class StringTable
{
    public const string CsvExtension = ".strings.csv", JsonExtension = ".strings.json";

    private readonly List<string> _languages = [];
    private readonly List<StringRow> _rows = [];
    private readonly Dictionary<string, List<StringRow>> _byKey = new(StringComparer.Ordinal);

    /// <param name="languages">Codes such as <c>en</c>, <c>pt-BR</c> or <c>zh-Hans</c>.</param>
    public StringTable(params IEnumerable<string> languages)
    {
        foreach (var language in languages) AddLanguage(language);
    }

    /// <summary>The columns, in order.</summary>
    public IReadOnlyList<string> Languages => _languages;
    public IReadOnlyList<StringRow> Rows => _rows;
    public IEnumerable<string> Keys => _byKey.Keys;

    /// <summary>The rows of a key: one, or one for each plural form; empty when the table does not have it.</summary>
    public IReadOnlyList<StringRow> Find(string key) => _byKey.TryGetValue(key, out var rows) ? rows : [];

    /// <summary>Whether <paramref name="code"/> is written as a language code.</summary>
    public static bool IsLanguage(string code) => LanguageCode().IsMatch(code);

    /// <exception cref="ArgumentException">The code is not one, or the table has it already.</exception>
    public void AddLanguage(string code)
    {
        if (!IsLanguage(code)) throw new ArgumentException($"'{code}' is not a language code such as en, pt-BR or zh-Hans.");
        if (HasLanguage(code)) throw new ArgumentException($"The table has a column for '{code}' already.");
        _languages.Add(code);
    }

    public bool RemoveLanguage(string code)
    {
        if (_languages.RemoveAll(language => Same(language, code)) == 0) return false;
        foreach (var row in _rows) row[code] = null;
        return true;
    }

    public bool HasLanguage(string code) => _languages.Exists(language => Same(language, code));

    /// <summary>Gives a key its text in a language and adds the key when it is new. An empty text removes the translation.</summary>
    /// <exception cref="ArgumentException">The key is empty, the table lacks the language, or the key is used for something else.</exception>
    public StringRow Set(string key, string language, string? text, PluralForm? plural = null) => SetCell(key, language, text, plural, isAsset: false);

    /// <summary>Gives a key the path of the asset it stands for in a language. Otherwise as <see cref="Set"/>.</summary>
    public StringRow SetAsset(string key, string language, string? path) => SetCell(key, language, path, null, isAsset: true);

    private StringRow SetCell(string key, string language, string? text, PluralForm? plural, bool isAsset)
    {
        if (!HasLanguage(language)) throw new ArgumentException($"The table has no column for '{language}'. It has {string.Join(", ", _languages)}.");
        var row = Find(key).FirstOrDefault(row => row.Plural == plural && row.IsAsset == isAsset) ?? AddRow(key, plural, isAsset);
        row[language] = text;
        return row;
    }

    /// <summary>Adds an empty row.</summary>
    /// <exception cref="ArgumentException">The table has it already, or the key is used for something else.</exception>
    public StringRow AddRow(string key, PluralForm? plural = null, bool isAsset = false)
    {
        if (string.IsNullOrWhiteSpace(key) || key != key.Trim() || key.Any(char.IsControl)) throw new ArgumentException("A key needs a name without spaces around it.");
        if (isAsset && plural is not null) throw new ArgumentException($"The asset '{key}' cannot have plural forms.");
        var rows = Find(key);
        if (rows.Any(row => row.Plural == plural && row.IsAsset == isAsset))
            throw new ArgumentException(plural is null ? $"The table has '{key}' twice." : $"The table has the form {plural} of '{key}' twice.");
        if (rows.Any(row => row.IsAsset != isAsset)) throw new ArgumentException($"'{key}' is a text and an asset at once.");
        if (rows.Any(row => row.Plural is null != plural is null)) throw new ArgumentException($"'{key}' has a text for any number and plural forms at once.");
        var added = new StringRow(key, plural, isAsset);
        // The forms of a key stay together.
        var after = rows.Count > 0 ? _rows.IndexOf(rows[^1]) + 1 : _rows.Count;
        _rows.Insert(after, added);
        if (!_byKey.TryGetValue(key, out var list)) _byKey[key] = list = [];
        list.Add(added);
        return added;
    }

    /// <summary>Removes a key with all its forms.</summary>
    public bool Remove(string key) => Remove(key, out _);

    /// <param name="index">Where its first row was.</param>
    internal bool Remove(string key, out int index)
    {
        index = _rows.FindIndex(row => row.Key == key);
        if (!_byKey.Remove(key)) return false;
        _rows.RemoveAll(row => row.Key == key);
        return true;
    }

    /// <summary>Puts the rows of a key at a place among the others.</summary>
    internal void Move(string key, int index)
    {
        var rows = _byKey[key];
        _rows.RemoveAll(rows.Contains);
        _rows.InsertRange(Math.Clamp(index, 0, _rows.Count), rows);
    }

    /// <exception cref="ArgumentException">There is no such key, or the new name is taken.</exception>
    public void Rename(string key, string name)
    {
        if (key == name) return;
        if (!_byKey.TryGetValue(key, out var rows)) throw new ArgumentException($"The table has no key '{key}'.");
        if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.Any(char.IsControl)) throw new ArgumentException("A key needs a name without spaces around it.");
        if (_byKey.ContainsKey(name)) throw new ArgumentException($"The table has a key '{name}' already.");
        _byKey.Remove(key);
        _byKey[name] = rows;
        foreach (var row in rows) row.Key = name;
    }

    /// <summary>
    /// What a language still lacks: rows without a text, and plural forms the language needs that have no row or an empty one.
    /// A form the language does not use is never missing.
    /// </summary>
    public IEnumerable<(string Key, PluralForm? Plural)> Missing(string language)
    {
        foreach (var (key, rows) in _byKey)
        {
            if (rows[0].Plural is null)
            {
                if (rows[0][language] is null) yield return (key, null);
                continue;
            }
            foreach (var form in PluralRules.Forms(language))
                // The form for millions reads like the one for other numbers in most texts, so it is a choice.
                if (rows.Find(row => row.Plural == form)?[language] is null && !(form == PluralForm.Many && PluralRules.Forms(language).Count == 3))
                    yield return (key, form);
        }
    }

    /// <summary>Whether a table is stored under this name.</summary>
    public static bool IsTable(string path) => IsCsv(path) || path.EndsWith(JsonExtension, StringComparison.OrdinalIgnoreCase);
    internal static bool IsCsv(string path) => path.EndsWith(CsvExtension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads a table by the ending of its name.</summary>
    /// <exception cref="InvalidDataException">The text is not a string table; the message says where.</exception>
    public static StringTable Parse(string path, string text) => IsCsv(path) ? ParseCsv(text) : ParseJson(text);

    /// <summary>The table as text, by the ending of the name it goes under.</summary>
    public string Write(string path) => IsCsv(path) ? ToCsv() : ToJson();

    // CSV: key, then optional plural, type and comment columns, then a column for each language.

    /// <summary>Reads comma-separated values, also with the semicolons or tabs that spreadsheets write in some countries.</summary>
    /// <exception cref="InvalidDataException">The text is not a string table; the message says where.</exception>
    public static StringTable ParseCsv(string text)
    {
        var lines = ReadCsv(text.TrimStart('\uFEFF'));
        if (lines.Count == 0) throw new InvalidDataException("The string table is empty. Its first line names the columns: key,en");
        var header = lines[0].Cells.Select(cell => cell.Trim()).ToArray();
        while (header.Length > 0 && header[^1].Length == 0) header = header[..^1];
        if (header.Length == 0 || !Same(header[0], "key")) throw new InvalidDataException("The first column of a string table must be called key.");
        var table = new StringTable();
        int plural = -1, type = -1, comment = -1;
        for (var i = 1; i < header.Length; i++)
        {
            if (Same(header[i], "plural")) plural = i;
            else if (Same(header[i], "type")) type = i;
            else if (Same(header[i], "comment")) comment = i;
            else At(lines[0].Line, () => table.AddLanguage(header[i]));
        }
        foreach (var (line, cells) in lines.Skip(1))
        {
            if (cells.All(string.IsNullOrWhiteSpace)) continue;
            var form = Cell(plural).Trim();
            PluralForm? parsed = null;
            if (form.Length > 0)
                parsed = Enum.TryParse<PluralForm>(form, ignoreCase: true, out var value) && !char.IsDigit(form[0]) ? value
                    : throw new InvalidDataException($"Line {line}: '{form}' is not a plural form. Use zero, one, two, few, many or other.");
            var kind = Cell(type).Trim();
            if (kind.Length > 0 && !Same(kind, "text") && !Same(kind, "asset")) throw new InvalidDataException($"Line {line}: '{kind}' is not a type. Use text or asset.");
            StringRow row = null!;
            At(line, () => row = table.AddRow(cells[0].Trim(), parsed, Same(kind, "asset")));
            row.Comment = Cell(comment) is { Length: > 0 } note ? note : null;
            for (var i = 1; i < header.Length; i++)
                if (i != plural && i != type && i != comment) row[header[i]] = Cell(i);
            if (cells.Count > header.Length && cells.Skip(header.Length).Any(cell => cell.Length > 0))
                throw new InvalidDataException($"Line {line} has more cells than the first line. A text with a comma goes in quotation marks.");

            string Cell(int index) => index >= 0 && index < cells.Count ? cells[index] : "";
        }
        return table;

        static void At(int line, Action read)
        {
            try { read(); }
            catch (ArgumentException error) { throw new InvalidDataException($"Line {line}: {error.Message}", error); }
        }
    }

    public string ToCsv()
    {
        var plural = _rows.Exists(row => row.Plural is not null);
        var type = _rows.Exists(row => row.IsAsset);
        var comment = _rows.Exists(row => row.Comment is not null);
        var text = new StringBuilder();
        Line(["key", .. Extra("plural", "type", "comment"), .. _languages]);
        foreach (var row in _rows)
            Line([row.Key, .. Extra(row.Plural?.ToString().ToLowerInvariant(), row.IsAsset ? "asset" : null, row.Comment), .. _languages.Select(language => row[language])]);
        return text.ToString();

        IEnumerable<string?> Extra(string? forms, string? types, string? comments)
        {
            if (plural) yield return forms;
            if (type) yield return types;
            if (comment) yield return comments;
        }

        void Line(IEnumerable<string?> cells) => text.AppendJoin(',', cells.Select(cell => cell is null ? ""
            : cell.AsSpan().ContainsAny(",;\t\"\r\n") || cell != cell.Trim() ? $"\"{cell.Replace("\"", "\"\"")}\"" : cell)).Append('\n');
    }

    /// <summary>The cells of each line, after RFC 4180: a cell in quotation marks can hold separators, line breaks and doubled marks.</summary>
    private static List<(int Line, List<string> Cells)> ReadCsv(string text)
    {
        var first = text.AsSpan(0, text.AsSpan().IndexOfAny('\r', '\n') is >= 0 and var end ? end : text.Length);
        var separator = first.Contains(',') ? ',' : first.Contains(';') ? ';' : first.Contains('\t') ? '\t' : ',';
        var lines = new List<(int, List<string>)>();
        var (line, start) = (1, 1);
        var cells = new List<string>();
        var cell = new StringBuilder();
        for (var i = 0; i <= text.Length; i++)
        {
            var c = i < text.Length ? text[i] : '\n';
            if (c == '"' && cell.Length == 0)
            {
                var closed = false;
                for (i++; i < text.Length; i++)
                {
                    if (text[i] == '\n') line++;
                    if (text[i] != '"') cell.Append(text[i]);
                    else if (i + 1 < text.Length && text[i + 1] == '"') cell.Append(text[++i]);
                    else
                    {
                        closed = true;
                        break;
                    }
                }
                if (!closed) throw new InvalidDataException($"Line {start}: a quotation mark is not closed.");
                c = i + 1 < text.Length ? text[i + 1] : '\n';
                if (c != separator && c is not ('\r' or '\n')) throw new InvalidDataException($"Line {line}: a cell goes on after its closing quotation mark.");
                cells.Add(cell.ToString().Replace("\r\n", "\n"));
                cell.Clear();
                i++;
                if (c == separator)
                {
                    // A separator at the very end has an empty cell after it.
                    if (i + 1 >= text.Length) cells.Add("");
                    continue;
                }
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                EndLine();
            }
            else if (c == separator)
            {
                cells.Add(cell.ToString());
                cell.Clear();
            }
            else if (c == '\n')
            {
                if (cells.Count == 0 && cell.Length == 0 && i >= text.Length) break;
                cells.Add(cell.ToString());
                cell.Clear();
                EndLine();
            }
            else if (c != '\r') cell.Append(c);
        }
        return lines;

        void EndLine()
        {
            lines.Add((start, cells));
            cells = [];
            start = ++line;
        }
    }

    // JSON: { "languages": [...], "strings": [{ "key", "comment", "text": { "en": "..." or { "one": ..., "other": ... } } or "asset": { "en": path } }] }
    // By hand, "strings" can also be an object with the entries by their key, and an entry with only texts is written without "text".

    /// <exception cref="InvalidDataException">The text is not a string table; the message says where.</exception>
    public static StringTable ParseJson(string text)
    {
        try
        {
            var root = JsonNode.Parse(text, documentOptions: new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                ?? throw new InvalidDataException("A string table is a JSON object with languages and strings.");
            var table = new StringTable((root["languages"] as JsonArray ?? throw new InvalidDataException("The string table has no list of languages.")).Select(language => (string)language!));
            switch (root["strings"])
            {
                case null: break;
                case JsonArray list:
                    foreach (var item in list)
                    {
                        var entry = item as JsonObject ?? throw new InvalidDataException("A string of the table is not a JSON object.");
                        Read((string?)entry["key"] ?? throw new InvalidDataException("A string of the table has no key."), entry);
                    }
                    break;
                case JsonObject byKey:
                    foreach (var (key, item) in byKey)
                    {
                        var entry = item as JsonObject ?? throw new InvalidDataException($"'{key}' of the string table needs its texts by language: {{ \"en\": \"...\" }}.");
                        Read(key, entry.ContainsKey("text") || entry.ContainsKey("asset") || entry.ContainsKey("comment") ? entry : new() { ["text"] = entry.DeepClone() });
                    }
                    break;
                default: throw new InvalidDataException("The strings of a string table are a list, or an object with the texts of each key.");
            }
            return table;

            void Read(string key, JsonObject entry)
            {
                var asset = entry["asset"] as JsonObject;
                foreach (var (language, value) in asset ?? entry["text"] as JsonObject ?? [])
                {
                    if (asset is null && value is JsonObject forms)
                        foreach (var (form, plural) in forms)
                            table.Set(key, language, (string?)plural, Enum.TryParse<PluralForm>(form, ignoreCase: true, out var parsed) && !char.IsDigit(form[0]) ? parsed
                                : throw new InvalidDataException($"'{form}' of '{key}' is not a plural form. Use zero, one, two, few, many or other."));
                    else table.SetCell(key, language, (string?)value, null, asset is not null);
                }
                if (table.Find(key).Count == 0) table.AddRow(key, isAsset: asset is not null);
                if ((string?)entry["comment"] is { Length: > 0 } comment) table.Find(key)[0].Comment = comment;
            }
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException($"The string table cannot be read. {error.Message}", error);
        }
    }

    public string ToJson()
    {
        var strings = new JsonArray();
        foreach (var (key, rows) in _byKey.OrderBy(entry => _rows.IndexOf(entry.Value[0])))
        {
            var entry = new JsonObject { ["key"] = key };
            if (rows.Find(row => row.Comment is not null)?.Comment is { } comment) entry["comment"] = comment;
            var texts = new JsonObject();
            foreach (var language in _languages)
            {
                if (rows[0].Plural is null)
                {
                    if (rows[0][language] is { } text) texts[language] = text;
                    continue;
                }
                var forms = new JsonObject();
                foreach (var row in rows.OrderBy(row => row.Plural))
                    if (row[language] is { } text) forms[row.Plural.ToString()!.ToLowerInvariant()] = text;
                if (forms.Count > 0) texts[language] = forms;
            }
            entry[rows[0].IsAsset ? "asset" : "text"] = texts;
            strings.Add((JsonNode)entry);
        }
        var root = new JsonObject { ["languages"] = new JsonArray([.. _languages.Select(language => (JsonNode)language)]), ["strings"] = strings };
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })) root.WriteTo(writer);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex("^[A-Za-z]{2,3}(-[A-Za-z0-9]{2,8})*$")]
    private static partial Regex LanguageCode();
}
