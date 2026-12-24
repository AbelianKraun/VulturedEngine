using System.Globalization;
using System.Text;

namespace Vultured;

/// <summary>
/// The language of the game and its texts, as <c>App.Localization</c>, shared by its scenes. <see cref="Text"/> looks a key up
/// in the string tables of the project, and <see cref="Bind"/> keeps what shows it up to date when the player changes
/// <see cref="Language"/>. A widget or a world text with a key does both by itself.
/// </summary>
public sealed class Localization
{
    /// <summary>
    /// A made-up language, to assign to <see cref="Language"/>: the source texts with accents, in brackets and a third longer.
    /// It shows texts that are not in a table, do not fit or lack characters, before there is a translation.
    /// </summary>
    public const string Pseudo = "qps-ploc";
    internal const string SettingsSection = "vultured.language";

    private readonly ScriptEvent<Localization> _changed = new();
    private readonly List<(string Name, StringTable Table)> _tables = [];
    private readonly StringTable _script = new();
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);
    private Func<SaveSection>? _settings;
    /// <summary>The languages to use when the tables have them, the most wanted first. Tables that come later can bring one.</summary>
    private readonly List<string> _wanted = [];
    private string? _source, _wantedSource;
    private string? _language;
    private CultureInfo? _culture;

    /// <summary>The codes of the languages the tables have, in the order of their columns.</summary>
    public IReadOnlyList<string> Languages =>
        [.. _tables.Select(entry => entry.Table).Append(_script).SelectMany(table => table.Languages).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The language the game is written in, which stands in for a missing translation.</summary>
    public string SourceLanguage => _source ?? Languages.FirstOrDefault() ?? "en";

    /// <summary>
    /// The language in use. A code the game does not have takes the nearest one, such as <c>pt-BR</c> for <c>pt</c>. The
    /// choice is kept in <see cref="AppServices.Settings"/>.
    /// </summary>
    /// <exception cref="ArgumentException">The game has no such language.</exception>
    public string Language
    {
        get => _language ?? SourceLanguage;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            var match = Match(value) ?? throw new ArgumentException($"The game has no language '{value}'. It has {string.Join(", ", Languages)}.");
            var before = Language;
            _wanted.Remove(value);
            _wanted.Insert(0, value);
            Use(match);
            _settings?.Invoke().Section(SettingsSection).Set("language", match);
            if (before != match) RaiseChanged();
        }
    }

    /// <summary>Whether the language is written from right to left. Text runs that way by itself; a layout may want to follow.</summary>
    public bool IsRightToLeft => LanguageInfo.IsRightToLeft(Language);

    /// <summary>How the language writes numbers and dates. The browser player has no such data and writes them as in English.</summary>
    public CultureInfo Culture => _culture ??= LanguageInfo.Culture(Language == Pseudo ? SourceLanguage : Language);

    /// <summary>Counts the changes, for what looks at the texts in every frame anyway.</summary>
    internal int Version { get; private set; }

    private void RaiseChanged()
    {
        Version++;
        _changed.Raise(this);
    }

    /// <summary>The language or its texts changed. A handler that a behaviour adds goes away with it.</summary>
    public event Action<Localization> Changed { add => _changed.Add(value); remove => _changed.Remove(value); }

    /// <summary>The name of a language in itself, such as Deutsch for <c>de</c>, for a list to choose from.</summary>
    public string NameOf(string language) => LanguageInfo.Name(language);

    /// <summary>
    /// The text of a key in the language of the game. <c>{name}</c> stands for the argument of that name and
    /// <c>{name:0.0}</c> writes it in a format; <c>{{</c> is a brace. A key with plural forms takes the one for the argument
    /// <c>count</c>. A text that is missing comes from the language without its region, then from <see cref="SourceLanguage"/>,
    /// and is the key itself when there is none.
    /// </summary>
    public string Text(string key, params (string Name, object? Value)[] arguments)
    {
        ArgumentNullException.ThrowIfNull(key);
        double? count = null;
        foreach (var (name, value) in arguments)
            if (name == "count" && value is IConvertible number and not string) count = number.ToDouble(CultureInfo.InvariantCulture);
        if (Find(key, asset: false, count) is not { } text)
        {
            // Before a script adds the first table, components ask for their texts already.
            if (Languages.Count > 0) Report(key, $"There is no text '{key}' in the string tables.");
            return key;
        }
        return Format(key, Language == Pseudo ? Exaggerate(text) : text, arguments);
    }

    /// <summary>The text of a key as a translator wrote it, for a caller that fills in the braces itself. Null when no table has it.</summary>
    internal string? Raw(string key) => Find(key, asset: false, null) is { } text ? Language == Pseudo ? Exaggerate(text) : text : null;

    /// <summary>As <see cref="Text"/>, with <paramref name="count"/> as the argument <c>count</c>.</summary>
    public string Plural(string key, double count, params (string Name, object? Value)[] arguments) => Text(key, [("count", count), .. arguments]);

    /// <summary>Whether the tables have the key, as a text or as an asset, in this language or one that stands in for it.</summary>
    public bool Has(string key) => Find(key, asset: false, null) is not null || Find(key, asset: true, null) is not null;

    /// <summary>The keys of the texts, or of the assets, in every table.</summary>
    internal IEnumerable<string> Keys(bool assets) =>
        _tables.SelectMany(entry => entry.Table.Rows).Where(row => row.IsAsset == assets).Select(row => row.Key).Distinct().Order(StringComparer.Ordinal);

    /// <summary>
    /// The path of the asset a key stands for in the language of the game, such as a texture for <c>App.LoadTexture</c> or a
    /// sound for <c>App.PlaySoundEffect</c>. A missing one is found as <see cref="Text"/> does.
    /// </summary>
    /// <exception cref="KeyNotFoundException">The tables have no such asset.</exception>
    public string Asset(string key) => FindAsset(key) ?? throw new KeyNotFoundException($"There is no asset '{key}' in the string tables.");

    internal string? FindAsset(string key) => Find(key, asset: true, null);

    /// <summary>
    /// Calls <paramref name="show"/> now and after every change of the language:
    /// <c>App.Localization.Bind(() => label.Text = App.Localization.Text("menu.play"))</c>. It ends with the behaviour that
    /// calls it, or when the result is disposed.
    /// </summary>
    public IDisposable Bind(Action show)
    {
        ArgumentNullException.ThrowIfNull(show);
        var binding = new Binding(this, show);
        show();
        return binding;
    }

    private sealed class Binding : IDisposable
    {
        private readonly Localization _owner;
        private readonly Action _show;
        public Binding(Localization owner, Action show)
        {
            (_owner, _show) = (owner, show);
            owner.Changed += Show;
        }
        private void Show(Localization _) => _show();
        public void Dispose() => _owner.Changed -= Show;
    }

    // Tables

    /// <summary>Adds a table, such as one of a downloaded level, or replaces the one of that name. Its texts win over those of the tables before it.</summary>
    public void Add(string name, StringTable table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(table);
        var at = _tables.FindIndex(entry => entry.Name == name);
        if (at >= 0) _tables[at] = (name, table);
        else _tables.Add((name, table));
        TextsChanged();
    }

    /// <summary>
    /// Removes a table, also one of the project. The language stays when another table has it, and comes back with a table
    /// that does.
    /// </summary>
    public bool Remove(string name)
    {
        if (_tables.RemoveAll(entry => entry.Name == name) == 0) return false;
        TextsChanged();
        return true;
    }

    /// <summary>The tables by name; those of the project have their path.</summary>
    public IReadOnlyList<string> Tables => [.. _tables.Select(entry => entry.Name)];

    /// <summary>Changes one text while the game runs, over what the tables say. Null takes the change back.</summary>
    /// <param name="language">Null for the language in use.</param>
    public void Set(string key, string? text, string? language = null, PluralForm? plural = null)
    {
        language ??= Language;
        if (!_script.HasLanguage(language)) _script.AddLanguage(language);
        _script.Set(key, language, text, plural);
        TextsChanged();
    }

    private void TextsChanged()
    {
        _reported.Clear();
        ChooseLanguage();
        RaiseChanged();
    }

    private void ChooseLanguage()
    {
        _source = _wantedSource is null ? null : Match(_wantedSource);
        Use(_wanted.Select(Match).FirstOrDefault(language => language is not null));
    }

    // Lookup

    /// <summary>The language of the game that serves for a code: the same, one of its parents, or another variety of it.</summary>
    internal string? Match(string code)
    {
        if (code.Equals(Pseudo, StringComparison.OrdinalIgnoreCase)) return Pseudo;
        var languages = Languages;
        for (var part = code; ; part = part[..part.LastIndexOf('-')])
        {
            if (languages.FirstOrDefault(language => language.Equals(part, StringComparison.OrdinalIgnoreCase)) is { } exact) return exact;
            if (!part.Contains('-')) break;
        }
        return languages.FirstOrDefault(language => PluralRules.Primary(language) == PluralRules.Primary(code));
    }

    private string? Find(string key, bool asset, double? count)
    {
        var language = Language;
        if (language != Pseudo)
            for (var part = language; ; part = part[..part.LastIndexOf('-')])
            {
                if (Find(key, part, asset, count) is { } text) return text;
                if (!part.Contains('-')) break;
            }
        return Find(key, SourceLanguage, asset, count);
    }

    private string? Find(string key, string language, bool asset, double? count)
    {
        if (In(_script) is { } changed) return changed;
        for (var i = _tables.Count - 1; i >= 0; i--)
            if (In(_tables[i].Table) is { } text) return text;
        return null;

        string? In(StringTable table)
        {
            var rows = table.Find(key);
            if (rows.Count == 0 || rows[0].IsAsset != asset) return null;
            if (rows[0].Plural is null) return rows[0][language];
            var form = count is { } number ? PluralRules.Of(language, number) : PluralForm.Other;
            return For(form) ?? For(PluralForm.Other);

            string? For(PluralForm wanted)
            {
                foreach (var row in rows)
                    if (row.Plural == wanted) return row[language];
                return null;
            }
        }
    }

    private string Format(string key, string text, (string Name, object? Value)[] arguments)
    {
        if (!text.AsSpan().ContainsAny('{', '}')) return text;
        var result = new StringBuilder(text.Length + 16);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '{' or '}' && i + 1 < text.Length && text[i + 1] == c)
            {
                result.Append(c);
                i++;
                continue;
            }
            var end = c == '{' ? text.IndexOf('}', i) : -1;
            if (end < 0)
            {
                result.Append(c);
                continue;
            }
            var inside = text.AsSpan(i + 1, end - i - 1);
            var colon = inside.IndexOf(':');
            var name = (colon < 0 ? inside : inside[..colon]).Trim().ToString();
            var at = Array.FindIndex(arguments, argument => argument.Name == name);
            if (at < 0)
            {
                Report($"{key}\n{name}", $"The text '{key}' needs an argument '{name}'.");
                result.Append(text, i, end - i + 1);
            }
            else
            {
                var value = arguments[at].Value;
                try { result.Append(value is IFormattable formattable ? formattable.ToString(colon < 0 ? null : inside[(colon + 1)..].ToString(), Culture) : value); }
                catch (FormatException)
                {
                    Report($"{key}\n{name}", $"The text '{key}' writes '{name}' in a format that does not suit it.");
                    result.Append(value);
                }
            }
            i = end;
        }
        return result.ToString();
    }

    private void Report(string id, string problem)
    {
        if (_reported.Add(id)) Log.Warning(problem);
    }

    /// <summary>The text of the pseudo-language, with its arguments left alone.</summary>
    internal static string Exaggerate(string text)
    {
        const string plain = "aceinosuyzACEINOSUYZ", accented = "áçéîñöšûýžÁÇÉÎÑÖŠÛÝŽ";
        var result = new StringBuilder("[");
        var (inside, letters) = (false, 0);
        foreach (var c in text)
        {
            inside = c == '{' || inside && c != '}';
            var at = inside ? -1 : plain.IndexOf(c);
            if (!inside && char.IsLetter(c)) letters++;
            result.Append(at < 0 ? c : accented[at]);
        }
        return result.Append('~', (letters + 2) / 3).Append(']').ToString();
    }

    // Session

    /// <summary>Reads the project's tables and picks the language, before the first scene. Null for all ends the session.</summary>
    /// <param name="open">Opens an asset by its path.</param>
    /// <param name="settings">Where the player's choice is kept; null for a run that must repeat, which starts in the project's language.</param>
    /// <param name="system">The language of the computer, or null to leave it out.</param>
    internal void Start(LocalizationSettings? project, Func<string, Stream>? open, Func<SaveSection>? settings, string? system)
    {
        _tables.Clear();
        foreach (var language in _script.Languages.ToArray()) _script.RemoveLanguage(language);
        foreach (var key in _script.Keys.ToArray()) _script.Remove(key);
        _reported.Clear();
        _settings = settings;
        _wanted.Clear();
        foreach (var name in project?.Tables ?? [])
        {
            try
            {
                using var reader = new StreamReader(open!(name));
                _tables.Add((name, StringTable.Parse(name, reader.ReadToEnd())));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or KeyNotFoundException) { Log.Error($"The string table '{name}' is left out: {error.Message}"); }
        }
        _wantedSource = project?.SourceLanguage;
        foreach (var language in new[] { project?.Preview, Saved(), project?.StartLanguage, system })
            if (!string.IsNullOrEmpty(language)) _wanted.Add(language);
        ChooseLanguage();
        RaiseChanged();

        string? Saved()
        {
            if (_settings?.Invoke() is not { } all || !all.Has(SettingsSection)) return null;
            try { return all.Section(SettingsSection).Get<string?>("language", null); }
            catch (InvalidOperationException) { return null; }
        }
    }

    private void Use(string? language) => (_language, _culture) = (language, null);
}
