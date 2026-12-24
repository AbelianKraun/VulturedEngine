namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>The language of the game and its texts: <c>App.Localization.Text("menu.play")</c>.</summary>
    public Localization Localization { get; internal init; } = new();

    /// <summary>The fonts that draw the characters the main font does not have, shared by the GUI, Canvas2D and world text.</summary>
    public FontFallbacks Fonts { get; } = FontFallbacks.Shared;

    /// <summary>Adds a font asset (.ttf, .otf or .ttc) to <see cref="Fonts"/> under its path.</summary>
    /// <exception cref="InvalidDataException">The file is not a font the engine can draw.</exception>
    public void AddFont(string key) => Fonts.Load(key, OpenAsset);
}
