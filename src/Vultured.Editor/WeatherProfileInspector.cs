using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private WeatherProfile? _weatherProfileDraft;

    /// <summary>Edits the draft of the selected weather profile. Nothing reaches the file before Save.</summary>
    private void DrawWeatherProfile(string key)
    {
        var profile = _weatherProfileDraft!;
        EditorWidgets.Section(EditorIcon.Droplets, "Weather profile");
        if (EditorWidgets.BeginCombo("Start from", "Choose a preset"))
        {
            foreach (var preset in Enum.GetValues<WeatherPreset>())
                if (EditorWidgets.SelectionRow(preset.ToString(), false)) profile = WeatherProfile.From(preset) with { Sounds = profile.Sounds };
            ImGui.EndCombo();
        }
        if (EditorWidgets.BeginCombo("Cloud type", profile.Clouds.ToString()))
        {
            foreach (var type in Enum.GetValues<WeatherClouds>())
                if (EditorWidgets.SelectionRow(type.ToString(), type == profile.Clouds)) profile = profile with { Clouds = type };
            ImGui.EndCombo();
        }
        ImGui.SetItemTooltip("Scene keeps the one under Sky and clouds. The browser draws layered clouds for all of them.");
        Share("Cloud coverage", profile.CloudCoverage, value => profile with { CloudCoverage = value });
        Share("Cloud darkness", profile.CloudDarkness, value => profile with { CloudDarkness = value });
        var wind = profile.Wind;
        if (EditorWidgets.DragFloat2("Wind XZ (m/s)", ref wind, 0.05f)) profile = profile with { Wind = wind };
        Share("Gustiness", profile.Gustiness, value => profile with { Gustiness = value });
        ImGui.SetItemTooltip("Adds to the gustiness of the scene's wind.");
        Share("Rain", profile.Rain, value => profile with { Rain = value });
        Share("Snow", profile.Snow, value => profile with { Snow = value });
        Share("Wetness", profile.Wetness, value => profile with { Wetness = value });
        Share("Puddles", profile.Puddles, value => profile with { Puddles = value });
        ImGui.SetItemTooltip("Share of the puddles that wet, level ground gets.");
        Share("Snow cover", profile.SnowCover, value => profile with { SnowCover = value });
        Number("Fog density", profile.FogDensity, 0.0002f, 0, 1, value => profile with { FogDensity = value });
        ImGui.SetItemTooltip("Adds to the density of the scene's volumetric fog, which must be on.");
        Share("Sun intensity", profile.SunIntensity, value => profile with { SunIntensity = value });
        var tint = profile.SkyTint;
        if (EditorWidgets.ColorEdit3("Sky tint", ref tint, ColorFlags)) profile = profile with { SkyTint = tint };
        Number("Exposure offset (stops)", profile.ExposureOffset, 0.01f, -10, 10, value => profile with { ExposureOffset = value });
        Number("Lightning per minute", profile.LightningRate, 0.05f, 0, 600, value => profile with { LightningRate = value });
        profile = profile with { Sounds = DrawWeatherSounds(profile.Sounds) };
        _weatherProfileDraft = profile;

        string? problem = null;
        try { profile.Validate(); }
        catch (ArgumentException error) { problem = error.Message; }
        if (problem is not null) EditorWidgets.ErrorText(problem);
        ImGui.BeginDisabled(problem is not null);
        if (EditorWidgets.Action("Save weather profile", EditorTone.Primary)) Try(() =>
        {
            using (_project.Lock()) _assets.WriteWeatherProfile(key, profile, overwrite: true);
            _editScene.Weather?.Profiles.Reload();
            RefreshAssetResources();
            Report($"Saved {key}");
        });
        ImGui.EndDisabled();

        void Share(string label, float value, Func<float, WeatherProfile> change) => Number(label, value, 0.005f, 0, 1, change);

        void Number(string label, float value, float speed, float min, float max, Func<float, WeatherProfile> change)
        {
            if (EditorWidgets.DragFloat(label, ref value, speed, min, max)) profile = change(Math.Clamp(value, min, max));
        }
    }

    private WeatherSound[] DrawWeatherSounds(WeatherSound[] sounds)
    {
        if (!EditorWidgets.TreeSection(EditorIcon.AudioWaveform, $"Sounds ({sounds.Length})###sounds")) return sounds;
        for (var index = 0; index < sounds.Length; index++)
        {
            ImGui.PushID(index);
            var sound = sounds[index];
            string? clip = sound.Clip;
            if (PickAsset($"Sound {index + 1}", "Remove", ref clip, _audioClips) && clip is null)
            {
                sounds = [.. sounds[..index], .. sounds[(index + 1)..]];
                ImGui.PopID();
                break;
            }
            var volume = sound.Volume;
            EditorWidgets.DragFloat("Volume", ref volume, 0.01f, 0, 4);
            var bus = sound.Bus;
            if (EditorWidgets.BeginCombo("Bus", MixerBuses.Contains(bus) ? bus : $"{bus} (missing: plays on {AudioMixer.MasterBus})"))
            {
                foreach (var choice in MixerBuses)
                    if (EditorWidgets.SelectionRow(choice, choice == sound.Bus)) bus = choice;
                ImGui.EndCombo();
            }
            var edited = sound with { Clip = clip!, Volume = MathF.Max(0, volume), Bus = bus };
            if (edited != sound) sounds = [.. sounds[..index], edited, .. sounds[(index + 1)..]];
            ImGui.PopID();
        }
        string? added = null;
        if (PickAsset("Add sound", "Choose a sound", ref added, _audioClips) && added is not null) sounds = [.. sounds, new() { Clip = added }];
        ImGui.TextWrapped("They loop while the weather is here and fade with it.");
        ImGui.TreePop();
        return sounds;
    }
}
