using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private PlayerOptionSettings _optionsDraft = new();

    /// <summary>What a new player finds in App.Options and the settings menu. Saved with the other project settings.</summary>
    private void DrawPlayerOptions()
    {
        if (!EditorWidgets.SectionCard(EditorIcon.Settings, "Player options")) return;
        ImGui.TextWrapped("The defaults of App.Options, until the player changes them in the settings menu.");
        var options = _optionsDraft;
        options = options with { Quality = TierCombo("Quality", options.Quality, _qualityDraft.AllTiers)! };
        Check("Automatic quality", options.AutoQuality, value => options with { AutoQuality = value });
        ImGui.SetItemTooltip("Lowers the resolution, then the quality, when frames take longer than the frame rate to hold allows.");
        var rate = options.TargetFrameRate;
        if (EditorWidgets.InputInt("Frame rate to hold", ref rate))
            options = options with { TargetFrameRate = Math.Clamp(rate, PlayerOptionSettings.MinTargetFrameRate, PlayerOptionSettings.MaxTargetFrameRate) };
        Slider("Text scale", options.TextScale, PlayerOptionSettings.MinTextScale, PlayerOptionSettings.MaxTextScale, value => options with { TextScale = value });
        Check("High-contrast interface", options.HighContrast, value => options with { HighContrast = value });
        var filter = options.ColorFilter;
        if (EnumCombo("Colour filter", ref filter)) options = options with { ColorFilter = filter };
        Slider("Colour filter strength", options.ColorFilterStrength, 0, 1, value => options with { ColorFilterStrength = value });
        Slider("Camera shake", options.CameraShake, 0, 1, value => options with { CameraShake = value });
        Slider("Motion blur", options.MotionBlur, 0, 1, value => options with { MotionBlur = value });
        Slider("Mouse sensitivity", options.MouseSensitivity, PlayerOptionSettings.MinSensitivity, PlayerOptionSettings.MaxSensitivity, value => options with { MouseSensitivity = value });
        Slider("Gamepad sensitivity", options.GamepadSensitivity, PlayerOptionSettings.MinSensitivity, PlayerOptionSettings.MaxSensitivity, value => options with { GamepadSensitivity = value });
        Check("Invert vertical look", options.InvertLookY, value => options with { InvertLookY = value });
        Check("Toggle held actions", options.ToggleHolds, value => options with { ToggleHolds = value });
        Check("Subtitles", options.Subtitles, value => options with { Subtitles = value });
        Slider("Subtitle size", options.SubtitleSize, PlayerOptionSettings.MinSubtitleSize, PlayerOptionSettings.MaxSubtitleSize, value => options with { SubtitleSize = value });
        Slider("Subtitle background", options.SubtitleBackground, 0, 1, value => options with { SubtitleBackground = value });
        Check("Speaker names in subtitles", options.SubtitleNames, value => options with { SubtitleNames = value });
        _optionsDraft = options;

        void Slider(string label, float value, float min, float max, Func<float, PlayerOptionSettings> set)
        {
            if (EditorWidgets.SliderFloat(label, ref value, min, max)) options = set(Math.Clamp(value, min, max));
        }

        void Check(string label, bool value, Func<bool, PlayerOptionSettings> set)
        {
            if (EditorWidgets.CheckProperty(label, ref value)) options = set(value);
        }
    }
}
