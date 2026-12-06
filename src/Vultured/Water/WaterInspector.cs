using ImGuiNET;

namespace Vultured;

internal static class WaterInspector
{
    internal static OceanSettings DrawSettings(OceanSettings settings, Action<string, bool, OceanSettings>? edit = null)
    {
        var preset = settings.Preset;
        if (ImGui.BeginCombo("Preset", preset.ToString()))
        {
            foreach (var choice in Enum.GetValues<WaterPreset>())
                if (ImGui.Selectable(choice.ToString(), choice == preset) && choice != preset)
                {
                    preset = choice;
                    edit?.Invoke("ocean preset", true, settings with { Preset = preset });
                }
            ImGui.EndCombo();
        }
        var speed = settings.WindSpeed;
        var direction = settings.WindDirectionDegrees;
        ImGui.BeginDisabled(preset != WaterPreset.Realistic);
        var speedChanged = ImGui.SliderFloat("Wind speed (m/s)", ref speed, 0, 35, "%.1f");
        edit?.Invoke("ocean wind speed", speedChanged, settings with { Preset = preset, WindSpeed = speed });
        var directionChanged = ImGui.SliderFloat("Wind direction (deg)", ref direction, 0, 359.9f, "%.1f");
        edit?.Invoke("ocean wind direction", directionChanged, settings with { Preset = preset, WindSpeed = speed, WindDirectionDegrees = direction });
        ImGui.EndDisabled();
        return settings with { Preset = preset, WindSpeed = speed, WindDirectionDegrees = direction };
    }
}
