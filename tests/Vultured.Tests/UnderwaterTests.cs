using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>What is under water and how deep, the events of the camera, and the settings of each water.</summary>
public sealed class UnderwaterTests
{
    private static AppServices Services(Scene scene) =>
        new(null!, scene, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);

    private static Node Add(Scene scene, string name, WaterSettings settings, Vector3 position)
    {
        var node = scene.Root.Add(new Node(name) { Components = new() { Water = settings } });
        node.Transform.Position = position;
        return node;
    }

    private static readonly WaterSettings Still = new() { Shape = WaterShape.Infinite, Waves = WaterWaves.Still };
    private static readonly WaterSettings Pool = new() { Shape = WaterShape.Rectangle, Size = new(6, 4), Waves = WaterWaves.Still };

    [Fact]
    public void A_point_is_in_the_water_with_the_lowest_surface_above_it()
    {
        var scene = new Scene();
        var sea = Add(scene, "Sea", Still, default);
        var pool = Add(scene, "Pool", Pool, new(0, 10, 0));
        var app = Services(scene);

        Assert.Equal((sea.Runtime.Water, 3f), Of(app.GetSubmersion(new(50, -3, 0))));
        Assert.False(app.IsUnderwater(new(50, 0.1f, 0)));
        Assert.Equal((pool.Runtime.Water, 1.5f), Of(app.GetSubmersion(new(2, 8.5f, 1))));
        Assert.False(app.IsUnderwater(new(3.5f, 8.5f, 0))); // Beside the pool.
        // The pool goes as deep as its shorter side is long, so what lies below it is dry down to the sea.
        Assert.False(app.IsUnderwater(new(0, 5.5f, 0)));
        Assert.Equal(sea.Runtime.Water, app.GetSubmersion(new(0, -1, 0)).Water);

        pool.Components = pool.Components! with { Water = Pool with { Underwater = new() { Reach = 2 } } };
        Assert.True(app.IsUnderwater(new(0, 8.1f, 0)));
        Assert.False(app.IsUnderwater(new(0, 7.9f, 0)));
        pool.Visible = false;
        Assert.False(app.IsUnderwater(new(0, 9, 0)));

        static (WaterBody?, float) Of(Submersion submersion) => (submersion.Water, submersion.Depth);
    }

    /// <summary>The example script: a diver whose sea turns murkier the deeper the camera goes, and who counts dives.</summary>
    private sealed class DepthGauge : Behaviour
    {
        public readonly List<string> Events = [];

        public override void Start()
        {
            Scene.Underwater.Entered += water => Events.Add($"into {water.Node.Name}");
            Scene.Underwater.Left += water => Events.Add($"out of {water.Node.Name}");
        }

        public override void Update(Time time)
        {
            if (Scene.Underwater is not { Water: { } water, Depth: var depth }) return;
            water.Settings = water.Settings with { Underwater = water.Settings.Underwater with { Density = 1 + depth / 10, MuffleSound = false } };
        }
    }

    [Fact]
    public void A_behaviour_hears_the_camera_go_in_and_out_and_changes_what_it_sees()
    {
        var scene = new Scene();
        var sea = Add(scene, "Sea", Still, default).Runtime.Water!;
        Add(scene, "Pool", Pool, new(0, 10, 0));
        var services = Services(scene);
        using var scripts = new ScriptSession(scene, null!, services, null);
        var node = scene.Root.Add(new Node("Diver"));
        var gauge = scripts.Add(node, new DepthGauge());

        See(new(0, 1, 0));
        Assert.False(scene.Underwater.IsSubmerged);
        See(new(0, -5, 0));
        Assert.Equal((sea, 5f), (scene.Underwater.Water, scene.Underwater.Depth));
        See(new(0, -10, 0)); // Deeper in the same water is no new dive.
        scripts.Update(new Time());
        Assert.Equal(2, sea.Settings.Underwater.Density);
        Assert.True(sea.Refresh());
        Assert.Equal(new Vector4(sea.Settings.Absorption * 2, 0.5f), WaterSurfaceUniforms.For(sea, open: true, default).Medium);

        See(new(0, 9, 0));
        See(new(0, 20, 0));
        Assert.Equal(["into Sea", "out of Sea", "into Pool", "out of Pool"], gauge.Events);
        Assert.Equal(0, scene.Underwater.Depth);
        // The handlers go with the script.
        scripts.Stop([node]);
        See(new(0, -5, 0));
        Assert.Equal(4, gauge.Events.Count);

        void See(Vector3 camera) => CameraUnderwater.Update([scene], camera);
    }

    [Fact]
    public void The_view_crosses_the_surface_between_dry_and_submerged()
    {
        var scene = new Scene();
        var sea = Add(scene, "Pool", Pool, default).Runtime.Water!;
        Assert.Equal(new UnderwaterView(null, false), At(1));
        // The pass already runs just above the surface and still looks for the line just below it, so nothing pops.
        Assert.Equal(new UnderwaterView(sea, true), At(0.05f));
        Assert.Equal(new UnderwaterView(sea, true), At(-0.05f));
        Assert.Equal(new UnderwaterView(sea, false), At(-1));

        Assert.Equal(WaterSurfaceUniforms.Outside, State(At(1)));
        Assert.Equal(WaterSurfaceUniforms.Crossing, State(At(0)));
        Assert.Equal(WaterSurfaceUniforms.Submerged, State(At(-1)));
        // The waves of a rough sea may be somewhat higher or lower than a script can tell.
        sea.Settings = Still with { Waves = WaterWaves.Ocean, Preset = WaterPreset.Realistic, WindSpeed = 0 };
        Assert.True(At(-1).Crossing);
        Assert.False(At(-4).Crossing);
        sea.Settings = sea.Settings with { Underwater = new() { Enabled = false } };
        Assert.Null(At(-4).Body);

        UnderwaterView At(float height) =>
            sea.Refresh() ? UnderwaterView.Of([sea], new Camera { Position = new(0, height, 0), Near = 0.05f }, 16f / 9) : default;
        float State(UnderwaterView view) => WaterSurfaceUniforms.For(sea, open: false, default, view).View.X;
    }

    [Fact]
    public void Each_view_takes_the_waters_that_throw_patterns_with_the_one_around_it_first()
    {
        var scene = new Scene();
        var bodies = Enumerable.Range(0, 6).Select(index => Add(scene, $"Pool {index}",
            Pool with { Underwater = new() { Caustics = index == 0 ? 0 : 0.1f * index } }, new(index * 20, 0, 0)).Runtime.Water!).ToArray();
        Assert.All(bodies, body => Assert.True(body.Refresh()));

        // A dry view near the third pool: the nearest four that have patterns.
        var dry = default(UnderwaterView).Pack(bodies, new(60, 5, 0));
        Assert.Equal(new Vector4(4, 0, 0, 0), dry.Count);
        Assert.Equal(0.3f, dry.Waters[0].Look.X, 5);
        // In the first pool, which has no pattern but gives the fog its still surface.
        var wet = new UnderwaterView(bodies[0], false).Pack(bodies, new(0, -1, 0));
        Assert.Equal(new Vector4(4, 1, 0, 0), wet.Count);
        Assert.Equal((0f, 0f), (wet.Waters[0].Look.X, wet.Waters[0].Center.X));
        Assert.Equal(0.1f, wet.Waters[1].Look.X, 5);
        Assert.Equal(GpuCausticWater.Rectangle, wet.Waters[0].Center.W);
        Assert.Equal(4, wet.Waters[0].Slope.Z); // The shorter side.
    }

    [Fact]
    public void Light_patterns_run_with_the_sea_and_its_wind()
    {
        var scene = new Scene();
        var sea = Add(scene, "Sea", new() { Shape = WaterShape.Infinite, Waves = WaterWaves.Ocean, Preset = WaterPreset.Realistic, WindDirectionDegrees = 0, Underwater = new() { Caustics = 1 } }, default).Runtime.Water!;
        var before = Waves();
        sea.AdvanceClock(0.5f);
        var later = Waves();
        Assert.Equal(new Vector2(before[0].X, before[0].Y), new Vector2(later[0].X, later[0].Y));
        Assert.NotEqual(before[0].W, later[0].W);

        sea.Settings = sea.Settings with { WindDirectionDegrees = 90 };
        var turned = Waves();
        Assert.Equal(MathF.PI / 2, MathF.Atan2(turned[0].Y, turned[0].X) - MathF.Atan2(before[0].Y, before[0].X), 4);
        // Twice the scale is half the wave number.
        sea.Settings = sea.Settings with { Underwater = sea.Settings.Underwater with { CausticsScale = 2.4f } };
        Assert.Equal(new Vector2(turned[0].X, turned[0].Y).Length() / 2, new Vector2(Waves()[0].X, Waves()[0].Y).Length(), 4);

        GpuCausticWater.WaveArray Waves()
        {
            Assert.True(sea.Refresh());
            return GpuCausticWater.For(sea).Waves;
        }
    }

    [Fact]
    public void Each_water_keeps_its_own_settings_in_the_scene_file()
    {
        var scene = new Scene();
        var settings = new UnderwaterSettings { Density = 2, LightFade = 0.1f, Reach = 9, GodRays = 0, Caustics = 1.5f, MuffleSound = false };
        Add(scene, "Lake", Pool with { Underwater = settings }, default);
        Add(scene, "Sea", Still, default);
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(settings, loaded.Root.Find("Lake")!.Components!.Water!.Underwater);
        Assert.Equal(new UnderwaterSettings(), loaded.Root.Find("Sea")!.Components!.Water!.Underwater);
    }

    [Theory]
    [InlineData("density", -1f)]
    [InlineData("caustics", 2.5f)]
    [InlineData("causticsScale", 0f)]
    [InlineData("particles", float.NaN)]
    public void Values_out_of_range_are_refused(string name, float value)
    {
        var json = JsonSerializer.SerializeToNode(new UnderwaterSettings(), Workspace.Json)!.AsObject();
        var settings = JsonSerializer.Deserialize<UnderwaterSettings>(json, Workspace.Json)!;
        settings = name switch
        {
            "density" => settings with { Density = value },
            "caustics" => settings with { Caustics = value },
            "causticsScale" => settings with { CausticsScale = value },
            _ => settings with { Particles = value },
        };
        Assert.Throws<ArgumentException>(() => (Pool with { Underwater = settings }).Validate());
    }

    [Fact]
    public void The_editor_changes_one_underwater_setting_and_hides_what_has_no_effect()
    {
        var assets = new ProjectAssets(".");
        var node = new Scene().Root.Add(new Node("Pool"));
        var water = ComponentEditing.Find("water");
        water.Set(node, new JsonObject { ["underwater"] = new JsonObject { ["caustics"] = 0.8f } }, assets);
        water.Set(node, new JsonObject { ["underwater"] = new JsonObject { ["density"] = 3 } }, assets);
        Assert.Equal(new UnderwaterSettings { Caustics = 0.8f, Density = 3 }, node.Components!.Water!.Underwater);
        Assert.Throws<ArgumentException>(() => water.Set(node, new JsonObject { ["underwater"] = new JsonObject { ["fog"] = 3 } }, assets));
        Assert.Throws<ArgumentException>(() => water.Set(node, new JsonObject { ["underwater"] = new JsonObject { ["density"] = -3 } }, assets));

        Assert.Equal("Murkiness", ComponentEditing.FieldLabel(UnderwaterEditing.Type, "density"));
        Assert.Equal("Water density (kg/m³)", ComponentEditing.FieldLabel(water, "density"));
        var off = new JsonObject { ["enabled"] = false, ["caustics"] = 0f };
        Assert.Equal(["enabled", "reach", "caustics", "muffleSound"],
            UnderwaterEditing.Type.Fields.Select(field => field.Name).Where(name => UnderwaterEditing.Shows(name, off)));
    }

    /// <summary>webgpu.js sizes its buffers with numbers, and both shaders index the waves with one.</summary>
    [Fact]
    public void The_browser_and_the_shaders_lay_the_data_out_as_the_engine_does()
    {
        var script = File.ReadAllText(Path.Combine(Root(), "src/Vultured.Web/wwwroot/webgpu.js"));
        Assert.Equal(Unsafe.SizeOf<GpuUnderwater>(), Number(script, @"const frameBytes = [^;]*\+ (\d+);"));
        Assert.Equal(Unsafe.SizeOf<WaterSurfaceUniforms>(), Number(script, @"const waterUniformBytes = (\d+);"));
        Assert.Equal((int)System.Runtime.InteropServices.Marshal.OffsetOf<WaterSurfaceUniforms>("<View>k__BackingField") / sizeof(float),
            Number(script, @"const waterViewFloat = (\d+);"));
        Assert.Equal(GpuCausticWater.SmallWaves, Number(File.ReadAllText(Path.Combine(Root(), "src/Vultured.Web/wwwroot/mesh.wgsl")), @"const SMALL_WAVES = (\d+);"));
        Assert.Equal(GpuCausticWater.SmallWaves, Number(File.ReadAllText(Path.Combine(Root(), "src/Vultured/Shaders/caustics.glsl")), @"const int SMALL_WAVES = (\d+);"));

        static int Number(string text, string pattern)
        {
            var match = Regex.Match(text, pattern);
            Assert.True(match.Success, pattern);
            return int.Parse(match.Groups[1].Value);
        }
    }

    [Fact]
    public void Sound_is_muffled_while_the_listener_is_in_the_water()
    {
        using var device = new AudioDevice(output: false);
        using var source = new AudioSource(device, new SoundBuffer(device, AudioMixerTests.Sine(4000))) { Bus = AudioMixer.SfxBus, Loop = true };
        source.Play();
        var scene = new Scene();
        var sea = Add(scene, "Sea", Still, default);
        var dry = Level(1);
        var wet = Level(-2);
        Assert.True(device.Mixer.IsUnderwater);
        Assert.Null(device.Mixer.Snapshot); // The game's own snapshots stay as they are.
        Assert.InRange(wet, 0.0001f, dry * 0.1f);
        Assert.Equal(dry, Level(1), 0.002f);

        // The setting of the water turns it off, and a snapshot of the name replaces the built-in one.
        sea.Components = sea.Components! with { Water = Still with { Underwater = new() { MuffleSound = false } } };
        Assert.Equal(dry, Level(-2), 0.002f);
        sea.Components = sea.Components with { Water = Still };
        device.Mixer.SetSnapshot(new() { Name = AudioMixer.UnderwaterSnapshot, Buses = { [AudioMixer.SfxBus] = new() { Volume = 0.5f } } });
        Assert.Equal(dry / 2, Level(-2), 0.002f);

        float Level(float height)
        {
            device.SetListener(new(0, height, 0), -Vector3.UnitZ, Vector3.UnitY);
            for (var frame = 0; frame < 30; frame++)
            {
                device.Update([scene], 1f / 60);
                device.Render(1.0 / 60);
            }
            return AudioMixerTests.Rms(device.Render(0.5));
        }
    }

    private static string Root([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, "..", ".."));
}
