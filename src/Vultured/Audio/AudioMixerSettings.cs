using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>The project's mixer: its tree of buses and its snapshots. A running game reads and changes it as <c>App.Mixer</c>.</summary>
public sealed record AudioMixerSettings
{
    public const int MaxBuses = 64;

    /// <summary>The buses in display order. <see cref="AudioMixer.Master"/> is always one of them and the only one without a parent.</summary>
    public AudioBusSettings[] Buses { get; init; } =
    [
        new() { Name = AudioMixer.MasterBus },
        new() { Name = AudioMixer.MusicBus, Parent = AudioMixer.MasterBus },
        new() { Name = AudioMixer.SfxBus, Parent = AudioMixer.MasterBus },
        new() { Name = AudioMixer.VoiceBus, Parent = AudioMixer.MasterBus },
        new() { Name = AudioMixer.UiBus, Parent = AudioMixer.MasterBus },
    ];

    public AudioSnapshotSettings[] Snapshots { get; init; } = [];

    /// <exception cref="ArgumentException">A name, a parent or a number is not usable; the message says which.</exception>
    public void Validate()
    {
        if (Buses is null || Snapshots is null) throw new ArgumentException("A mixer needs a list of buses and a list of snapshots.");
        if (Buses.Length > MaxBuses) throw new ArgumentException($"A mixer has at most {MaxBuses} buses.");
        foreach (var bus in Buses) CheckName(bus?.Name, "bus");
        if (Buses.Select(bus => bus.Name).Distinct(StringComparer.Ordinal).Count() != Buses.Length) throw new ArgumentException("Audio bus names must be unique.");
        var parents = Buses.ToDictionary(bus => bus.Name, bus => bus.Parent, StringComparer.Ordinal);
        if (!parents.ContainsKey(AudioMixer.MasterBus)) throw new ArgumentException($"The mixer must keep the '{AudioMixer.MasterBus}' bus.");
        foreach (var bus in Buses)
        {
            bus.Validate();
            if (bus.Name == AudioMixer.MasterBus)
            {
                if (bus.Parent is not null) throw new ArgumentException($"The '{AudioMixer.MasterBus}' bus has no parent.");
                continue;
            }
            var above = bus.Parent;
            for (var steps = 0; above != AudioMixer.MasterBus; steps++)
            {
                if (above is null || !parents.TryGetValue(above, out var next)) throw new ArgumentException($"The parent of audio bus '{bus.Name}' does not exist.");
                if (steps > Buses.Length) throw new ArgumentException($"Audio bus '{bus.Name}' is inside itself.");
                above = next;
            }
            foreach (var duck in bus.Ducking)
                if (!parents.ContainsKey(duck.By)) throw new ArgumentException($"Audio bus '{bus.Name}' is ducked by '{duck.By}', which does not exist.");
        }
        foreach (var snapshot in Snapshots)
        {
            CheckName(snapshot?.Name, "snapshot");
            snapshot!.Validate();
        }
        if (Snapshots.Select(snapshot => snapshot.Name).Distinct(StringComparer.Ordinal).Count() != Snapshots.Length)
            throw new ArgumentException("Audio snapshot names must be unique.");
    }

    internal static void CheckName(string? name, string kind)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || name != name.Trim() || name.Any(char.IsControl))
            throw new ArgumentException($"An audio {kind} needs a name of up to 64 printable characters.");
    }

    internal static void Range(float value, string name, float minimum, float maximum)
    {
        if (!float.IsFinite(value) || value < minimum || value > maximum)
            throw new ArgumentException($"{name} must be between {minimum} and {maximum}.");
    }
}

/// <summary>One bus of the project's mixer. Its sounds and child buses are summed, then filtered, compressed, given reverb and turned up or down.</summary>
public sealed record AudioBusSettings
{
    public const float MaxVolume = 4;
    public const float MinPitch = 0.1f, MaxPitch = 4;
    /// <summary>The range of filter cutoffs in Hz.</summary>
    public const float MinCutoff = 10, MaxCutoff = 22000;

    public string Name { get; init; } = "";
    /// <summary>The bus this one plays into; null only for the master.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Parent { get; init; }
    /// <summary>Loudness as a factor, 1 unchanged.</summary>
    public float Volume { get; init; } = 1;
    public bool Muted { get; init; }
    /// <summary>Speed and pitch of the sounds under the bus, on top of their own.</summary>
    public float Pitch { get; init; } = 1;
    /// <summary>Cuts what lies above this frequency in Hz. 0 is off.</summary>
    public float LowPass { get; init; }
    /// <summary>Cuts what lies below this frequency in Hz. 0 is off.</summary>
    public float HighPass { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AudioReverbSettings? Reverb { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AudioCompressorSettings? Compressor { get; init; }
    /// <summary>The buses that turn this one down while they play.</summary>
    public AudioDuckingSettings[] Ducking { get; init; } = [];

    public void Validate()
    {
        AudioMixerSettings.Range(Volume, "The bus volume", 0, MaxVolume);
        AudioMixerSettings.Range(Pitch, "The bus pitch", MinPitch, MaxPitch);
        CheckCutoff(LowPass, "The low-pass cutoff");
        CheckCutoff(HighPass, "The high-pass cutoff");
        Reverb?.Validate();
        Compressor?.Validate();
        if (Ducking is null) throw new ArgumentException("The ducking list of an audio bus cannot be null.");
        foreach (var duck in Ducking)
        {
            duck.Validate();
            if (duck.By == Name) throw new ArgumentException($"Audio bus '{Name}' cannot duck itself.");
        }
    }

    internal static void CheckCutoff(float value, string name)
    {
        if (value != 0) AudioMixerSettings.Range(value, name + " in Hz, when not 0 for off,", MinCutoff, MaxCutoff);
    }
}

/// <summary>Reverberation added to a bus, on top of the sound itself.</summary>
public sealed record AudioReverbSettings
{
    /// <summary>Loudness of the reverberation next to the dry sound, 0 to 1.</summary>
    public float Mix { get; init; } = 0.3f;
    /// <summary>Seconds until the reverberation has faded by 60 dB.</summary>
    public float Decay { get; init; } = 1.5f;
    /// <summary>How fast the high frequencies die away compared with the low ones: 0 evenly, as in tiles, 1 at once, as in a carpeted room.</summary>
    public float Damping { get; init; } = 0.4f;

    public void Validate()
    {
        AudioMixerSettings.Range(Mix, "The reverb mix", 0, 1);
        AudioMixerSettings.Range(Decay, "The reverb decay", 0.1f, 20);
        AudioMixerSettings.Range(Damping, "The reverb damping", 0, 1);
    }
}

/// <summary>Turns a bus down while it is louder than a threshold. <see cref="Limiter"/> gives one that never lets it pass a level.</summary>
public sealed record AudioCompressorSettings
{
    /// <summary>From this ratio on, the compressor is a limiter: nothing above the threshold remains.</summary>
    public const float LimiterRatio = 20;

    /// <summary>Level in dB, 0 being full scale, above which the bus is turned down.</summary>
    public float Threshold { get; init; } = -18;
    /// <summary>How many dB over the threshold go in for each one that comes out.</summary>
    public float Ratio { get; init; } = 4;
    /// <summary>Seconds to turn down.</summary>
    public float Attack { get; init; } = 0.01f;
    /// <summary>Seconds to come back up.</summary>
    public float Release { get; init; } = 0.2f;
    /// <summary>Gain in dB after the compression.</summary>
    public float Makeup { get; init; }

    /// <summary>A limiter that holds the bus at <paramref name="ceiling"/> dB.</summary>
    public static AudioCompressorSettings Limiter(float ceiling = -1) => new() { Threshold = ceiling, Ratio = LimiterRatio, Attack = 0, Release = 0.1f };

    public void Validate()
    {
        AudioMixerSettings.Range(Threshold, "The compressor threshold in dB", -60, 0);
        AudioMixerSettings.Range(Ratio, "The compressor ratio", 1, LimiterRatio);
        AudioMixerSettings.Range(Attack, "The compressor attack in seconds", 0, 1);
        AudioMixerSettings.Range(Release, "The compressor release in seconds", 0.001f, 1);
        AudioMixerSettings.Range(Makeup, "The compressor makeup gain in dB", -24, 24);
    }

    /// <summary>The change in dB for a level in dB, before attack and release.</summary>
    internal float GainAt(float level) => level <= Threshold ? 0
        : (Threshold - level) * (Ratio >= LimiterRatio ? 1 : 1 - 1 / Ratio);
}

/// <summary>Turns a bus down while another one plays, such as the music under a voice.</summary>
public sealed record AudioDuckingSettings
{
    /// <summary>The bus that causes it.</summary>
    public string By { get; init; } = AudioMixer.VoiceBus;
    /// <summary>What remains of the volume meanwhile, as a factor.</summary>
    public float Volume { get; init; } = 0.3f;
    /// <summary>The peak level from which the other bus counts as playing, 0 to 1.</summary>
    public float Threshold { get; init; } = 0.01f;
    /// <summary>Seconds to turn down.</summary>
    public float Attack { get; init; } = 0.1f;
    /// <summary>Seconds to come back up.</summary>
    public float Release { get; init; } = 0.6f;

    public void Validate()
    {
        AudioMixerSettings.CheckName(By, "bus");
        AudioMixerSettings.Range(Volume, "The ducked volume", 0, 1);
        AudioMixerSettings.Range(Threshold, "The ducking threshold", 0, 1);
        AudioMixerSettings.Range(Attack, "The ducking attack in seconds", 0, 10);
        AudioMixerSettings.Range(Release, "The ducking release in seconds", 0, 10);
    }
}

/// <summary>
/// A named state of the mixer, such as "Paused" or "Underwater". It works on top of the buses' own values, so it neither
/// overwrites nor saves them: volumes and pitches multiply, and the stronger filter wins. Buses it leaves out stay as they are.
/// </summary>
public sealed record AudioSnapshotSettings
{
    public string Name { get; init; } = "";
    public Dictionary<string, AudioBusState> Buses { get; init; } = [];

    public void Validate()
    {
        AudioMixerSettings.CheckName(Name, "snapshot");
        if (Buses is null) throw new ArgumentException($"Audio snapshot '{Name}' has no list of buses.");
        foreach (var (bus, state) in Buses)
        {
            AudioMixerSettings.CheckName(bus, "bus");
            state.Validate();
        }
    }
}

/// <summary>What a snapshot does to one bus.</summary>
public sealed record AudioBusState
{
    internal static readonly AudioBusState Neutral = new();

    /// <summary>Multiplies the volume of the bus. 0 silences it.</summary>
    public float Volume { get; init; } = 1;
    /// <summary>Multiplies the pitch of the bus.</summary>
    public float Pitch { get; init; } = 1;
    /// <inheritdoc cref="AudioBusSettings.LowPass"/>
    public float LowPass { get; init; }
    /// <inheritdoc cref="AudioBusSettings.HighPass"/>
    public float HighPass { get; init; }

    public void Validate()
    {
        AudioMixerSettings.Range(Volume, "The snapshot volume", 0, AudioBusSettings.MaxVolume);
        AudioMixerSettings.Range(Pitch, "The snapshot pitch", AudioBusSettings.MinPitch, AudioBusSettings.MaxPitch);
        AudioBusSettings.CheckCutoff(LowPass, "The snapshot low-pass cutoff");
        AudioBusSettings.CheckCutoff(HighPass, "The snapshot high-pass cutoff");
    }

    /// <summary>Between two states; cutoffs move by octaves, from the open end of the range when a filter is off.</summary>
    internal static AudioBusState Lerp(AudioBusState from, AudioBusState to, float share) => share <= 0 ? from : share >= 1 ? to : new()
    {
        Volume = float.Lerp(from.Volume, to.Volume, share),
        Pitch = float.Lerp(from.Pitch, to.Pitch, share),
        LowPass = AudioFilter.LerpLowPass(from.LowPass, to.LowPass, share),
        HighPass = AudioFilter.LerpHighPass(from.HighPass, to.HighPass, share),
    };
}

/// <summary>The arithmetic of cutoffs in Hz where 0 stands for no filter.</summary>
internal static class AudioFilter
{
    public static float LerpLowPass(float from, float to, float share) => Lerp(from, to, share, AudioBusSettings.MaxCutoff);
    public static float LerpHighPass(float from, float to, float share) => Lerp(from, to, share, AudioBusSettings.MinCutoff);

    /// <summary>The cutoff of two low-passes in effect at once: the lower one.</summary>
    public static float LowPass(float first, float second) => first <= 0 ? second : second <= 0 ? first : MathF.Min(first, second);
    public static float HighPass(float first, float second) => MathF.Max(first, second);

    private static float Lerp(float from, float to, float share, float open)
    {
        if (from <= 0 && to <= 0) return 0;
        from = from <= 0 ? open : from;
        to = to <= 0 ? open : to;
        var cutoff = from * MathF.Pow(to / from, share);
        return cutoff == open ? 0 : cutoff;
    }
}
