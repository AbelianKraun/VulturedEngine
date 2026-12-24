using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>What a project says about the languages of its game.</summary>
public sealed record LocalizationSettings
{
    /// <summary>The string tables of the game under <c>Assets</c>. Null for every table there is; a later one wins for a key that two have.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Tables { get; init; }
    /// <summary>The language the game is written in, which stands in for missing translations. Null for the first column of the first table.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceLanguage { get; init; }
    /// <summary>The language a new player starts with. Null takes the one of the computer when the game has it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StartLanguage { get; init; }
    /// <summary>Font assets for characters the main font lacks, asked in this order before the fonts of the operating system.</summary>
    public string[] Fonts { get; init; } = [];

    /// <summary>The language the editor shows, which wins over what the player chose. The project does not keep it.</summary>
    [JsonIgnore]
    internal string? Preview { get; init; }

    /// <exception cref="ArgumentException">A language is not a code such as <c>en</c>.</exception>
    public void Validate()
    {
        foreach (var code in new[] { SourceLanguage, StartLanguage })
            if (code is not null && !StringTable.IsLanguage(code)) throw new ArgumentException($"'{code}' is not a language code such as en, pt-BR or zh-Hans.");
        ArgumentNullException.ThrowIfNull(Fonts);
        if (Tables?.Any(string.IsNullOrWhiteSpace) == true || Fonts.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("A string table or font has no path.");
    }
}
