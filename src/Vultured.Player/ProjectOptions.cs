namespace Vultured.Player;

internal sealed partial class Workspace
{
    /// <summary>Saves the options a new player starts with; null goes back to the neutral ones.</summary>
    public ProjectSettings UpdateOptions(Func<PlayerOptionSettings, PlayerOptionSettings?> change)
    {
        using var locked = Lock();
        var current = Settings;
        var options = change(current.Options ?? new());
        options?.Validate();
        var settings = current with { Options = options == new PlayerOptionSettings() ? null : options };
        SaveSettings(settings);
        return settings;
    }
}
