namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>
    /// What the player chose about the game: text size, high contrast, colour filter, camera shake, motion blur, quality,
    /// sensitivity, inverted look and toggled holds. The renderer, the GUI and <see cref="Input"/> follow it by themselves.
    /// </summary>
    public PlayerOptions Options { get; internal init; } = new();

    /// <summary>The quality tiers of the game, the one drawn now, and the automatic mode that holds a frame rate.</summary>
    public QualityControl Quality => Options.Graphics;

    /// <summary>The ready-made settings screen: <c>App.SettingsMenu.Open()</c>.</summary>
    public SettingsMenu SettingsMenu { get => field ??= new(null, Options, Window, null, Input); internal init; }
}
