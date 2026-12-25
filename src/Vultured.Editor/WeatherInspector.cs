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
        if (weather is null) return;
        string? profile = weather.Profile;
        if (PickWeather("Profile", ref profile))
            // Edit mode has no simulation clock, so a timed transition would never advance.
            Try(() => MutateSettings($"Set weather to {profile}", () => weather.SetProfile(profile!, transitionSeconds: 0)));
        ImGui.SetItemTooltip("The weather the scene starts with. Clear, Rain, Snow and Storm are built in; make your own in the Assets panel.");
        var seconds = weather.TransitionSeconds;
        DragEdit("weather transition", EditorWidgets.DragFloat("Transition (s)", ref seconds, 0.05f, 0, 60),
            () => weather.TransitionSeconds = seconds);
        var seed = weather.Seed;
        DragEdit("weather seed", EditorWidgets.DragInt("Seed", ref seed, 1, 0, int.MaxValue), () =>
        {
            var now = _editScene.Weather!;
            _editScene.Weather = WeatherEditing.Create(now.Profile, Math.Max(0, seed), now.TransitionSeconds, now.Schedule);
        });
        ImGui.SetItemTooltip("Decides where lightning strikes and what a random schedule picks.");
        DrawWeatherSchedule(weather);
        ImGui.TextWrapped("Add a Weather region component to a node for a valley or a peak with a weather of its own. Cloud shadows are under Sky and clouds.");
    }

    private void DrawWeatherSchedule(WeatherSystem weather)
    {
        var schedule = weather.Schedule;
        var on = schedule is not null;
        if (EditorWidgets.CheckProperty("Change over time", ref on))
            Set(on ? new() { Entries = [new() { Profile = weather.Profile is { Length: > 0 } now ? now : nameof(WeatherPreset.Clear) }, new() { Profile = nameof(WeatherPreset.Rain) }] } : null);
        if (schedule is null || !on) return;
        if (EditorWidgets.BeginCombo("Schedule", ModeName(schedule.Mode)))
        {
            foreach (var mode in Enum.GetValues<WeatherScheduleMode>())
                if (EditorWidgets.SelectionRow(ModeName(mode), mode == schedule.Mode)) Set(schedule with { Mode = mode });
            ImGui.EndCombo();
        }
        if (schedule.Mode == WeatherScheduleMode.Sequence)
        {
            var loop = schedule.Loop;
            if (EditorWidgets.CheckProperty("Start again at the end", ref loop)) Set(schedule with { Loop = loop });
        }
        else if (schedule.Mode == WeatherScheduleMode.Day && _editScene.Rendering.TimeOfDay is null)
            ImGui.TextWrapped("The hours need Physical sky (time of day) in Sky and clouds.");

        var entries = schedule.Entries;
        for (var index = 0; index < entries.Length; index++)
        {
            ImGui.PushID(index);
            var entry = entries[index];
            if (EditorWidgets.TreeSection(EditorIcon.Clock, $"{index + 1}. {ComponentEditing.AssetKeyLabel(entry.Profile)}###entry"))
            {
                var edited = DrawScheduleEntry(entry, schedule.Mode);
                if (edited != entry) Set(schedule with { Entries = [.. entries[..index], edited, .. entries[(index + 1)..]] });
                ImGui.BeginDisabled(entries.Length == 1);
                if (EditorWidgets.Action("Remove weather", EditorTone.Danger)) Set(schedule with { Entries = [.. entries[..index], .. entries[(index + 1)..]] });
                ImGui.EndDisabled();
                ImGui.TreePop();
            }
            ImGui.PopID();
        }
        if (EditorWidgets.Action("Add weather")) Set(schedule with { Entries = [.. entries, new()] });

        // Dragging one field is one step of undo.
        void Set(WeatherSchedule? changed) =>
            Try(() => MutateSettings("Change weather schedule", () => _editScene.Weather!.Schedule = changed, mergeUndo: EditorWidgets.ContinuesEdit()));

        static string ModeName(WeatherScheduleMode mode) => mode switch
        {
            WeatherScheduleMode.Sequence => "In order",
            WeatherScheduleMode.Random => "At random",
            _ => "By hour of the day",
        };
    }

    private WeatherScheduleEntry DrawScheduleEntry(WeatherScheduleEntry entry, WeatherScheduleMode mode)
    {
        string? profile = entry.Profile;
        if (PickWeather("Weather", ref profile)) entry = entry with { Profile = profile! };
        if (mode == WeatherScheduleMode.Day)
        {
            var hour = entry.Hour;
            if (EditorWidgets.DragFloat("From hour", ref hour, 0.02f, 0, 23.99f)) entry = entry with { Hour = hour };
        }
        else
        {
            var least = entry.MinSeconds;
            if (EditorWidgets.DragFloat("Lasts at least (s)", ref least, 0.5f, 0.1f, 86400)) entry = entry with { MinSeconds = least, MaxSeconds = MathF.Max(least, entry.MaxSeconds) };
            var most = entry.MaxSeconds;
            if (EditorWidgets.DragFloat("Lasts at most (s)", ref most, 0.5f, 0.1f, 86400)) entry = entry with { MaxSeconds = most, MinSeconds = MathF.Min(most, entry.MinSeconds) };
        }
        if (mode == WeatherScheduleMode.Random)
        {
            var weight = entry.Weight;
            if (EditorWidgets.DragFloat("Chance", ref weight, 0.02f, 0, 1000)) entry = entry with { Weight = weight };
            ImGui.SetItemTooltip("Relative to the other weathers. The same one never comes twice in a row.");
        }
        var transition = entry.TransitionSeconds;
        if (EditorWidgets.DragFloat("Comes in over (s)", ref transition, 0.05f, 0, 3600)) entry = entry with { TransitionSeconds = transition };
        return entry;
    }

    /// <summary>A preset or a weather profile of the project. It keeps showing a name that a script registers.</summary>
    private bool PickWeather(string label, ref string? value)
    {
        var picked = value;
        if (!PickAsset(label, null, ref picked, WeatherEditing.Presets.Concat(_assetFiles.Where(ProjectAssets.IsWeatherProfile))) || string.IsNullOrEmpty(picked)) return false;
        value = picked;
        return true;
    }
}

internal static class WeatherEditing
{
    internal static readonly string[] Presets = Enum.GetNames<WeatherPreset>();

    /// <summary>A weather that starts with the profile a scene can name: a preset, an asset or a name scripts register.</summary>
    internal static WeatherSystem Create(string profile, int seed, float transitionSeconds, WeatherSchedule? schedule) =>
        (Enum.TryParse<WeatherPreset>(profile, out var preset) && Presets.Contains(profile) ? new(preset, seed) : new WeatherSystem(profile, seed))
        .Loaded(transitionSeconds, schedule);

    /// <summary>Refuses an asset that is missing or broken. Other names may come from a script.</summary>
    internal static void CheckProfile(string? profile, ProjectAssets assets)
    {
        if (string.IsNullOrWhiteSpace(profile)) throw new ArgumentException("Choose a weather profile.");
        if (ProjectAssets.IsWeatherProfile(profile)) assets.ReadWeatherProfile(profile);
    }
}
