namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] WebTools() =>
    [
        Sync("project_web", "Read how a web export behaves on phones and sharp screens: pixel ratio limit, orientation, fullscreen on tap, installable, and the mobile preset.", true,
            _ => project.Settings.Build?.Web ?? new()),
        Sync("project_web_set", "Change how a web export behaves on phones and sharp screens. Omitted values stay.", false,
            a => project.UpdateWeb(now => a.Flag("reset") == true ? null : now with
            {
                MaxPixelRatio = a.Number("maxPixelRatio") ?? now.MaxPixelRatio,
                Orientation = Choice(a, "orientation", now.Orientation),
                FullscreenOnTap = a.Flag("fullscreenOnTap") ?? now.FullscreenOnTap,
                Installable = a.Flag("installable") ?? now.Installable,
                Mobile = now.Mobile with
                {
                    Use = Choice(a, "mobilePreset", now.Mobile.Use),
                    MaxPixelRatio = a.Number("mobileMaxPixelRatio") ?? now.Mobile.MaxPixelRatio,
                    Quality = a.TextOrNull("mobileQuality") ?? now.Mobile.Quality,
                },
            }),
            [Number("maxPixelRatio", "Most pixels drawn to a CSS pixel, 0.5 to 8, or 0 for all the screen has."),
                Value("orientation", "Any, Landscape or Portrait, held while the game is in fullscreen or installed.", false),
                Flag("fullscreenOnTap", "The first tap on a phone or tablet starts fullscreen.", false),
                Flag("installable", "Write a web app manifest and icons, so the browser can install the game.", false),
                Value("mobilePreset", "When the mobile preset is used: Auto (phones and tablets), Always or Never.", false),
                Number("mobileMaxPixelRatio", "maxPixelRatio while the mobile preset is used."),
                Value("mobileQuality", "The quality tier a new player starts with while the mobile preset is used.", false),
                Flag("reset", "Go back to the defaults and ignore the other arguments.", false)]),
    ];
}
