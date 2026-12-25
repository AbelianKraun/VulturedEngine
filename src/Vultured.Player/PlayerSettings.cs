using Silk.NET.Input;

namespace Vultured.Player;

internal sealed record PlayerSettings(string Name, string Scene, string[] Scenes, string Version,
    ProjectWindow? Window = null, string? Icon = null, string Configuration = "Release",
    ProjectLayers? Layers = null, string[]? Additive = null, string? Splash = null,
    Dictionary<string, Key>? Input = null, string? Company = null,
    InputActionMap? InputActions = null, AudioMixerSettings? Audio = null, PlayerOptionSettings? Options = null,
    IReadOnlyList<QualityTier>? QualityTiers = null, WebSettings? Web = null,
    LocalizationSettings? Localization = null);

internal static class PlayerPackage
{
    public const string Manifest = "player.json";
    public const string Pack = "game.pack";
    public const string Scripts = "Vultured.Scripts.dll";
    public static string BakeEntry(string key) => "bakes/" + key;
    public static string SceneEntry(string name) => "scenes/" + name + ".bin";
    /// <summary>A prefab scripts can spawn, stored as a scene whose root has the prefab as its one child.</summary>
    public static string PrefabEntry(string key) => "prefabs/" + key + ".bin";
    public static string MissingPrefab(string key) =>
        $"The prefab '{key}' is not in the game package. Name it in a script string literal or a script field, or list it in build.extraAssets.";
}

/// <summary>When an export uses its <see cref="MobilePreset"/>.</summary>
internal enum MobilePresetUse
{
    /// <summary>On phones and tablets.</summary>
    Auto,
    Always,
    Never,
}

/// <summary>What the browser player starts with on a phone or a tablet in place of the project's settings.</summary>
/// <param name="MaxPixelRatio">As <see cref="WebSettings.MaxPixelRatio"/>, which it replaces.</param>
/// <param name="Quality">The name of the quality tier of <c>App.Options.Quality</c>.</param>
internal sealed record MobilePreset(MobilePresetUse Use = MobilePresetUse.Auto, float MaxPixelRatio = 1.5f, string Quality = "Low");

/// <summary>How an export for the browser behaves on phones and sharp screens.</summary>
/// <param name="MaxPixelRatio">The most pixels drawn to a CSS pixel, or 0 for all the screen has.</param>
/// <param name="Orientation">How a phone keeps the screen while the game is in fullscreen or installed.</param>
/// <param name="FullscreenOnTap">The first tap on a phone or tablet starts fullscreen, where the browser allows it.</param>
/// <param name="Installable">Writes a web app manifest and icons, so the browser can install the game.</param>
internal sealed record WebSettings(float MaxPixelRatio = 2, ScreenOrientation Orientation = ScreenOrientation.Any,
    bool FullscreenOnTap = true, bool Installable = false)
{
    public MobilePreset Mobile { get; init; } = new();

    /// <summary>The range of a pixel ratio limit other than 0.</summary>
    internal const float MinimumRatio = 0.5f, MaximumRatio = 8;

    /// <exception cref="ArgumentException">A value is out of its range.</exception>
    public void Validate()
    {
        CheckRatio(MaxPixelRatio);
        if (!Enum.IsDefined(Orientation)) throw new ArgumentException("Unknown orientation.");
        ArgumentNullException.ThrowIfNull(Mobile);
        if (!Enum.IsDefined(Mobile.Use)) throw new ArgumentException("Unknown use of the mobile preset.");
        if (string.IsNullOrWhiteSpace(Mobile.Quality)) throw new ArgumentException("The mobile preset must name a quality tier, such as Low.");
        CheckRatio(Mobile.MaxPixelRatio);

        static void CheckRatio(float limit)
        {
            if (!(limit is 0 or >= MinimumRatio and <= MaximumRatio)) throw new ArgumentException("A pixel ratio limit goes from 0.5 to 8, or is 0 for none.");
        }
    }

    /// <summary>What the game asks of the page before the player has chosen anything.</summary>
    public WindowRequest Over(WindowRequest page, bool handheld, bool mobile) => page with
    {
        Mode = handheld && FullscreenOnTap ? WindowMode.Borderless : WindowMode.Windowed,
        MaxPixelRatio = mobile ? Mobile.MaxPixelRatio : MaxPixelRatio, Orientation = Orientation,
    };

    /// <summary>The options a new player starts with on this device. A preset that names none of the tiers leaves the project's.</summary>
    public PlayerOptionSettings Over(PlayerOptionSettings project, IReadOnlyList<QualityTier>? tiers, bool mobile) =>
        mobile && (tiers ?? QualityTier.Standard).FirstOrDefault(tier => tier.Is(Mobile.Quality)) is { } tier ? project with { Quality = tier.Name } : project;
}
