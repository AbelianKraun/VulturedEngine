namespace Vultured.Player;

internal sealed partial class Workspace
{
    /// <summary>Saves the options a new player starts with; null goes back to the neutral ones.</summary>
    public ProjectSettings UpdateOptions(Func<PlayerOptionSettings, PlayerOptionSettings?> change)
    {
        using var locked = Lock();
        var current = Settings;
        var settings = WithOptions(current, change(current.Options ?? new()));
        SaveSettings(settings);
        return settings;
    }

    private static ProjectSettings WithOptions(ProjectSettings current, PlayerOptionSettings? options)
    {
        options?.Validate();
        // An unknown name that the file already had does not stand in the way of another change.
        if (options is not null && options.Quality != (current.Options ?? new()).Quality) new ProjectQuality { Tiers = current.Quality?.Tiers, Desktop = options.Quality }.Validate();
        return current with { Options = options == new PlayerOptionSettings() ? null : options };
    }

    /// <summary>
    /// Saves the quality tiers; null goes back to the standard ones. The player options and the platforms follow a tier to its
    /// new name, and the options take the last tier when theirs is gone.
    /// </summary>
    public ProjectSettings UpdateQuality(Func<ProjectQuality, ProjectQuality?> change)
    {
        using var locked = Lock();
        var current = Settings;
        var settings = WithQuality(current, change(current.Quality ?? new()));
        SaveSettings(settings);
        return settings;
    }

    private static ProjectSettings WithQuality(ProjectSettings current, ProjectQuality? quality)
    {
        var before = current.Quality ?? new();
        if (quality is not null)
            quality = quality with { Desktop = Followed(quality.Desktop), Web = Followed(quality.Web) };
        if (quality?.Tiers is { } tiers && tiers.SequenceEqual(QualityTier.Standard)) quality = quality with { Tiers = null };
        quality?.Validate();
        var now = quality ?? new();
        var options = current.Options ?? new();
        options = options with { Quality = now.Renamed(options.Quality, before) ?? now.AllTiers[^1].Name };
        var settings = current with { Quality = now == new ProjectQuality() ? null : now, Options = options == new PlayerOptionSettings() ? null : options };
        // The mobile preset of the web export names a tier too.
        if (current.Build?.Web is { } web && Followed(web.Mobile.Quality) is { } mobile && mobile != web.Mobile.Quality)
            settings = settings with { Build = current.Build with { Web = web with { Mobile = web.Mobile with { Quality = mobile } } } };
        return settings;

        string? Followed(string? platform) => platform is null ? null : (quality ?? new()).Renamed(platform, before) ?? platform;
    }
}
