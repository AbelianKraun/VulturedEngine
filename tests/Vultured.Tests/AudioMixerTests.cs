using System.Numerics;

namespace Vultured.Tests;

/// <summary>The mixer, read as numbers: every test asks for the samples instead of opening a sound card.</summary>
public sealed class AudioMixerTests : IDisposable
{
    private const float Tolerance = 0.002f;
    private readonly AudioDevice _device = new(output: false);
    private readonly List<AudioSource> _sources = [];

    public void Dispose()
    {
        foreach (var source in _sources) source.Dispose();
        _device.Dispose();
    }

    /// <summary>A stereo clip that holds one level, so what comes out is the product of the gains.</summary>
    internal static PcmData Level(float level, float seconds = 1)
    {
        var samples = new short[(int)(seconds * AudioRenderer.SampleRate) * 2];
        Array.Fill(samples, (short)MathF.Round(level * 32768));
        return new(samples, 2, AudioRenderer.SampleRate);
    }

    internal static PcmData Sine(float frequency, float amplitude = 0.5f, int channels = 2, float seconds = 1)
    {
        var frames = (int)(seconds * AudioRenderer.SampleRate);
        var samples = new short[frames * channels];
        for (var frame = 0; frame < frames; frame++)
            for (var channel = 0; channel < channels; channel++)
                samples[frame * channels + channel] = (short)MathF.Round(MathF.Sin(MathF.Tau * frequency * frame / AudioRenderer.SampleRate) * amplitude * 32767);
        return new(samples, channels, AudioRenderer.SampleRate);
    }

    private AudioSource Play(PcmData pcm, string bus, bool loop = true)
    {
        var source = new AudioSource(_device, new SoundBuffer(_device, pcm)) { Bus = bus, Loop = loop };
        _sources.Add(source);
        source.Play();
        return source;
    }

    private float Last(double seconds = 0.1) => _device.Render(seconds)[^2];

    internal static float Rms(ReadOnlySpan<float> stereo)
    {
        double sum = 0;
        foreach (var sample in stereo) sum += sample * sample;
        return (float)Math.Sqrt(sum / stereo.Length);
    }

    private float SettledRms()
    {
        _device.Render(0.3);
        return Rms(_device.Render(0.5));
    }

    [Fact]
    public void Volumes_multiply_down_the_tree_and_sounds_add_up()
    {
        var mixer = _device.Mixer;
        mixer.Add("Steps", AudioMixer.SfxBus).Volume = 0.5f;
        mixer[AudioMixer.SfxBus].Volume = 0.5f;
        mixer.Master.Volume = 0.8f;
        Play(Level(0.5f), "Steps");
        Assert.Equal(0.5f * 0.5f * 0.5f * 0.8f, Last(), Tolerance);
        Play(Level(0.25f), AudioMixer.MusicBus).Gain = 0.5f;
        Assert.Equal(0.1f + 0.25f * 0.5f * 0.8f, Last(), Tolerance);
        Assert.Equal(0.125f, mixer["Steps"].Peak * 0.5f, Tolerance);
        Assert.Equal(0.2f, mixer.Master.Peak, Tolerance);
    }

    [Fact]
    public void Mute_silences_a_bus_and_solo_every_other()
    {
        var mixer = _device.Mixer;
        Play(Level(0.1f), AudioMixer.MusicBus);
        Play(Level(0.2f), AudioMixer.SfxBus);
        Play(Level(0.4f), AudioMixer.VoiceBus);
        Assert.Equal(0.7f, Last(), Tolerance);
        mixer[AudioMixer.VoiceBus].Muted = true;
        Assert.Equal(0.3f, Last(), Tolerance);
        mixer[AudioMixer.SfxBus].Solo = true;
        Assert.Equal(0.2f, Last(), Tolerance);
        mixer[AudioMixer.MusicBus].Solo = true;
        Assert.Equal(0.3f, Last(), Tolerance);
        mixer.Master.Solo = true;
        Assert.Equal(0.3f, Last(), Tolerance);
    }

    [Fact]
    public void The_pitch_of_a_bus_shortens_its_sounds()
    {
        _device.Mixer[AudioMixer.SfxBus].Pitch = 2;
        var source = Play(Level(0.5f, 1), AudioMixer.SfxBus, loop: false);
        _device.Render(0.45);
        Assert.True(source.IsPlaying);
        _device.Render(0.1);
        Assert.False(source.IsPlaying);
    }

    [Fact]
    public void A_snapshot_fades_in_from_where_the_buses_are_and_back()
    {
        var mixer = _device.Mixer;
        Play(Level(0.5f), AudioMixer.MusicBus);
        mixer.SetSnapshot(new() { Name = "Paused", Buses = { [AudioMixer.MusicBus] = new() { Volume = 0.2f, LowPass = 500 } } });
        mixer.TransitionTo("Paused", 1);
        Assert.Equal(0.5f * 0.6f, Last(0.5), 0.01f);
        Assert.Equal(0.5f, mixer.TransitionProgress, 0.02f);
        Assert.Equal(0.1f, Last(0.6), Tolerance);
        Assert.Equal(1, mixer[AudioMixer.MusicBus].Volume); // The bus's own value is untouched.
        mixer.TransitionTo(null, 0.5f);
        Assert.Equal(0.5f, Last(0.6), 0.01f);
        Assert.Throws<ArgumentException>(() => mixer.TransitionTo("Missing"));
    }

    [Fact]
    public void Ducking_follows_the_bus_that_plays()
    {
        var mixer = _device.Mixer;
        mixer[AudioMixer.MusicBus].Ducking = [new() { By = AudioMixer.VoiceBus, Volume = 0.25f, Attack = 0.1f, Release = 0.5f }];
        Play(Level(0.4f), AudioMixer.MusicBus);
        Assert.Equal(0.4f, Last(), Tolerance);
        var voice = Play(Level(0.2f), AudioMixer.VoiceBus);
        Assert.Equal(0.2f + 0.1f, Last(0.2), Tolerance);
        voice.Stop();
        Assert.InRange(Last(0.25), 0.2f, 0.3f);
        Assert.Equal(0.4f, Last(0.4), Tolerance);
    }

    [Fact]
    public void A_low_pass_keeps_the_bass_and_cuts_the_treble()
    {
        var bus = _device.Mixer[AudioMixer.SfxBus];
        bus.LowPass = 1000;
        var bass = Play(Sine(100), AudioMixer.SfxBus);
        Assert.Equal(0.5f / MathF.Sqrt(2), SettledRms(), 0.01f);
        bass.Stop();
        Play(Sine(8000), AudioMixer.SfxBus);
        Assert.InRange(SettledRms(), 0, 0.5f / MathF.Sqrt(2) / 50); // 12 dB for each of three octaves.
        bus.LowPass = 0;
        bus.HighPass = 1000;
        Assert.Equal(0.5f / MathF.Sqrt(2), SettledRms(), 0.01f);
    }

    [Fact]
    public void A_compressor_lowers_what_is_over_its_threshold_and_a_limiter_stops_it()
    {
        var bus = _device.Mixer[AudioMixer.SfxBus];
        bus.Compressor = new() { Threshold = -20, Ratio = 4, Attack = 0.005f, Release = 0.1f };
        Play(Level(1), AudioMixer.SfxBus);
        // 20 dB over the threshold come out as 5: 15 dB less.
        Assert.Equal(MathF.Pow(10, -15f / 20), Last(0.5), 0.02f);
        bus.Compressor = null;
        _device.Mixer.Master.Compressor = AudioCompressorSettings.Limiter(-6);
        Play(Level(0.9f), AudioMixer.SfxBus);
        Assert.InRange(Last(0.5), 0.4f, 0.56f);
    }

    [Fact]
    public void Reverb_rings_on_after_the_sound_and_dies_away()
    {
        var bus = _device.Mixer[AudioMixer.SfxBus];
        bus.Reverb = new() { Mix = 0.5f, Decay = 1 };
        Play(Sine(440, seconds: 0.2f), AudioMixer.SfxBus, loop: false);
        _device.Render(0.25);
        var early = Rms(_device.Render(0.1));
        _device.Render(0.4);
        var late = Rms(_device.Render(0.1));
        Assert.InRange(early, 0.005f, 0.5f);
        // Half a second is half the decay time: 30 dB, give or take how the echoes fall.
        Assert.InRange(late / early, 0.005f, 0.1f);
        _device.Render(3);
        Assert.Equal(0, Rms(_device.Render(0.1)));
    }

    [Fact]
    public void The_echo_of_a_zone_follows_each_volume_once()
    {
        _device.SetListener(default, -Vector3.UnitZ, Vector3.UnitY);
        var scene = new Scene();
        scene.Root.Add(new Node("Hall") { Components = new() { AcousticZone = new() { Size = new(20), Blend = 0, ReverbMix = 1, ReverbDecay = 2 } } });

        var full = Echo();
        _device.Mixer.Master.Volume = 0.5f;
        _device.Mixer[AudioMixer.SfxBus].Volume = 0.5f;
        Assert.Equal(0.25f, Echo() / full, 0.01f);

        float Echo()
        {
            _device.Update([scene], 0.02f);
            _device.Render(6); // The last one has died away.
            Play(Sine(440, channels: 1, seconds: 0.2f), AudioMixer.SfxBus, loop: false).Position = new(0, 0, -1);
            _device.Render(0.3);
            return Rms(_device.Render(0.2));
        }
    }

    [Fact]
    public void Positioned_sounds_pan_at_constant_power_and_fall_with_distance()
    {
        _device.SetListener(default, -Vector3.UnitZ, Vector3.UnitY);
        var pcm = new PcmData([.. Enumerable.Repeat((short)16384, 48000)], 1, 48000);
        var source = Play(pcm, AudioMixer.SfxBus);
        (float Left, float Right) At(Vector3 position)
        {
            source.Position = position;
            var stereo = _device.Render(0.1);
            return (stereo[^2], stereo[^1]);
        }
        var right = At(new(1, 0, 0));
        Assert.Equal(0, right.Left, Tolerance);
        Assert.Equal(0.5f, right.Right, Tolerance);
        var ahead = At(new(0, 0, -4));
        Assert.Equal(ahead.Left, ahead.Right, Tolerance);
        Assert.Equal(0.5f / 4 * MathF.Sqrt(0.5f), ahead.Left, Tolerance);
        Assert.Equal(0.25f, source.EffectiveGain, Tolerance);
    }

    [Fact]
    public void Meters_fall_back_when_the_sound_ends()
    {
        var bus = _device.Mixer[AudioMixer.SfxBus];
        Play(Sine(1000, 0.5f, seconds: 0.5f), AudioMixer.SfxBus, loop: false);
        _device.Render(0.4);
        Assert.Equal(0.5f, bus.Peak, 0.01f);
        Assert.Equal(0.5f / MathF.Sqrt(2), bus.Rms, 0.04f);
        _device.Render(4);
        Assert.Equal(0, bus.Peak);
        Assert.Equal(0, bus.Rms);
    }

    [Fact]
    public void Buses_change_at_runtime_and_their_sounds_find_the_master()
    {
        var mixer = _device.Mixer;
        var ambience = mixer.Add("Ambience");
        mixer.Add("Wind", "Ambience");
        ambience.Volume = 0.5f;
        Play(Level(0.5f), "Wind");
        Assert.Equal(0.25f, Last(), Tolerance);
        Assert.Throws<ArgumentException>(() => ambience.Parent = mixer["Wind"]);
        Assert.Throws<ArgumentException>(() => mixer.Add("Wind"));
        Assert.Throws<ArgumentException>(() => mixer.Remove(AudioMixer.MasterBus));
        Assert.True(mixer.Remove("Ambience"));
        Assert.Same(mixer.Master, mixer["Wind"].Parent);
        Assert.Equal(0.5f, Last(), Tolerance);
        mixer.Remove("Wind");
        Assert.Equal(0.5f, Last(), Tolerance);
        Assert.Throws<KeyNotFoundException>(() => mixer["Wind"]);
    }

    [Fact]
    public void Settings_survive_json_and_reject_a_broken_tree()
    {
        var mixer = _device.Mixer;
        mixer.Add("Steps", AudioMixer.SfxBus).Reverb = new() { Decay = 2 };
        mixer[AudioMixer.MusicBus].Ducking = [new() { Volume = 0.4f }];
        mixer.SetSnapshot(new() { Name = "Cave", Buses = { ["Steps"] = new() { Volume = 0.3f } } });
        var json = System.Text.Json.JsonSerializer.Serialize(mixer.Settings, Vultured.Player.Workspace.Json);
        var read = System.Text.Json.JsonSerializer.Deserialize<AudioMixerSettings>(json, Vultured.Player.Workspace.Json)!;
        read.Validate();
        _device.Start(read, null);
        Assert.Equal("SFX", mixer["Steps"].Parent!.Name);
        Assert.Equal(2, mixer["Steps"].Reverb!.Decay);
        Assert.Equal(0.4f, mixer[AudioMixer.MusicBus].Ducking[0].Volume);
        Assert.Equal(0.3f, mixer.FindSnapshot("Cave")!.Buses["Steps"].Volume);

        AudioMixerSettings With(params AudioBusSettings[] buses) => new() { Buses = [new() { Name = "Master" }, .. buses] };
        Assert.ThrowsAny<ArgumentException>(() => With(new AudioBusSettings { Name = "A", Parent = "Gone" }).Validate());
        Assert.ThrowsAny<ArgumentException>(() => With(new AudioBusSettings { Name = "A", Parent = "B" }, new() { Name = "B", Parent = "A" }).Validate());
        Assert.ThrowsAny<ArgumentException>(() => With(new AudioBusSettings { Name = "A", Parent = "Master" }, new() { Name = "A", Parent = "Master" }).Validate());
        Assert.ThrowsAny<ArgumentException>(() => new AudioMixerSettings { Buses = [new() { Name = "Music" }] }.Validate());
    }

    [Fact]
    public void The_players_volume_is_kept_in_the_settings()
    {
        var folder = Path.Combine(Path.GetTempPath(), "vultured-mixer-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var saves = new SaveGames(new FileSaveStorage(folder));
            _device.Start(null, () => saves.Settings);
            _device.Mixer[AudioMixer.MusicBus].UserVolume = 0.25f;
            Play(Level(0.8f), AudioMixer.MusicBus);
            Assert.Equal(0.2f, Last(), Tolerance);
            saves.Close();

            using var next = new AudioDevice(output: false);
            var again = new SaveGames(new FileSaveStorage(folder));
            next.Start(null, () => again.Settings);
            Assert.Equal(0.25f, next.Mixer[AudioMixer.MusicBus].UserVolume);
            Assert.Equal(1, next.Mixer[AudioMixer.MusicBus].Volume);
            next.Reset();
            Assert.Equal(1, next.Mixer[AudioMixer.MusicBus].UserVolume);
            Assert.True(again.Settings.Has(AudioMixer.SettingsSection)); // Ending a session forgets nothing.
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
