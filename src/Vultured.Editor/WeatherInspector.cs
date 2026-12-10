using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private void DrawWeatherInspector()
    {
        var weather = _editScene.Weather;
        var enabled = weather is not null;
        if (EditorWidgets.CheckProperty("Weather enabled", ref enabled))
            Try(() => MutateSettings(enabled ? "Enable weather" : "Disable weather", () => _editScene.Weather = enabled ? new WeatherSystem() : null));
        if (weather is not null)
        {
            if (EditorWidgets.BeginCombo("Preset", weather.Preset.ToString()))
            {
                foreach (var preset in Enum.GetValues<WeatherPreset>())
                    if (EditorWidgets.SelectionRow(preset.ToString(), preset == weather.Preset))
                        // Edit mode has no simulation clock, so a timed transition would never advance.
                        Try(() => MutateSettings($"Set weather to {preset}", () => weather.SetPreset(preset, transitionSeconds: 0)));
                ImGui.EndCombo();
            }
            var seconds = weather.TransitionSeconds;
            DragEdit("weather transition", EditorWidgets.DragFloat("Transition (s)", ref seconds, 0.05f, 0, 60),
                () => weather.TransitionSeconds = seconds);
        }
    }
}
