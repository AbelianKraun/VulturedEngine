using System.Text.RegularExpressions;

namespace Vultured.Editor;

/// <summary>Checks the string tables of a project and the keys its components and scripts look up.</summary>
internal sealed partial class StringProblems
{
    private readonly HashSet<string> _texts = new(StringComparer.Ordinal), _assets = new(StringComparer.Ordinal);

    public StringProblems(Workspace project, ProjectAssets assets, List<Problem> problems)
    {
        LocalizationSettings? settings = null;
        // The other checks go on when the project file is missing or damaged: opening the project reports that.
        try { settings = project.Settings.Localization; }
        catch (Exception error) when (error is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException) { }
        string? source = settings?.SourceLanguage;
        foreach (var key in settings?.Tables ?? assets.ListStringTables())
        {
            StringTable table;
            try { table = assets.ReadStringTable(key); }
            // A table the settings name and that is gone is listed as a missing reference.
            catch (FileNotFoundException) { continue; }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                problems.Add(new(ProblemOrigin.Scan, ProblemSource.Assets, LogLevel.Error, $"Cannot read the string table: {error.Message}") { Asset = key });
                continue;
            }
            source ??= table.Languages.FirstOrDefault();
            foreach (var row in table.Rows) (row.IsAsset ? _assets : _texts).Add(row.Key);
            CheckTable(key, table, source, assets, problems);
        }
    }

    private static void CheckTable(string asset, StringTable table, string? source, ProjectAssets assets, List<Problem> problems)
    {
        foreach (var language in table.Languages)
        {
            var missing = table.Missing(language).Select(entry => entry.Key).Distinct().ToArray();
            if (missing.Length > 0) Warn($"{LanguageLabel(language)} lacks {missing.Length} of {table.Keys.Count()} strings: {string.Join(", ", missing.Take(5))}{(missing.Length > 5 ? ", …" : "")}");
        }
        foreach (var row in table.Rows)
            if (row.IsAsset)
            {
                foreach (var path in table.Languages.Select(language => row[language]).OfType<string>().Distinct().Where(path => !Exists(path)))
                    problems.Add(new(ProblemOrigin.Scan, ProblemSource.References, LogLevel.Error, $"The asset '{path}' of the string '{row.Key}' is missing.") { Asset = asset });
            }
            else if (source is not null && row[source] is { } original)
            {
                var given = StringTableEditing.Arguments(original).Append("count").ToHashSet();
                foreach (var language in table.Languages.Where(language => row[language] is not null))
                    if (StringTableEditing.Arguments(row[language]!).FirstOrDefault(name => !given.Contains(name)) is { } unknown)
                        Warn($"'{row.Key}' uses the argument '{unknown}' in {LanguageLabel(language)} but not in {LanguageLabel(source)}.");
            }

        bool Exists(string path)
        {
            try { return assets.Has(path); }
            catch (ArgumentException) { return false; } // Not a path under Assets.
        }

        void Warn(string message) => problems.Add(new(ProblemOrigin.Scan, ProblemSource.Assets, LogLevel.Warning, message) { Asset = asset });
    }

    internal static string LanguageLabel(string language) => $"{new Localization().NameOf(language)} ({language})";

    /// <summary>The keys of a node's components that no table has. A script can still add them, so they are warnings.</summary>
    public IEnumerable<Problem> Check(Node node)
    {
        if (node.Components is not { } components) yield break;
        var widget = components.Widget;
        foreach (var (key, keys, what) in new[]
        {
            (widget?.TextKey, _texts, "text"), (widget?.TooltipKey, _texts, "text"), (widget?.PlaceholderKey, _texts, "text"), (widget?.ImageKey, _assets, "asset"),
            (components.WorldText?.TextKey, _texts, "text"),
        })
            if (key is not null && !keys.Contains(key))
                yield return Missing(key, what) with { NodeId = node.Id, Node = node.Name };
    }

    /// <summary>The keys that scripts write out in calls of <c>Localization.Text</c>, <c>Plural</c> and <c>Asset</c> and that no table has.</summary>
    public void CheckScripts(Workspace project, List<Problem> problems)
    {
        // A project without tables keeps its strings some other way.
        if (_texts.Count + _assets.Count == 0) return;
        foreach (var file in new ScriptSources(project).List())
        {
            string[] lines;
            try { lines = File.ReadAllLines(Path.Combine(project.PathOnDisk, file)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { continue; }
            for (var index = 0; index < lines.Length; index++)
                foreach (Match match in Lookup().Matches(lines[index]))
                {
                    var asset = match.Groups[1].Value == "Asset";
                    var key = match.Groups[2].Value;
                    if (!(asset ? _assets : _texts).Contains(key) && !lines[index].TrimStart().StartsWith("//", StringComparison.Ordinal))
                        problems.Add(Missing(key, asset ? "asset" : "text") with { File = file.Replace('\\', '/'), Line = index + 1, Column = match.Index + 1 });
                }
        }
    }

    private static Problem Missing(string key, string what) =>
        new(ProblemOrigin.Scan, ProblemSource.References, LogLevel.Warning, $"No string table has the {what} '{key}'.");

    [GeneratedRegex("""\bLocalization\.(Text|Plural|Asset)\(\s*"([^"\\{]+)"\s*[,)]""")]
    private static partial Regex Lookup();
}
