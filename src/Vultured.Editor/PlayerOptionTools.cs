namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] PlayerOptionTools() =>
    [
        Sync("project_options", "Read the player options a new player starts with: quality, automatic quality, text scale, high contrast, colour filter, camera shake, motion blur, sensitivity, inverted look, toggled holds and subtitles.", true,
            _ => project.Settings.Options ?? new()),
        Sync("project_options_set", "Change the player options a new player starts with. Omitted ones stay. A player's own choices, saved with the game, win over them.", false,
            a => project.UpdateOptions(now => a.Flag("reset") == true ? null : now with
            {
                Quality = a.TextOrNull("quality") ?? now.Quality,
                AutoQuality = a.Flag("autoQuality") ?? now.AutoQuality,
                TargetFrameRate = a.Number("targetFrameRate") is { } rate ? (int)rate : now.TargetFrameRate,
                TextScale = a.Number("textScale") ?? now.TextScale,
                HighContrast = a.Flag("highContrast") ?? now.HighContrast,
                ColorFilter = Choice(a, "colorFilter", now.ColorFilter),
                ColorFilterStrength = a.Number("colorFilterStrength") ?? now.ColorFilterStrength,
                CameraShake = a.Number("cameraShake") ?? now.CameraShake,
                MotionBlur = a.Number("motionBlur") ?? now.MotionBlur,
                MouseSensitivity = a.Number("mouseSensitivity") ?? now.MouseSensitivity,
                GamepadSensitivity = a.Number("gamepadSensitivity") ?? now.GamepadSensitivity,
                InvertLookY = a.Flag("invertLookY") ?? now.InvertLookY,
                ToggleHolds = a.Flag("toggleHolds") ?? now.ToggleHolds,
                Subtitles = a.Flag("subtitles") ?? now.Subtitles,
                SubtitleSize = a.Number("subtitleSize") ?? now.SubtitleSize,
                SubtitleBackground = a.Number("subtitleBackground") ?? now.SubtitleBackground,
                SubtitleNames = a.Flag("subtitleNames") ?? now.SubtitleNames,
            }).Options ?? new(),
            [Value("quality", "Name of a quality tier of project_quality, such as Low or High.", false),
                Flag("autoQuality", "Lower the resolution and then the tier when frames take too long.", false), Number("targetFrameRate", "The frame rate autoQuality holds, 15 to 360."),
                Number("textScale", "Size of the GUI's text, 0.75 to 2."),
                Flag("highContrast", "Draw the GUI in black, white and yellow.", false), Value("colorFilter", "None, Protanopia, Deuteranopia or Tritanopia.", false),
                Number("colorFilterStrength", "0 to 1."), Number("cameraShake", "0 to 1."), Number("motionBlur", "0 to 1."),
                Number("mouseSensitivity", "0.1 to 5, for actions with the role Look."), Number("gamepadSensitivity", "0.1 to 5, for actions with the role Look."),
                Flag("invertLookY", "Invert the vertical direction of actions with the role Look.", false), Flag("toggleHolds", "Actions with the role Hold stay down until the next press.", false),
                Flag("subtitles", "Show the subtitles of voiced lines and sounds.", false), Number("subtitleSize", "0.75 to 2."),
                Number("subtitleBackground", "How dark the box behind subtitles is, 0 to 1."), Flag("subtitleNames", "Show who talks before the text.", false),
                Flag("reset", "Go back to the neutral options and ignore the other arguments.", false)]),
    ];
}
