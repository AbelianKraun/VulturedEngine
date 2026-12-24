using System.Globalization;

namespace Vultured;

/// <summary>What the engine knows of a language without the data of the operating system, which the browser player does not have.</summary>
internal static class LanguageInfo
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ar"] = "العربية", ["be"] = "Беларуская", ["bg"] = "Български", ["ca"] = "Català", ["cs"] = "Čeština", ["da"] = "Dansk", ["de"] = "Deutsch",
        ["el"] = "Ελληνικά", ["en"] = "English", ["en-GB"] = "English (UK)", ["en-US"] = "English (US)", ["es"] = "Español", ["es-419"] = "Español (Latinoamérica)",
        ["es-ES"] = "Español (España)", ["et"] = "Eesti", ["fa"] = "فارسی", ["fi"] = "Suomi", ["fr"] = "Français", ["fr-CA"] = "Français (Canada)",
        ["he"] = "עברית", ["hr"] = "Hrvatski", ["hu"] = "Magyar", ["id"] = "Bahasa Indonesia", ["it"] = "Italiano", ["ja"] = "日本語", ["ko"] = "한국어",
        ["lt"] = "Lietuvių", ["lv"] = "Latviešu", ["nb"] = "Norsk bokmål", ["nl"] = "Nederlands", ["no"] = "Norsk", ["pl"] = "Polski", ["pt"] = "Português",
        ["pt-BR"] = "Português (Brasil)", ["pt-PT"] = "Português (Portugal)", ["ro"] = "Română", ["ru"] = "Русский", ["sk"] = "Slovenčina", ["sl"] = "Slovenščina",
        ["sr"] = "Српски", ["sv"] = "Svenska", ["th"] = "ไทย", ["tr"] = "Türkçe", ["uk"] = "Українська", ["ur"] = "اردو", ["vi"] = "Tiếng Việt", ["zh"] = "中文",
        ["zh-Hans"] = "简体中文", ["zh-Hant"] = "繁體中文", ["zh-CN"] = "简体中文", ["zh-TW"] = "繁體中文", [Localization.Pseudo] = "[Pseudo-language]",
    };

    /// <summary>The name of a language in itself.</summary>
    internal static string Name(string code)
    {
        if (Names.TryGetValue(code, out var name)) return name;
        try
        {
            if (CultureInfo.GetCultureInfo(code, predefinedOnly: true).NativeName is { Length: > 0 } native && native != code) return char.ToUpper(native[0]) + native[1..];
        }
        catch (CultureNotFoundException) { }
        return code;
    }

    internal static bool IsRightToLeft(string code) => PluralRules.Primary(code) is "ar" or "fa" or "he" or "iw" or "ur" or "ps" or "yi" or "ckb" or "sd" or "ug" or "dv";

    /// <summary>How a language writes numbers and dates; the invariant way where the system does not know it, as in the browser.</summary>
    internal static CultureInfo Culture(string code)
    {
        try { return CultureInfo.GetCultureInfo(code, predefinedOnly: true); }
        catch (CultureNotFoundException) { return CultureInfo.InvariantCulture; }
    }
}
