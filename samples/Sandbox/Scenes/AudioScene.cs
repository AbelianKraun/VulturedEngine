using System.Globalization;
using System.Numerics;
using Vultured;
using Vultured.Physics;
using ImGuiNET;
using Silk.NET.Input;

/// <summary>
/// The audio mixer as something to look at: a desk whose columns are the live meters of the buses, a radio behind a
/// sliding pane that muffles it, and a cave whose acoustic zone echoes. <see cref="AudioDemo"/> plays it all from script.
/// </summary>
internal sealed class AudioScene : DemoScene
{
    private static readonly Vector3 Radio = new(-5.6f, 0, -0.6f), Cave = new(6.2f, 0, 1.2f);
    private static readonly Vector3 CaveSize = new(4, 3, 5.4f);

    private SceneRuntime _runtime = null!;
    private AudioDemo _demo = null!;

    public override string Name => "audio";
    public override string Description =>
        "A mixer with live meters for each bus, streamed music with loop points and crossfades, ducking under a voice, snapshots, a radio muffled by a wall and a cave that echoes.";
    public override bool FreeCamera => false;

    protected override void OnLoad()
    {
        PlaceCamera(AudioDemo.Outside.Position, AudioDemo.Outside.Target);
        SetSun(new(-0.4f, -0.8f, -0.5f), new(1.5f, 1.35f, 1.15f));
        AddGround(new(0.36f, 0.31f, 0.26f, 1), checkered: false);
        _runtime = Own(new SceneRuntime(App, Scene, assembly: null, new()
        {
            AssetPath = key => Path.Combine(AppContext.BaseDirectory, "Assets", key),
            // The radio's clip is made in code; the music is two files that are streamed.
            ReadPcm = _ => ToneSynth.EngineLoop(110, 1, 0.5f),
        }, isolatedWidgets: true, sharedScripts: null));
        var game = _runtime.App;

        var levels = BuildDesk();
        var pane = BuildRadio(game, out var radio);
        BuildCave(game);

        _demo = game.AddBehaviour<AudioDemo>(Scene.Root.Add(new Node("Audio demo")),
            demo => (demo.Pane, demo.Radio) = (pane, radio));
        foreach (var (bus, segments) in levels)
            game.AddBehaviour<LevelColumn>(segments[0].Parent!, column => (column.Bus, column.Segments) = (bus, segments));
    }

    /// <summary>One column of lamps for each bus.</summary>
    private List<(string Bus, Node[] Segments)> BuildDesk()
    {
        const int count = 16;
        var dark = Paint(new(0.05f, 0.06f, 0.08f, 1), metallic: 0.4f, roughness: 0.4f);
        Material Lamp(Vector3 color)
        {
            var lamp = Paint(new(color * 0.4f, 1), roughness: 0.4f);
            lamp.EmissiveColor = color * 2.2f;
            return lamp;
        }
        var (green, amber, red) = (Lamp(new(0.1f, 0.9f, 0.35f)), Lamp(new(1, 0.6f, 0.08f)), Lamp(new(1, 0.12f, 0.08f)));
        Add("Desk", Shared.Cube, dark, new(0, 0.2f, -3), new(8.6f, 0.4f, 1.3f));
        Add("Desk back", Shared.Cube, dark, new(0, 2.05f, -3.35f), new(8.6f, 3.6f, 0.12f));

        var levels = new List<(string, Node[])>();
        string[] buses = [AudioMixer.MasterBus, AudioMixer.MusicBus, AudioMixer.SfxBus, AudioMixer.VoiceBus, AudioMixer.UiBus];
        for (var bus = 0; bus < buses.Length; bus++)
        {
            var column = Scene.Root.Add(new Node($"{buses[bus]} level"));
            column.Transform.Position = new((bus - 2) * 1.6f, 0.55f, -3);
            var segments = new Node[count];
            for (var index = 0; index < count; index++)
            {
                segments[index] = column.Add(new Node($"Segment {index}", Shared.Cube, index >= count - 2 ? red : index >= count - 6 ? amber : green));
                segments[index].Transform.Position = new(0, index * 0.2f, 0);
                segments[index].Transform.Scale = new(1.05f, 0.14f, 0.3f);
            }
            levels.Add((buses[bus], segments));
        }
        return levels;
    }

    /// <summary>A radio with an Audio source component, and the pane that a script slides in front of it.</summary>
    private Node BuildRadio(AppServices game, out Node radio)
    {
        var wood = Paint(new(0.42f, 0.22f, 0.10f, 1), roughness: 0.6f);
        var cloth = Paint(new(0.75f, 0.66f, 0.48f, 1), roughness: 0.95f);
        var steel = Paint(new(0.6f, 0.68f, 0.74f, 1), metallic: 0.9f, roughness: 0.3f);
        Add("Radio table", Shared.Cube, wood, Radio + new Vector3(0, 0.4f, 0), new(1.9f, 0.8f, 1));
        var cabinet = Add("Radio cabinet", Shared.Cube, wood, Radio + new Vector3(0, 1.25f, 0), new(1.5f, 0.9f, 0.6f));
        Add("Radio cloth", Shared.Cube, cloth, Radio + new Vector3(-0.25f, 1.25f, 0.31f), new(0.8f, 0.66f, 0.03f));
        Add("Radio dial", Shared.Sphere, steel, Radio + new Vector3(0.47f, 1.25f, 0.3f), new(0.26f));
        radio = new Node("Radio")
        {
            Components = new()
            {
                Audio = new()
                {
                    Clip = "radio.wav", Loop = true, Gain = 0.5f, ReferenceDistance = 6, MaxDistance = 40,
                    Occlusion = true, OcclusionVolume = 0.25f, OcclusionLowPass = 500,
                },
            },
        };
        radio.Transform.Position = cabinet.Transform.Position;
        game.Spawn(radio);

        var pane = new Node("Sliding pane", Shared.Cube, steel);
        pane.Components = pane.Components! with { Body = new() { Motion = BodyMotion.Kinematic, BoxSize = Vector3.One } };
        pane.Transform.Position = AudioDemo.PaneOpen;
        pane.Transform.Scale = new(1.9f, 2.1f, 0.12f);
        return game.Spawn(pane);
    }

    private void BuildCave(AppServices game)
    {
        var rock = Paint(new(0.23f, 0.21f, 0.24f, 1), roughness: 0.95f);
        var half = CaveSize / 2;
        // Open towards the desk, so the meters stay in sight from inside.
        foreach (var z in new[] { -half.Z, half.Z }) Add("Cave pillar", Shared.Cube, rock, Cave + new Vector3(-half.X, half.Y, z), new(0.5f, CaveSize.Y, 0.5f));
        Add("Cave right", Shared.Cube, rock, Cave + new Vector3(half.X, half.Y, 0), new(0.4f, CaveSize.Y, CaveSize.Z));
        Add("Cave back", Shared.Cube, rock, Cave + new Vector3(0, half.Y, -half.Z), new(CaveSize.X, CaveSize.Y, 0.4f));
        Add("Cave roof", Shared.Cube, rock, Cave + new Vector3(0, CaveSize.Y, 0), new(CaveSize.X + 0.4f, 0.4f, CaveSize.Z));
        var random = new Random(4);
        for (var i = 0; i < 14; i++)
        {
            var size = 0.25f + random.NextSingle() * 0.5f;
            var stone = Add($"Stone {i}", Shared.Sphere, rock,
                Cave + new Vector3(half.X - 0.35f - i % 2 * 0.5f, size * 0.3f, (random.NextSingle() - 0.5f) * CaveSize.Z * 0.9f), new Vector3(size, size * 0.7f, size));
            stone.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(i, 0, 0);
        }
        AddPointLight(Cave + new Vector3(0, 1.7f, -1.2f), new(2.2f, 1.1f, 0.4f), 5, "Cave lamp");
        var zone = new Node("Cave acoustics")
        {
            Components = new() { AcousticZone = new() { Size = CaveSize, Blend = 1.2f, ReverbMix = 0.6f, ReverbDecay = 3.2f, ReverbDamping = 0.25f, LowPass = 3500 } },
        };
        zone.Transform.Position = Cave + new Vector3(0, half.Y, 0);
        game.Spawn(zone);
    }

    public override void Update(float deltaSeconds)
    {
        _runtime.Update(Time);
        var mixer = App.Audio.Mixer;
        for (var bus = 0; bus < mixer.Buses.Count; bus++)
            DrawWorldLabel($"{mixer.Buses[bus].Name}  {AudioDemo.Decibels(mixer.Buses[bus].Peak)}", new(((float)bus - 2) * 1.6f, 0.25f, -2.3f));
        DrawWorldLabel(_demo.Muffled ? "Radio, muffled" : "Radio", Radio + new Vector3(0, 0.45f, 0.6f));
        DrawWorldLabel($"Cave, echo {App.Audio.Surroundings.ReverbMix:P0}", Cave + new Vector3(0, 0.3f, 2.8f));
        DrawHint(_demo.Status, 1);
        DrawHint("N next track    V voice over the music    P pause snapshot    O slide the pane    C walk into the cave    B solo effects");
    }

    public override void DrawStats()
    {
        ImGui.Text(App.Audio.DeviceName ?? "No audio device: mixing for the meters only");
        foreach (var bus in App.Audio.Mixer.Buses) ImGui.Text($"{bus.Name}: peak {bus.Peak:0.000}, average {bus.Rms:0.000}, volume {bus.EffectiveVolume:0.00}");
    }
}

/// <summary>
/// The mixer from script: streamed music with an intro and a crossfade, a voice that ducks it, a snapshot for the pause
/// menu, a wall that occludes a source, and a listener that walks into an acoustic zone. It reports what the meters read,
/// so a muted run can check the mix.
/// </summary>
internal sealed class AudioDemo : KeyScript
{
    public static readonly (Vector3 Position, Vector3 Target) Outside = (new(0, 3.1f, 9.2f), new(0, 1.35f, -1));
    private static readonly (Vector3 Position, Vector3 Target) Inside = (new(6.8f, 1.7f, 2.6f), new(-0.6f, 1.5f, -2.2f));
    public static readonly Vector3 PaneOpen = new(-7.6f, 1.05f, 1.4f);
    private static readonly Vector3 PaneShut = new(-4.75f, 1.05f, 1.4f);
    private static readonly string[] Tracks = ["Audio/theme.ogg", "Audio/night.ogg"];

    private SoundBuffer _speech = null!;
    private int _track;
    private bool _shut, _inside;
    private float _walk;
    private (string Text, float In)? _report;

    public Node Pane { get; set; } = null!;
    public Node Radio { get; set; } = null!;
    public bool Muffled => App.GetAudioSource(Radio)?.Obstruction > 0.5f;
    public string Status { get; private set; } = "";

    public override void Start()
    {
        var mixer = App.Mixer;
        mixer[AudioMixer.MusicBus].Ducking = [new() { By = AudioMixer.VoiceBus, Volume = 0.25f }];
        mixer.Master.Compressor = AudioCompressorSettings.Limiter();
        mixer.SetSnapshot(new()
        {
            Name = "Paused",
            Buses = { [AudioMixer.MusicBus] = new() { Volume = 0.5f, LowPass = 600 }, [AudioMixer.SfxBus] = new() { Volume = 0 } },
        });
        _speech = new(App.Audio, Babble());
        PlayTrack();
    }

    public override void Stop() => _speech.Dispose();

    public override void Update(Time time)
    {
        if (Pressed(Key.N))
        {
            _track = (_track + 1) % Tracks.Length;
            PlayTrack();
        }
        if (Pressed(Key.V))
        {
            App.PlaySound(_speech, bus: AudioMixer.VoiceBus);
            Report("the voice ducks the music");
        }
        if (Pressed(Key.P))
        {
            var paused = App.Mixer.Snapshot is null;
            App.Mixer.TransitionTo(paused ? "Paused" : null, 0.4f);
            Report(paused ? "the snapshot 'Paused' is in effect" : "back to the buses");
        }
        if (Pressed(Key.O))
        {
            _shut = !_shut;
            Report(_shut ? "the pane covers the radio" : "the pane is open");
        }
        if (Pressed(Key.C))
        {
            _inside = !_inside;
            Report(_inside ? "the listener is in the cave" : "the listener is outside", 1.3f);
        }
        if (Pressed(Key.B))
        {
            var effects = App.Mixer[AudioMixer.SfxBus];
            effects.Solo = !effects.Solo;
            Report(effects.Solo ? "effects solo" : "every bus is heard");
        }

        Pane.Transform.Position = Vector3.Lerp(Pane.Transform.Position, _shut ? PaneShut : PaneOpen, 1 - MathF.Exp(-12 * time.Delta));
        _walk = Math.Clamp(_walk + (_inside ? time.Delta : -time.Delta), 0, 1);
        var step = _walk * _walk * (3 - 2 * _walk);
        var camera = Scene.MainCamera;
        camera.Position = Vector3.Lerp(Outside.Position, Inside.Position, step);
        camera.LookAt(Vector3.Lerp(Outside.Target, Inside.Target, step));

        var music = App.Music.Current;
        Status = $"{Tracks[_track]} at {(music?.Position ?? 0).ToString("0.0", CultureInfo.InvariantCulture)} s of {(music?.Duration ?? 0).ToString("0.0", CultureInfo.InvariantCulture)} s, "
            + $"snapshot {App.Mixer.Snapshot ?? "none"}, music ducked to {App.Mixer[AudioMixer.MusicBus].DuckedVolume.ToString("P0", CultureInfo.InvariantCulture)}";
        if (_report is not { } report) return;
        _report = report with { In = report.In - time.Delta };
        if (_report.Value.In > 0) return;
        _report = null;
        Log.Info($"Audio demo: {report.Text}. {string.Join(", ", App.Mixer.Buses.Select(bus => $"{bus.Name} {Decibels(bus.Rms)}"))}, "
            + $"radio gain {App.GetAudioSource(Radio)!.EffectiveGain.ToString("0.00", CultureInfo.InvariantCulture)}, echo {App.Audio.Surroundings.ReverbMix.ToString("0.00", CultureInfo.InvariantCulture)}");
    }

    private void PlayTrack()
    {
        // The theme has a two-second intro that the loop leaves out.
        App.Music.Play(Tracks[_track], new() { Volume = 0.8f, LoopStart = _track == 0 ? 2 : 0, Crossfade = 1 });
        Report($"playing {Tracks[_track]}", 1.2f);
    }

    /// <summary>Logs the meters once they have settled.</summary>
    private void Report(string text, float after = 0.6f) => _report = (text, after);

    public static string Decibels(float level) => level < 0.001f ? "-60 dB" : (20 * MathF.Log10(level)).ToString("0", CultureInfo.InvariantCulture) + " dB";

    /// <summary>Something like speech: syllables of a buzzing voice under a moving formant.</summary>
    private static PcmData Babble(float seconds = 1.8f, int rate = 44100)
    {
        var samples = new short[(int)(seconds * rate)];
        double phase = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            var t = (float)i / rate;
            var syllable = t * 4.5f % 1;
            var envelope = MathF.Pow(MathF.Sin(MathF.PI * syllable), 0.6f) * MathF.Min(1, (seconds - t) * 12);
            phase += (150 + 25 * MathF.Sin(t * 5)) / rate;
            var formant = 700 + 450 * MathF.Sin(t * 13);
            var value = 0f;
            for (var harmonic = 1; harmonic <= 14; harmonic++)
                value += MathF.Sin((float)(phase * harmonic % 1) * MathF.Tau) / (1 + MathF.Pow((harmonic * 150 - formant) / 260, 2));
            samples[i] = (short)(Math.Clamp(value * 0.28f * envelope, -1, 1) * short.MaxValue);
        }
        return new(samples, 1, rate);
    }
}

/// <summary>Lights the lamps of one column up to the level of a bus.</summary>
internal sealed class LevelColumn : Behaviour
{
    private const float Floor = -48;

    public string Bus { get; set; } = AudioMixer.MasterBus;
    public Node[] Segments { get; set; } = [];

    public override void Update(Time time)
    {
        var peak = App.Mixer.Find(Bus)?.Peak ?? 0;
        var lit = peak <= 0 ? 0 : (1 - 20 * MathF.Log10(peak) / Floor) * Segments.Length;
        for (var index = 0; index < Segments.Length; index++) Segments[index].Visible = index < lit;
    }
}
