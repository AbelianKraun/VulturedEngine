using System.Text.Json;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] MixerTools() =>
    [
        Sync("project_audio", "Read the audio mixer: its tree of buses with volume, mute, pitch, filters, reverb, compressor and ducking, and its snapshots.", true,
            _ => project.Settings.Audio ?? new()),
        Sync("project_audio_set", "Replace the audio mixer's buses and snapshots. Read project_audio first and send it back changed. Without settings it goes back to Master, Music, SFX, Voice and UI.", false,
            a => project.UpdateAudio(a.TryGetProperty("settings", out var settings) && settings.ValueKind != JsonValueKind.Null
                ? settings.Deserialize<AudioMixerSettings>(Workspace.Json) : null).Audio ?? new(),
            [new Parameter("settings", "object", "Buses [{name, parent, volume, muted, pitch, lowPass, highPass, reverb, compressor, ducking}] and snapshots [{name, buses: {busName: {volume, pitch, lowPass, highPass}}}].", false)]),
    ];
}
