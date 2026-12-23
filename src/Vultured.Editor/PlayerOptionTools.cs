namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] PlayerOptionTools() =>
    [
        Sync("project_options", "Read the player options a new player starts with: quality, text scale, high contrast, colour filter, camera shake, motion blur, sensitivity, inverted look and toggled holds.", true,
            _ => project.Settings.Options ?? new()),
        Sync("project_options_set", "Change the player options a new player starts with. Omitted ones stay. A player's own choices, saved with the game, win over them.", false,
            a => project.UpdateOptions(now => a.Flag("reset") == true ? null : now with
            {
                Quality = Choice(a, "quality", now.Quality),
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
            }).Options ?? new(),
            [Value("quality", "Low, Medium or High.", false), Number("textScale", "Size of the GUI's text, 0.75 to 2."),
                Flag("highContrast", "Draw the GUI in black, white and yellow.", false), Value("colorFilter", "None, Protanopia, Deuteranopia or Tritanopia.", false),
                Number("colorFilterStrength", "0 to 1."), Number("cameraShake", "0 to 1."), Number("motionBlur", "0 to 1."),
                Number("mouseSensitivity", "0.1 to 5, for actions with the role Look."), Number("gamepadSensitivity", "0.1 to 5, for actions with the role Look."),
                Flag("invertLookY", "Invert the vertical direction of actions with the role Look.", false), Flag("toggleHolds", "Actions with the role Hold stay down until the next press.", false),
                Flag("reset", "Go back to the neutral options and ignore the other arguments.", false)]),
    ];
}
