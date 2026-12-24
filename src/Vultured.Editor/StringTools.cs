using System.Text.Json;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private const string TableFiles = $"{StringTable.CsvExtension} or {StringTable.JsonExtension}";

    private Operation[] StringTools() =>
    [
        Sync("strings_list", "List the string tables of the project with their languages, the number of keys and how many texts each language lacks.", true, _ => new
        {
            localization = project.Settings.Localization ?? new(),
            tables = Assets.ListStringTables().Select(key =>
            {
                var table = Assets.ReadStringTable(key);
                return new { asset = key, keys = table.Keys.Count(), languages = table.Languages, missing = table.Languages.ToDictionary(language => language, language => table.Missing(language).Count()) };
            }).ToArray(),
        }),
        Sync("strings_read", "Read the rows of a string table: a key's text in each language, one row for each plural form, or the path of an asset for each language.", true, a =>
        {
            var key = TableKey(a);
            var table = Assets.ReadStringTable(key);
            var search = a.TextOrNull("search");
            var missing = a.TextOrNull("missing") is { } language ? table.Missing(Column(table, language)).Select(entry => entry.Key).ToHashSet() : null;
            return new
            {
                asset = key, languages = table.Languages,
                strings = table.Rows.Where(row => (missing is null || missing.Contains(row.Key)) && MatchesText(table, row, search)).Select(row => Describe(table, row)).ToArray(),
            };
        }, [TablePath(), Value("search", "Text to find in the keys, texts and comments.", false), Value("missing", "A language: only the keys that lack a text in it.", false)]),
        Sync("strings_create", "Create a string table with a column for each language.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var table = new StringTable(a.Strings("languages") is { Length: > 0 } languages ? languages : ["en"]);
            Assets.WriteStringTable(key, table, overwrite: false);
            return new { asset = key, languages = table.Languages };
        }, [Value("asset", $"Path relative to Assets, ending in {TableFiles}."), new Parameter("languages", "array", "Language codes such as en, pt-BR or zh-Hans. Defaults to en.", false, ElementType: "string")]),
        Sync("strings_set", "Set the text of a key in one or more languages, and add the key when it is new. Null removes a translation. {name} in a text is an argument from the script.", false, a =>
            EditTable(a, table =>
            {
                var (key, plural) = (a.Text("key"), Choice<PluralForm>(a, "plural"));
                var asset = Choice<StringKind>(a, "type") == StringKind.Asset;
                if (asset && plural is not null) throw new ArgumentException("An asset has no plural forms.");
                if (a.TryGetProperty("texts", out var texts) && texts.ValueKind == JsonValueKind.Object)
                    foreach (var text in texts.EnumerateObject())
                    {
                        var value = text.Value.ValueKind == JsonValueKind.Null ? null : text.Value.GetString();
                        if (asset && value is not null && !Assets.Has(value)) throw new ArgumentException($"There is no asset '{value}'.");
                        if (asset) table.SetAsset(key, text.Name, value);
                        else table.Set(key, text.Name, value, plural);
                    }
                if (table.Find(key).All(row => row.Plural != plural)) table.AddRow(key, plural, asset);
                if (a.TextOrNull("comment") is { } comment) table.Find(key)[0].Comment = comment.Length == 0 ? null : comment;
                return table.Find(key).Select(row => Describe(table, row)).ToArray();
            }),
            [Value("key", "Key, such as menu.play."), new Parameter("texts", "object", "The text or, with type Asset, the path for each language: {\"en\": \"Play\", \"de\": \"Spielen\"}.", false),
                Value("plural", "The plural form these texts are for: Zero, One, Two, Few, Many or Other.", false), Value("type", "Text (the default) or Asset.", false),
                Value("comment", "Note for translators. Empty removes it.", false), TablePath()]),
        Sync("strings_rename", "Rename a key of a string table. Components and scripts that name it are not changed; problems_list then shows them.", false, a =>
            EditTable(a, table =>
            {
                table.Rename(a.Text("key"), a.Text("name"));
                return new { key = a.Text("name") };
            }), [Value("key", "Key."), Value("name", "New key."), TablePath()]),
        Sync("strings_remove", "Remove a key with its texts in every language.", false, a =>
            EditTable(a, table => table.Remove(a.Text("key")) ? new { removed = a.Text("key") } : throw new ArgumentException($"The table has no key '{a.Text("key")}'.")),
            [Value("key", "Key."), TablePath()], destructive: true),
        Sync("strings_language", "Add a language to a string table, or remove it with its texts.", false, a =>
            EditTable(a, table =>
            {
                if (a.Flag("remove") == true) table.RemoveLanguage(Column(table, a.Text("language")));
                else table.AddLanguage(a.Text("language"));
                return new { languages = table.Languages };
            }), [Value("language", "Code such as en, pt-BR or zh-Hans."), Flag("remove", "Remove it instead.", false), TablePath()], destructive: true),
        Sync("strings_import", "Add the languages, keys and texts of a CSV or JSON file, such as one from a translator, to a string table. Empty cells change nothing, and keys only the table has stay.", false, a =>
        {
            var source = StringTable.Parse(TableFile(a.Text("source")), File.ReadAllText(Path.GetFullPath(a.Text("source"), project.PathOnDisk)));
            return EditTable(a, table => new { changed = StringTableEditing.Merge(table, source), languages = table.Languages, keys = table.Keys.Count() });
        }, [Value("source", "A .csv or .json file, absolute or relative to the project."), TablePath()]),
        Sync("strings_export", "Write a string table to a CSV or JSON file, such as one for a translator. The CSV is UTF-8 and opens in spreadsheets.", true, a =>
        {
            var target = Path.GetFullPath(a.Text("output"), project.PathOnDisk);
            ExportStrings(Assets.ReadStringTable(TableKey(a)), target, a.Flag("overwrite") ?? false);
            return new { output = target };
        }, [Value("output", "New .csv or .json file, absolute or relative to the project."), Flag("overwrite", "Replace an existing file.", false), TablePath()]),
        Sync("project_localization_set", "Choose the string tables, the language the game is written in, the one it starts with and the fonts for characters its own font lacks. Omitted settings keep their value; null takes a default back.", false, a =>
        {
            return project.UpdateLocalization(current => current with
            {
                Tables = Given("tables") ? a.Strings("tables") : current.Tables,
                SourceLanguage = Given("sourceLanguage") ? a.TextOrNull("sourceLanguage") : current.SourceLanguage,
                StartLanguage = Given("startLanguage") ? a.TextOrNull("startLanguage") : current.StartLanguage,
                Fonts = Given("fonts") ? a.Strings("fonts") ?? [] : current.Fonts,
            }).Localization!;

            bool Given(string name) => a.TryGetProperty(name, out _);
        }, [new Parameter("tables", "array", $"String tables ({TableFiles}). Null takes every table of the project.", false, ElementType: "string"),
            Value("sourceLanguage", "Language that stands in for missing translations. Null takes the first column of the first table.", false),
            Value("startLanguage", "Language of a new player. Null takes the one of the computer when the game has it.", false),
            new Parameter("fonts", "array", "Font assets (.ttf, .otf, .ttc) asked in this order for characters the main font lacks. They ship with the game.", false, ElementType: "string")]),
    ];

    private enum StringKind { Text, Asset }

    private static Parameter TablePath() => Value("asset", $"Path relative to Assets, ending in {TableFiles}. Defaults to the only table of the project.", false);

    private string TableKey(JsonElement a) => a.TextOrNull("asset") ?? (Assets.ListStringTables() switch
    {
        [var only] => only,
        [] => throw new ArgumentException("The project has no string table. Create one with strings_create."),
        var tables => throw new ArgumentException($"Give 'asset': the project has the string tables {string.Join(", ", tables)}."),
    });

    private object EditTable(JsonElement a, Func<StringTable, object> edit)
    {
        using var locked = project.Lock();
        var key = TableKey(a);
        var table = Assets.ReadStringTable(key);
        var result = edit(table);
        Assets.WriteStringTable(key, table, overwrite: true);
        return new { asset = key, result };
    }

    private static string Column(StringTable table, string language) => table.HasLanguage(language) ? language
        : throw new ArgumentException($"The table has no column for '{language}'. It has {string.Join(", ", table.Languages)}.");

    private static object Describe(StringTable table, StringRow row) => new
    {
        key = row.Key, plural = row.Plural?.ToString(), type = (row.IsAsset ? StringKind.Asset : StringKind.Text).ToString(), comment = row.Comment,
        texts = table.Languages.ToDictionary(language => language, language => row[language]),
    };

    internal static bool MatchesText(StringTable table, StringRow row, string? search) => string.IsNullOrWhiteSpace(search) || TextFilter.Matches(row.Key, search)
        || row.Comment is { } comment && TextFilter.Matches(comment, search) || table.Languages.Any(language => row[language] is { } text && TextFilter.Matches(text, search));

    /// <summary>The name a file outside the project is read or written as: a translator's file need not end like an asset.</summary>
    internal static string TableFile(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".csv" or ".tsv" or ".txt" => "table" + StringTable.CsvExtension,
        ".json" => "table" + StringTable.JsonExtension,
        _ => throw new ArgumentException($"'{path}' is neither a .csv nor a .json file."),
    };

    internal static void ExportStrings(StringTable table, string target, bool overwrite)
    {
        var name = TableFile(target);
        if (!overwrite && File.Exists(target)) throw new IOException($"'{target}' already exists.");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        // Spreadsheets take a CSV without the mark for the country's old character set.
        File.WriteAllText(target, table.Write(name), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: StringTable.IsCsv(name)));
    }
}
