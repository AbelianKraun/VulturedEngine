namespace Vultured.Player;

internal sealed partial class ProjectAssets
{
    public static bool IsStringTable(string key) => StringTable.IsTable(key);

    /// <summary>Whether the file is a font the game can draw missing characters with.</summary>
    public static bool IsFont(string key) => Path.GetExtension(key).ToLowerInvariant() is ".ttf" or ".otf" or ".ttc";

    public string[] ListStringTables() => Directory.Exists(directory) ? ListFiles().Where(IsStringTable).ToArray() : [];

    public StringTable ReadStringTable(string key)
    {
        CheckStringTable(key);
        using var reader = new StreamReader(Open(key));
        return StringTable.Parse(key, reader.ReadToEnd());
    }

    public void WriteStringTable(string key, StringTable table, bool overwrite)
    {
        CheckStringTable(key);
        var path = TextureFile(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Workspace.Write(path, table.Write(key), overwrite);
        _ = Metadata(key);
    }

    private static void CheckStringTable(string key)
    {
        if (!IsStringTable(key)) throw new ArgumentException($"Expected an Assets path ending in {StringTable.CsvExtension} or {StringTable.JsonExtension}.");
    }

    /// <summary>The string tables with <paramref name="key"/> as the asset of a language.</summary>
    private IEnumerable<(string Table, StringTable Texts)> TablesNaming(string key)
    {
        foreach (var name in ListStringTables())
        {
            StringTable table;
            try { table = ReadStringTable(name); }
            catch (Exception error) when (error is IOException or InvalidDataException) { continue; } // The Problems list says so.
            if (table.Rows.Any(row => row.IsAsset && table.Languages.Any(language => row[language] == key))) yield return (name, table);
        }
    }

    private static string MoveInTable(string name, StringTable table, string key, string destination)
    {
        foreach (var row in table.Rows.Where(row => row.IsAsset))
            foreach (var language in table.Languages)
                if (row[language] == key) row[language] = destination;
        return table.Write(name);
    }
}

internal sealed partial class Workspace
{
    /// <summary>The languages the project's game starts with, its string tables named one by one, or null when it has none.</summary>
    /// <param name="preview">A language that wins over the player's choice, or null.</param>
    public LocalizationSettings? ReadLocalization(ProjectSettings settings, string? preview = null)
    {
        var localization = settings.Localization ?? new();
        var tables = localization.Tables ?? new ProjectAssets(Assets).ListStringTables();
        return tables.Length == 0 && localization.Fonts.Length == 0 ? null : localization with { Tables = tables, Preview = preview };
    }

    public ProjectSettings UpdateLocalization(Func<LocalizationSettings, LocalizationSettings> edit)
    {
        using var locked = Lock();
        var current = Settings;
        var settings = WithLocalization(current, edit(current.Localization ?? new()));
        SaveSettings(settings);
        return settings;
    }

    private ProjectSettings WithLocalization(ProjectSettings current, LocalizationSettings localization)
    {
        localization.Validate();
        var assets = new ProjectAssets(Assets);
        foreach (var table in localization.Tables ?? []) _ = assets.ReadStringTable(table);
        foreach (var font in localization.Fonts)
        {
            if (!ProjectAssets.IsFont(font)) throw new ArgumentException($"'{font}' is not a font. Expected a .ttf, .otf or .ttc file under Assets.");
            try { _ = new FontFace(assets.ReadBytes(font), font); }
            catch (InvalidDataException error) { throw new ArgumentException($"The font '{font}' cannot be used. {error.Message}", error); }
        }
        return current with { Localization = localization };
    }
}
