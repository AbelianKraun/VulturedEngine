using Vultured.Ui;

namespace Vultured;

// The page with the language and the subtitles.
public sealed partial class SettingsMenu
{
    private static readonly float[] SubtitleSizes = [0.75f, 1, 1.25f, 1.5f, 1.75f, 2];

    internal Gui? Gui => _gui;

    private void AddLanguage(SettingsSection page)
    {
        page.Offer("language.language", () => this.ChoiceRow("language.language", "Language", () => [.. _localization.Languages.Select(_localization.NameOf)],
            () => _localization.Languages.ToList().IndexOf(_localization.Language), index => _localization.Language = _localization.Languages[index]));
        page.Offer("language.subtitles", () => Hinted(this.ToggleRow("language.subtitles", "Subtitles",
            () => _options.Subtitles, on => _options.Subtitles = on, () => _options.Subtitles = _options.Defaults.Subtitles),
            "Shows what is said as text"));
        page.Offer("language.subtitleSize", () => Dependent(this.ChoiceRow("language.subtitleSize", "Subtitle size",
            () => [.. Sizes().Select(size => FormattableString.Invariant($"{size * 100:0} %"))],
            () => Sizes().IndexOf(_options.SubtitleSize), index => _options.SubtitleSize = Sizes()[index], () => _options.SubtitleSize = _options.Defaults.SubtitleSize)));
        page.Offer("language.subtitleBackground", () => Dependent(Percent("language.subtitleBackground", "Subtitle background",
            () => _options.SubtitleBackground, value => _options.SubtitleBackground = value, () => _options.SubtitleBackground = _options.Defaults.SubtitleBackground)));
        page.Offer("language.subtitleNames", () => Dependent(this.ToggleRow("language.subtitleNames", "Speaker names",
            () => _options.SubtitleNames, on => _options.SubtitleNames = on, () => _options.SubtitleNames = _options.Defaults.SubtitleNames)));

        List<float> Sizes() => SubtitleSizes.Contains(_options.SubtitleSize) ? [.. SubtitleSizes] : [.. SubtitleSizes.Append(_options.SubtitleSize).Order()];

        SettingsRow Dependent(SettingsRow row)
        {
            row.Unavailable = () => _options.Subtitles ? null : "Turn subtitles on first";
            return row;
        }
    }
}
