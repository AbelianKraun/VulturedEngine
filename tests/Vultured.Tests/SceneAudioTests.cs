using System.Numerics;

namespace Vultured.Tests;

/// <summary>Audio sources, acoustic zones and occlusion in a running scene, changed from scripts.</summary>
[Collection("Physics")]
public sealed class SceneAudioTests : IDisposable
{
    private const float Frame = 1f / 60;
    private readonly ScriptAssembly _scripts = new(Type.EmptyTypes);
    private readonly Time _time = new();
    private readonly Scene _scene = new();
    private readonly List<string> _streams = [];
    private SceneRuntime? _runtime;

    private SceneRuntime Runtime => _runtime ??= new SceneRuntime(null!, _scene, null, new()
    {
        ReadPcm = key => key == "missing.wav" ? throw new FileNotFoundException("missing.wav") : new([.. Enumerable.Repeat((short)16384, 48000)], 1, 48000),
        OpenAudioStream = key =>
        {
            _streams.Add(key);
            return new AudioStream(new PcmData([.. Enumerable.Repeat((short)8192, 48000)], 1, 48000));
        },
        Saves = new(new SaveGames(new FileSaveStorage(Path.Combine(Path.GetTempPath(), "vultured-audio-tests")))),
    }, isolatedWidgets: true, sharedScripts: _scripts);

    private AppServices App => Runtime.App;

    public void Dispose()
    {
        _runtime?.Dispose();
        _scripts.Unload();
    }

    private Node Add(string name, NodeComponents components, Vector3 position = default)
    {
        var node = new Node(name) { Components = components };
        node.Transform.Position = position;
        return _runtime is null ? _scene.Root.Add(node) : App.Spawn(node);
    }

    /// <summary>Runs frames and mixes as many samples; returns the last block's level on the louder side.</summary>
    private float Run(float seconds)
    {
        var last = 0f;
        for (var frame = 0; frame < MathF.Round(seconds / Frame); frame++)
        {
            _time.Advance(Frame);
            Runtime.Update(_time);
            var stereo = App.Audio.Render(Frame);
            last = MathF.Max(MathF.Abs(stereo[^2]), MathF.Abs(stereo[^1]));
        }
        return last;
    }

    private static AudioSourceSettings Tone => new() { Clip = "tone.wav", Loop = true, Spatial = false };
    private const float Flat = 0.5f * AudioListener.Center;

    /// <summary>The example script: a menu that opens over the game.</summary>
    private sealed class PauseMenu : Behaviour
    {
        public override void Start() => App.Mixer.SetSnapshot(new() { Name = "Menu", Buses = { [AudioMixer.SfxBus] = new() { Volume = 0 } } });
        public void Open(bool open) => App.Mixer.TransitionTo(open ? "Menu" : null, 0.2f);
    }

    [Fact]
    public void A_script_routes_a_source_and_changes_the_mix()
    {
        var node = Add("Tone", new() { Audio = Tone with { Bus = "Radio" } });
        Assert.Equal(Flat, Run(0.1f), 0.002f); // No such bus: straight to the master.
        App.Mixer.Add("Radio", AudioMixer.SfxBus).Volume = 0.5f;
        Assert.Equal(Flat * 0.5f, Run(0.1f), 0.002f);

        var menu = App.AddBehaviour<PauseMenu>(node);
        Run(0.05f);
        menu.Open(true);
        Assert.Equal(0, Run(0.3f), 0.002f);
        menu.Open(false);
        Assert.Equal(Flat * 0.5f, Run(0.3f), 0.002f);
    }

    [Fact]
    public void A_source_follows_its_settings_and_its_node()
    {
        var node = Add("Tone", new() { Audio = Tone });
        Run(0.1f);
        var voice = App.GetAudioSource(node)!;
        node.Components = node.Components! with { Audio = Tone with { Gain = 0.5f, Bus = AudioMixer.UiBus } };
        Assert.Equal(Flat * 0.5f, Run(0.1f), 0.002f);
        Assert.Same(voice, App.GetAudioSource(node)); // Changed in place, without starting again.
        Assert.Equal(AudioMixer.UiBus, voice.Bus);
        node.Visible = false;
        Assert.Equal(0, Run(0.1f), 0.002f);
        node.Visible = true;
        node.Components = node.Components with { Audio = Tone with { Stream = true } };
        Assert.Equal(Flat * 0.5f, Run(0.1f), 0.002f); // The stream's clip is half as loud.
        Assert.Equal(["tone.wav"], _streams);
        node.Components = node.Components with { Audio = null };
        Assert.Equal(0, Run(0.1f), 0.002f);
        Assert.Null(App.GetAudioSource(node));
        node.Components = node.Components with { Audio = Tone };
        Assert.Equal(Flat, Run(0.1f), 0.002f);
        App.Destroy(node);
        Assert.Equal(0, Run(0.1f), 0.002f);
        Assert.Equal(0, App.Audio.Renderer.Voices);
    }

    [Fact]
    public void A_clip_that_a_script_sets_wrong_is_reported_and_the_game_goes_on()
    {
        var node = Add("Tone", new());
        Run(0.05f);
        node.Components = node.Components! with { Audio = Tone with { Clip = "missing.wav" } };
        Run(0.1f);
        Assert.Null(App.GetAudioSource(node));
        node.Components = node.Components with { Audio = Tone };
        Assert.Equal(Flat, Run(0.1f), 0.002f);

        node.Components = node.Components with { Audio = Tone with { Occlusion = true, OcclusionVolume = 1.5f } };
        Assert.Equal(Flat, Run(0.1f), 0.002f);
        node.Components = node.Components with { Audio = Tone with { Gain = 0.5f } };
        Assert.Equal(Flat / 2, Run(0.1f), 0.002f);
    }

    [Fact]
    public void A_wall_muffles_a_source_until_a_script_removes_it()
    {
        var listener = _scene.MainCamera.Position;
        var source = Add("Tone", new() { Audio = Tone with { Spatial = true, ReferenceDistance = 10, Occlusion = true, OcclusionVolume = 0.3f, OcclusionLowPass = 0 } },
            listener + new Vector3(0, 0, -6));
        // Neither the source's own body nor one around the listener blocks.
        source.Components = source.Components! with { Body = new() { BoxSize = Vector3.One } };
        var open = Run(0.1f);
        Assert.Equal(Flat, open, 0.002f);
        var wall = Add("Wall", new() { Body = new() { BoxSize = new(4, 4, 0.2f), Layer = 2 } }, listener + new Vector3(0, 0, -3));
        Assert.InRange(Run(0.05f), open * 0.35f, open * 0.95f); // It fades rather than jumps.
        Assert.Equal(open * 0.3f, Run(0.4f), 0.002f);
        Assert.Equal(1, App.GetAudioSource(source)!.Obstruction);

        source.Components = source.Components with { Audio = source.Components.Audio! with { OcclusionLayers = 1 } };
        Assert.Equal(open, Run(0.4f), 0.002f);
        source.Components = source.Components with { Audio = source.Components.Audio! with { OcclusionLayers = uint.MaxValue } };
        Assert.Equal(open * 0.3f, Run(0.4f), 0.002f);
        source.Components = source.Components with { Audio = source.Components.Audio! with { Occlusion = false } };
        Assert.Equal(open, Run(0.1f), 0.002f);
        source.Components = source.Components with { Audio = source.Components.Audio! with { Occlusion = true } };
        Run(0.4f);
        App.Destroy(wall);
        Assert.Equal(open, Run(0.4f), 0.002f);
    }

    [Fact]
    public void An_acoustic_zone_blends_at_its_border_and_leaves_music_alone()
    {
        var listener = _scene.MainCamera.Position;
        var zone = Add("Cave", new() { AcousticZone = new() { Size = new(10), Blend = 2, ReverbMix = 0.5f, ReverbDecay = 3, LowPass = 800 } }, listener);
        Run(0.05f);
        Assert.Equal(0.5f, App.Audio.Surroundings.ReverbMix, 0.001f);
        Assert.Equal(800, App.Audio.Surroundings.LowPass, 0.5f);

        zone.Transform.Position = listener + new Vector3(4, 0, 0); // One metre inside the border.
        Run(0.05f);
        Assert.Equal(0.25f, App.Audio.Surroundings.ReverbMix, 0.001f);
        Assert.Equal(3, App.Audio.Surroundings.ReverbDecay, 0.001f);
        Assert.InRange(App.Audio.Surroundings.LowPass, 801, 21999);

        var runtime = App.GetAcousticZone(zone)!;
        runtime.Settings = runtime.Settings with { Shape = AcousticZoneShape.Sphere, Radius = 5 };
        Run(0.05f);
        Assert.Equal(0.25f, App.Audio.Surroundings.ReverbMix, 0.001f);

        var room = Add("Room", new() { AcousticZone = new() { Size = new(4), Blend = 0, ReverbMix = 0.1f, Priority = 1 } }, listener);
        Run(0.05f);
        Assert.Equal(0.1f, App.Audio.Surroundings.ReverbMix, 0.001f);
        room.Visible = false;
        zone.Transform.Position = listener;
        Run(0.05f);

        // A flat sound passes unchanged; a placed one leaves an echo behind it.
        var flat = Add("Flat", new() { Audio = Tone });
        Assert.Equal(Flat, Run(0.2f), 0.002f);
        App.Destroy(flat);
        Assert.Equal(0, Run(0.2f), 0.0005f);
        var placed = Add("Placed", new() { Audio = Tone with { Spatial = true } }, listener + new Vector3(0, 0, -1));
        Run(0.3f);
        App.Destroy(placed);
        Run(0.05f);
        Assert.True(App.Mixer.Master.Level > 0.001f);
        zone.Components = zone.Components! with { AcousticZone = null };
        Assert.Null(App.GetAcousticZone(zone));
        Run(0.05f);
        Assert.Equal(0, App.Audio.Surroundings.ReverbMix);
    }
}
