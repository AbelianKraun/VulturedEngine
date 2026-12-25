using System.Globalization;
using System.Numerics;
using ImGuiNET;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private const string MixerWindow = "Mixer";
    /// <summary>The quietest level a meter shows, in dB.</summary>
    private const float MeterFloor = -60;

    private bool _mixerOpen;
    private AudioMixerSettings? _projectMixer;
    private string[]? _mixerBuses;
    private string _mixerBus = AudioMixer.MasterBus;
    private string? _mixerSnapshot;
    private (string Field, string Text)? _mixerName;
    private bool _mixerUnsaved;
    private DateTime _projectMixerStamp;
    private double _nextMixerSync, _nextMixerSave;

    /// <summary>The project's mixer, with changes of the panel that are not written yet.</summary>
    private AudioMixerSettings ProjectMixer
    {
        get
        {
            if (_projectMixer is not null) return _projectMixer;
            _projectMixerStamp = _project.SettingsStamp;
            return _projectMixer = _project.Settings.Audio ?? new();
        }
    }

    /// <summary>Takes over a mixer that the command line wrote, so that a save here does not undo it.</summary>
    private void SyncProjectMixer()
    {
        if (_projectMixer is null || _mixerUnsaved || Time.UnscaledTotal < _nextMixerSync) return;
        _nextMixerSync = Time.UnscaledTotal + .25;
        if (_project.SettingsStamp != _projectMixerStamp) _projectMixer = null;
        if (_projectMixer is null) _mixerBuses = null;
    }

    private string[] MixerBuses => _mixerBuses ??= [.. ProjectMixer.Buses.Select(bus => bus.Name)];

    private void DrawMixer()
    {
        // The file is written once the pointer lets go, not for each step of a drag.
        if (_mixerUnsaved && !ImGui.IsAnyItemActive() && Time.UnscaledTotal >= _nextMixerSave) Try(SaveMixer);
        SyncProjectMixer();
        if (!_mixerOpen) return;
        if (_assetsDockId != 0) ImGui.SetNextWindowDockID(_assetsDockId, ImGuiCond.FirstUseEver);
        else ImGui.SetNextWindowSize(new Vector2(760, 320) * Scale, ImGuiCond.FirstUseEver);
        if (EditorWidgets.BeginPanel(MixerWindow, ref _mixerOpen))
        {
            var live = _play is null ? null : Audio.Mixer;
            var mixer = live?.Settings ?? ProjectMixer;
            if (mixer.Buses.All(bus => bus.Name != _mixerBus)) _mixerBus = AudioMixer.MasterBus;
            var edited = mixer;
            DrawMixerToolbar(live, ref edited);
            ImGui.Separator();
            var wide = ImGui.GetContentRegionAvail().X > 640 * Scale;
            ImGui.BeginChild("##mixerBuses", wide ? new Vector2(ImGui.GetContentRegionAvail().X * 0.58f, 0) : new Vector2(0, ImGui.GetContentRegionAvail().Y * 0.5f));
            DrawMixerBuses(live, ref edited);
            ImGui.EndChild();
            if (wide) ImGui.SameLine();
            ImGui.BeginChild("##mixerDetails");
            DrawMixerBus(ref edited);
            DrawMixerSnapshots(live, ref edited);
            ImGui.EndChild();
            if (!ReferenceEquals(edited, mixer)) Try(() => ApplyMixer(live, edited));
        }
        EditorWidgets.EndPanel();
    }

    private void ApplyMixer(AudioMixer? live, AudioMixerSettings mixer)
    {
        mixer.Validate();
        if (live is not null) live.Settings = mixer;
        else
        {
            _projectMixer = mixer;
            _mixerBuses = null;
            _mixerUnsaved = true;
        }
    }

    private void SaveMixer()
    {
        if (!_mixerUnsaved) return;
        // A file that something else holds is tried again, but not at every frame.
        _nextMixerSave = Time.UnscaledTotal + 1;
        _projectMixer = _project.UpdateAudio(ProjectMixer).Audio;
        (_mixerUnsaved, _nextMixerSave) = (false, 0);
        _projectMixerStamp = _project.SettingsStamp;
        _mixerBuses = null;
    }

    private void DrawMixerToolbar(AudioMixer? live, ref AudioMixerSettings mixer)
    {
        if (EditorWidgets.Toolbar(EditorIcon.Plus, "Add bus")) mixer = MixerEditing.Add(mixer, _mixerBus, out _mixerBus);
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.Trash2, "Remove bus", EditorTone.Danger, enabled: _mixerBus != AudioMixer.MasterBus)) mixer = MixerEditing.Remove(mixer, _mixerBus);
        ImGui.SameLine();
        if (live is null) ImGui.TextColored(Muted, "Meters move while the game plays.");
        else
        {
            if (EditorWidgets.Action("Keep in project")) Try(() =>
            {
                (_projectMixer, _mixerUnsaved) = (live.Settings, true);
                SaveMixer();
                Report("Saved the mixer of the running game to the project");
            });
            ImGui.SameLine();
            EditorWidgets.ColoredText(Muted, live.Snapshot is { } snapshot ? $"Playing: '{snapshot}' at {live.TransitionProgress:P0}" : "Playing: changes last until Stop.");
        }
    }

    private void DrawMixerBuses(AudioMixer? live, ref AudioMixerSettings mixer)
    {
        if (!ImGui.BeginTable("##buses", 5, ImGuiTableFlags.SizingStretchProp)) return;
        ImGui.TableSetupColumn("Bus", ImGuiTableColumnFlags.WidthStretch, 1.1f);
        ImGui.TableSetupColumn("Level", ImGuiTableColumnFlags.WidthStretch, 1.4f);
        ImGui.TableSetupColumn("Volume", ImGuiTableColumnFlags.WidthStretch, 1);
        ImGui.TableSetupColumn("Mute", ImGuiTableColumnFlags.WidthFixed, 40 * Scale);
        ImGui.TableSetupColumn("Solo", ImGuiTableColumnFlags.WidthFixed, 40 * Scale);
        ImGui.TableHeadersRow();
        foreach (var (bus, depth) in MixerEditing.Tree(mixer).ToArray())
        {
            ImGui.PushID(bus.Name);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var indent = depth * 14 * Scale;
            if (indent > 0) ImGui.Indent(indent);
            ImGui.AlignTextToFramePadding();
            if (EditorWidgets.SelectionRow(bus.Name, bus.Name == _mixerBus))
            {
                _mixerBus = bus.Name;
                _mixerName = null;
            }
            if (indent > 0) ImGui.Unindent(indent);
            var running = live?.Find(bus.Name);
            ImGui.TableNextColumn();
            DrawMeter(running);
            ImGui.TableNextColumn();
            ImGui.SetNextItemWidth(-1);
            var volume = bus.Volume;
            if (EditorWidgets.DragFloat("##volume", ref volume, 0.005f, 0, AudioBusSettings.MaxVolume, $"%.2f  ({Decibels(volume)})", ImGuiSliderFlags.AlwaysClamp))
                mixer = MixerEditing.Change(mixer, bus.Name, item => item with { Volume = volume });
            ImGui.TableNextColumn();
            var muted = bus.Muted;
            if (EditorWidgets.Toggle("##mute", ref muted)) mixer = MixerEditing.Change(mixer, bus.Name, item => item with { Muted = muted });
            ImGui.TableNextColumn();
            // Solo is for listening while the game plays, so it is not a setting.
            var solo = running?.Solo == true;
            ImGui.BeginDisabled(running is null);
            if (EditorWidgets.Toggle("##solo", ref solo)) running!.Solo = solo;
            ImGui.EndDisabled();
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    private static string Decibels(float level) => level <= 0 ? "-inf dB" : (20 * MathF.Log10(level)).ToString("0.0", CultureInfo.InvariantCulture) + " dB";

    /// <summary>The average as a bar and the peak as a line, on a scale in dB; red from full scale on.</summary>
    private void DrawMeter(AudioBus? bus)
    {
        var size = new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight());
        var min = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        if (!ImGui.IsItemVisible()) return;
        var draw = ImGui.GetWindowDrawList();
        var inset = new Vector2(0, 4 * Scale);
        draw.AddRectFilled(min + inset, min + size - inset, ImGui.GetColorU32(ImGuiCol.FrameBg), 2 * Scale);
        if (bus is null) return;
        var (peak, rms) = (bus.Peak, bus.Rms);
        var color = peak >= 1 ? EditorPalette.Red : peak >= 0.7f ? EditorPalette.Warning : EditorPalette.Green;
        if (At(rms) is var average and > 0) draw.AddRectFilled(min + inset, new(min.X + size.X * average, min.Y + size.Y - inset.Y), ImGui.GetColorU32(color), 2 * Scale);
        if (At(peak) is var top and > 0)
            draw.AddRectFilled(new(min.X + size.X * top - 2 * Scale, min.Y + inset.Y), new(min.X + size.X * top, min.Y + size.Y - inset.Y), ImGui.GetColorU32(color));
        if (ImGui.IsItemHovered()) EditorWidgets.SetTooltip($"Peak {Decibels(peak)}, average {Decibels(rms)}\nVolume in effect {bus.EffectiveVolume:0.00}, of which ducking leaves {bus.DuckedVolume:P0}");

        static float At(float level) => level <= 0 ? 0 : Math.Clamp(1 - 20 * MathF.Log10(level) / MeterFloor, 0, 1);
    }

    private void DrawMixerBus(ref AudioMixerSettings mixer)
    {
        if (mixer.Buses.FirstOrDefault(item => item.Name == _mixerBus) is not { } bus) return;
        var before = bus;
        EditorWidgets.Section(EditorIcon.Volume2, bus.Name);
        ImGui.PushID("bus");
        if (bus.Name != AudioMixer.MasterBus)
        {
            if (RenameField("Name", bus.Name) is { } name)
            {
                try
                {
                    mixer = MixerEditing.Rename(mixer, bus.Name, name);
                    _mixerBus = name;
                    ImGui.PopID();
                    return;
                }
                catch (ArgumentException error) { Report(error.Message, true); }
            }
            if (EditorWidgets.BeginCombo("Plays into", bus.Parent!))
            {
                foreach (var other in mixer.Buses)
                    if (!IsUnder(mixer, other, bus.Name) && EditorWidgets.SelectionRow(other.Name, other.Name == bus.Parent)) bus = bus with { Parent = other.Name };
                ImGui.EndCombo();
            }
        }
        bus = bus with { Pitch = Drag("Pitch", bus.Pitch, 0.005f, AudioBusSettings.MinPitch, AudioBusSettings.MaxPitch) };
        bus = bus with { LowPass = Cutoff("Low-pass (Hz)", bus.LowPass), HighPass = Cutoff("High-pass (Hz)", bus.HighPass) };

        var reverbs = bus.Reverb is not null;
        if (EditorWidgets.CheckProperty("Reverb", ref reverbs)) bus = bus with { Reverb = reverbs ? new() : null };
        if (bus.Reverb is { } reverb)
            bus = bus with
            {
                Reverb = new()
                {
                    Mix = Drag("Reverb mix", reverb.Mix, 0.005f, 0, 1), Decay = Drag("Reverb decay (s)", reverb.Decay, 0.02f, 0.1f, 20),
                    Damping = Drag("Reverb damping", reverb.Damping, 0.005f, 0, 1),
                },
            };
        var compresses = bus.Compressor is not null;
        if (EditorWidgets.CheckProperty("Compressor", ref compresses)) bus = bus with { Compressor = compresses ? new() : null };
        if (bus.Compressor is { } compressor)
        {
            bus = bus with
            {
                Compressor = new()
                {
                    Threshold = Drag("Threshold (dB)", compressor.Threshold, 0.1f, -60, 0),
                    Ratio = Drag("Ratio", compressor.Ratio, 0.05f, 1, AudioCompressorSettings.LimiterRatio),
                    Attack = Drag("Attack (s)", compressor.Attack, 0.001f, 0, 1), Release = Drag("Release (s)", compressor.Release, 0.002f, 0.001f, 1),
                    Makeup = Drag("Makeup (dB)", compressor.Makeup, 0.1f, -24, 24),
                },
            };
            if (EditorWidgets.Action("Make it a limiter")) bus = bus with { Compressor = AudioCompressorSettings.Limiter() };
        }
        bus = DrawDucking(mixer, bus);
        ImGui.PopID();
        if (bus != before) mixer = MixerEditing.Change(mixer, bus.Name, _ => bus);
    }

    private static AudioBusSettings DrawDucking(AudioMixerSettings mixer, AudioBusSettings bus)
    {
        for (var index = 0; index < bus.Ducking.Length; index++)
        {
            ImGui.PushID(index);
            var duck = bus.Ducking[index];
            var before = duck;
            if (EditorWidgets.BeginCombo("Ducked by", duck.By))
            {
                foreach (var other in mixer.Buses)
                    if (other.Name != bus.Name && EditorWidgets.SelectionRow(other.Name, other.Name == duck.By)) duck = duck with { By = other.Name };
                ImGui.EndCombo();
            }
            duck = duck with
            {
                Volume = Drag("Ducked volume", duck.Volume, 0.005f, 0, 1), Threshold = Drag("Duck threshold", duck.Threshold, 0.001f, 0, 1),
                Attack = Drag("Duck attack (s)", duck.Attack, 0.005f, 0, 10), Release = Drag("Duck release (s)", duck.Release, 0.005f, 0, 10),
            };
            var removed = EditorWidgets.Action("Remove ducking", EditorTone.Danger);
            ImGui.PopID();
            if (removed) return bus with { Ducking = [.. bus.Ducking.Where((_, at) => at != index)] };
            if (duck != before) return bus with { Ducking = [.. bus.Ducking.Select((item, at) => at == index ? duck : item)] };
        }
        var causes = mixer.Buses.Where(other => other.Name != bus.Name && other.Name != AudioMixer.MasterBus).ToArray();
        if (causes.Length == 0 || !EditorWidgets.Action("Add ducking")) return bus;
        var by = causes.FirstOrDefault(other => other.Name == AudioMixer.VoiceBus) ?? causes[0];
        return bus with { Ducking = [.. bus.Ducking, new() { By = by.Name }] };
    }

    private void DrawMixerSnapshots(AudioMixer? live, ref AudioMixerSettings mixer)
    {
        EditorWidgets.Section(EditorIcon.SlidersVertical, "Snapshots");
        ImGui.PushID("snapshots");
        if (EditorWidgets.Action("Add snapshot")) mixer = MixerEditing.AddSnapshot(mixer, out _mixerSnapshot!);
        if (live?.Snapshot is not null)
        {
            ImGui.SameLine();
            if (EditorWidgets.Action("Back to the buses")) live.TransitionTo(null, 1);
        }
        foreach (var snapshot in mixer.Snapshots)
        {
            ImGui.PushID(snapshot.Name);
            var open = snapshot.Name == _mixerSnapshot;
            if (EditorWidgets.SelectionRow(snapshot.Name, open)) _mixerSnapshot = open ? null : snapshot.Name;
            if (open) DrawMixerSnapshot(live, snapshot, ref mixer);
            ImGui.PopID();
        }
        ImGui.PopID();
    }

    private void DrawMixerSnapshot(AudioMixer? live, AudioSnapshotSettings snapshot, ref AudioMixerSettings mixer)
    {
        if (RenameField("Snapshot name", snapshot.Name) is { } name)
        {
            mixer = MixerEditing.ChangeSnapshot(mixer, snapshot.Name, item => item with { Name = name });
            _mixerSnapshot = name;
            return;
        }
        if (live is not null && EditorWidgets.Action("Fade to it")) live.TransitionTo(snapshot.Name, 1);
        if (live is not null) ImGui.SameLine();
        if (EditorWidgets.Action("Remove snapshot", EditorTone.Danger))
        {
            mixer = MixerEditing.ChangeSnapshot(mixer, snapshot.Name, _ => null);
            return;
        }
        foreach (var (bus, _) in MixerEditing.Tree(mixer).ToArray())
        {
            ImGui.PushID(bus.Name);
            var state = snapshot.Buses.GetValueOrDefault(bus.Name);
            var set = state is not null;
            if (EditorWidgets.CheckProperty(bus.Name, ref set)) mixer = MixerEditing.ChangeState(mixer, snapshot.Name, bus.Name, set ? new() : null);
            else if (state is not null)
            {
                var changed = new AudioBusState
                {
                    Volume = Drag("Volume x", state.Volume, 0.005f, 0, AudioBusSettings.MaxVolume),
                    Pitch = Drag("Pitch x", state.Pitch, 0.005f, AudioBusSettings.MinPitch, AudioBusSettings.MaxPitch),
                    LowPass = Cutoff("Low-pass (Hz)", state.LowPass), HighPass = Cutoff("High-pass (Hz)", state.HighPass),
                };
                if (changed != state) mixer = MixerEditing.ChangeState(mixer, snapshot.Name, bus.Name, changed);
            }
            ImGui.PopID();
        }
    }

    /// <summary>A name that takes effect when the field is left; null until then.</summary>
    private string? RenameField(string label, string name)
    {
        var text = _mixerName is { } typed && typed.Field == label ? typed.Text : name;
        if (EditorWidgets.InputText(label, ref text, 65)) _mixerName = (label, text);
        if (!ImGui.IsItemDeactivated()) return null;
        _mixerName = null;
        text = text.Trim();
        return text.Length > 0 && text != name ? text : null;
    }

    private static bool IsUnder(AudioMixerSettings mixer, AudioBusSettings bus, string name)
    {
        for (var above = bus; above is not null; above = mixer.Buses.FirstOrDefault(other => other.Name == above.Parent))
            if (above.Name == name) return true;
        return false;
    }

    private static float Drag(string label, float value, float speed, float minimum, float maximum)
    {
        EditorWidgets.DragFloat(label, ref value, speed, minimum, maximum, "%.3g", ImGuiSliderFlags.AlwaysClamp);
        return value;
    }

    /// <summary>A cutoff, 0 for off: a filter switched on starts where it is just heard.</summary>
    private static float Cutoff(string label, float value)
    {
        if (!EditorWidgets.DragFloat(label, ref value, 10, 0, AudioBusSettings.MaxCutoff, value <= 0 ? "Off" : "%.0f", ImGuiSliderFlags.AlwaysClamp)) return value;
        return value < AudioBusSettings.MinCutoff ? 0 : value;
    }
}
