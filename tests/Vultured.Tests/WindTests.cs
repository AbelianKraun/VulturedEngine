using System.Numerics;
using Vultured.Physics.Soft;

namespace Vultured.Tests;

/// <summary>The one wind of a scene: the global one, Wind zones, and that everything it moves reads the same air.</summary>
[Collection("Physics")]
public sealed class WindTests
{
    private static readonly WindZoneSettings Steady = new() { Size = new(8), Direction = Vector3.UnitX, Strength = 6, Gustiness = 0, Turbulence = 0 };

    private static Scene Calm()
    {
        var scene = new Scene();
        scene.Wind.Velocity = Vector2.Zero;
        return scene;
    }

    private static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-3f) =>
        Assert.True(Vector3.Distance(expected, actual) <= tolerance, $"Expected {expected}, got {actual}.");

    /// <summary>The example script: a fan that makes its zone, turns it round, rolls away and switches off.</summary>
    private sealed class Fan : Behaviour
    {
        public override void Start() => Node.Components = new() { WindZone = Steady };
        public void Reverse() => App.GetWindZone(Node)!.Settings = Steady with { Direction = -Vector3.UnitX };
        public void RollTo(Vector3 position) => Node.Transform.Position = position;
        public void Switch(bool on) => Node.Visible = on;
        public void PackAway() => Node.Components = null;
        public Vector3 Feel(Vector3 position) => Scene.Wind.At(position);
    }

    [Fact]
    public void A_script_turns_moves_switches_and_removes_a_zone()
    {
        using var stage = new ForceStage();
        stage.Scene.Wind.Velocity = Vector2.Zero;
        var fan = stage.App.AddBehaviour<Fan>(stage.Scene.Root.Add(new Node("Fan")));
        stage.Run(0.1f);
        Near(new(6, 0, 0), fan.Feel(Vector3.Zero));

        void After(Action change, Vector3 wind)
        {
            change();
            stage.Run(0.05f);
            Near(wind, fan.Feel(Vector3.Zero));
        }
        After(fan.Reverse, new(-6, 0, 0));
        After(() => fan.RollTo(new(20, 0, 0)), Vector3.Zero);
        Near(new(-6, 0, 0), fan.Feel(new(20, 0, 0)));
        After(() => fan.RollTo(Vector3.Zero), new(-6, 0, 0));
        After(() => fan.Switch(false), Vector3.Zero);
        After(() => fan.Switch(true), new(-6, 0, 0));
        After(fan.PackAway, Vector3.Zero);
        Assert.Null(stage.App.GetWindZone(fan.Node));
    }

    [Fact]
    public void Zones_add_to_each_other_and_to_the_global_wind()
    {
        var scene = new Scene();
        scene.Wind.Velocity = new(1, 2);
        scene.CreateWindZone("East", Vector3.Zero, Steady);
        scene.CreateWindZone("Up", new(1, 0, 0), Steady with { Direction = Vector3.UnitY, Strength = 3 });
        scene.Wind.Refresh();
        Near(new(7, 3, 2), scene.Wind.At(Vector3.Zero));
        Near(new(6, 3, 0), scene.Wind.At(Vector3.Zero, global: false));
        Near(new(1, 0, 2), scene.Wind.At(new(0, 50, 0)));
    }

    [Theory]
    [InlineData(WindZoneMode.Directional, 1, 0, 0)]
    [InlineData(WindZoneMode.Radial, 1, 0, 0)]
    [InlineData(WindZoneMode.Vortex, 0, 1, 0)]
    public void Strength_falls_off_towards_the_edge(WindZoneMode mode, float x, float y, float z)
    {
        var scene = Calm();
        var node = scene.CreateWindZone("Zone", new(10, 0, 0), Steady with { Mode = mode, Radius = 4, Height = 8, Falloff = 0.5f });
        var zone = node.Runtime.WindZone!;
        var out4 = new Vector3(x, y, z) * 4;
        var center = node.Transform.Position;
        Assert.Equal(1, zone.WeightAt(center + out4 * 0.4f), 1e-4f);
        Assert.Equal(0.5f, zone.WeightAt(center + out4 * 0.75f), 1e-4f);
        Assert.InRange(zone.WeightAt(center + out4 * 0.98f), 0, 0.01f);
        Assert.Equal(0, zone.WeightAt(center + out4 * 1.01f));
        zone.Settings = zone.Settings with { Falloff = 0 };
        Assert.Equal(1, zone.WeightAt(center + out4 * 0.98f));
    }

    [Fact]
    public void A_blast_blows_outward_and_a_vortex_circles_lifts_and_pulls()
    {
        var scene = Calm();
        var node = scene.CreateWindZone("Zone", Vector3.Zero, Steady with { Mode = WindZoneMode.Radial, Radius = 10, Falloff = 0 });
        var zone = node.Runtime.WindZone!;
        Near(new(6, 0, 0), zone.At(new(3, 0, 0)));
        Near(new(0, 0, -6), zone.At(new(0, 0, -3)));
        Near(Vector3.Zero, zone.At(Vector3.Zero));

        zone.Settings = zone.Settings with { Mode = WindZoneMode.Vortex, Lift = 2, Pull = 1 };
        Near(new(-1, 2, -6), zone.At(new(3, 0, 0)));

        // The axis turns with the node.
        node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        Near(new(-1, 6, 2), zone.At(new(3, 0, 0)));
    }

    [Fact]
    public void A_zone_reaches_only_its_layers_and_the_scaled_box()
    {
        var scene = Calm();
        var node = scene.CreateWindZone("Zone", Vector3.Zero, Steady with { LayerMask = 0b10, Falloff = 0 });
        scene.Wind.Refresh();
        Near(new(6, 0, 0), scene.Wind.At(Vector3.Zero, 0b110));
        Near(Vector3.Zero, scene.Wind.At(Vector3.Zero, 0b1));

        Near(Vector3.Zero, scene.Wind.At(new(0, 0, 7)));
        node.Transform.Scale = new(2);
        scene.Wind.Refresh();
        Near(new(6, 0, 0), scene.Wind.At(new(0, 0, 7)));
    }

    [Fact]
    public void Gusts_swing_around_the_mean_and_pass_with_time()
    {
        var scene = new Scene();
        scene.Wind.Velocity = new(10, 0);
        scene.Wind.Settings = new() { Gustiness = 0.5f, GustFrequency = 1 };
        var (low, high, sum) = (float.MaxValue, float.MinValue, 0f);
        for (var frame = 0; frame < 6000; frame++)
        {
            scene.Wind.Advance(1f / 60);
            var speed = scene.Wind.At(Vector3.Zero).X;
            (low, high, sum) = (MathF.Min(low, speed), MathF.Max(high, speed), sum + speed);
        }
        Assert.InRange(low, 5, 6.5f);
        Assert.InRange(high, 13.5f, 15);
        Assert.Equal(10, sum / 6000, 0.1f);
        Near(new(10, 0, 0), scene.Wind.Mean);
    }

    [Fact]
    public void Old_scenes_keep_their_wind_and_new_settings_survive_the_file()
    {
        var old = new Scene();
        old.Lighting = old.Lighting with { WindVelocity = new(4, -3) };
        var json = SceneSerializer.Save(old);
        Assert.DoesNotContain("gustiness", json);
        var loaded = SceneSerializer.Load(json, _ => null, _ => null);
        Near(new(4, 0, -3), loaded.Wind.At(new(12, 3, 8)));

        loaded.Wind.Velocity = new(1, 1);
        Assert.Equal(new(1, 1), loaded.Lighting.WindVelocity);
        loaded.Wind.Settings = new() { Gustiness = 0.4f, Turbulence = 0.2f };
        var zone = Steady with { Mode = WindZoneMode.Vortex, Lift = 1, LayerMask = 6 };
        loaded.CreateWindZone("Zone", new(1, 2, 3), zone);
        loaded.Rendering.Fog.FollowWind = true;
        var again = SceneSerializer.Load(SceneSerializer.Save(loaded), _ => null, _ => null);
        Assert.Equal(loaded.Wind.Settings, again.Wind.Settings);
        Assert.Equal(new(1, 1), again.Wind.Velocity);
        Assert.Equal(zone, again.Root.Find("Zone")!.Components!.WindZone);
        Assert.True(again.Rendering.Fog.FollowWind);
    }

    [Fact]
    public void The_weather_drives_the_global_wind()
    {
        var scene = new Scene { Weather = new WeatherSystem(WeatherPreset.Storm) };
        var storm = scene.Weather.Current.Wind;
        Near(new(storm.X, 0, storm.Y), scene.Wind.At(Vector3.Zero));
        scene.Weather = null;
        Near(new(8, 0, 3), scene.Wind.At(Vector3.Zero));
    }

    [Fact]
    public void Particles_and_followers_reach_the_speed_the_query_gives()
    {
        var scene = Calm();
        var emitter = new ParticleEmitter(1) { Rate = 0, SpeedMin = 0, SpeedMax = 0, LifetimeMin = 100, LifetimeMax = 100, Gravity = Vector3.Zero };
        scene.Emitters.Add(emitter);
        var zone = scene.CreateWindZone("Zone", Vector3.Zero, Steady with { Size = new(500), Falloff = 0 });
        emitter.Burst(1);
        void Run() { for (var i = 0; i < 300; i++) scene.UpdateEmitters(1f / 60); }
        Run();
        Near(scene.Wind.At(emitter.Particles[0].Position), emitter.Particles[0].Velocity, 0.01f);

        // Force zones reach the same speed when they follow the wind.
        zone.Visible = false;
        emitter.WindInfluence = 0;
        scene.Wind.Velocity = new(0, 9);
        scene.Root.Add(new Node { Components = new() { ForceZone = new() { Size = new(500), Direction = Vector3.UnitY, Strength = 40, FollowWind = true } } });
        Run();
        Assert.Equal(scene.Wind.At(emitter.Particles[0].Position).Z, emitter.Particles[0].Velocity.Z, 0.01f);
        Assert.Equal(0, emitter.Particles[0].Velocity.Y, 0.01f);
    }

    [Fact]
    public void The_global_wind_moves_particles_only_when_they_ask()
    {
        var scene = new Scene();
        var emitter = new ParticleEmitter(1) { Rate = 0, SpeedMin = 0, SpeedMax = 0, LifetimeMin = 100, LifetimeMax = 100, Gravity = Vector3.Zero };
        scene.Emitters.Add(emitter);
        emitter.Burst(1);
        for (var i = 0; i < 60; i++) scene.UpdateEmitters(1f / 60);
        Assert.Equal(Vector3.Zero, emitter.Particles[0].Velocity);
        emitter.GlobalWind = true;
        for (var i = 0; i < 300; i++) scene.UpdateEmitters(1f / 60);
        Near(new(8, 0, 3), emitter.Particles[0].Velocity, 0.01f);
    }

    [Fact]
    public void Cloth_blows_downstream_of_a_zone_and_hangs_outside_it()
    {
        float Tip(Vector3 zoneAt)
        {
            var scene = Calm();
            scene.CreateWindZone("Fan", zoneAt, Steady with { Direction = Vector3.UnitZ });
            scene.Wind.Refresh();
            var world = new SoftWorld { Air = scene.Wind };
            // A vertical flag in the XY plane, pinned along its left edge, with the wind on its face.
            var cloth = world.Add(Cloth.Create(new ClothOptions
            {
                Width = 1.2f, Length = 0.8f, Columns = 16, Rows = 11, Center = new Vector3(0.6f, 2, 0),
                Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2),
            }));
            for (var row = 0; row < cloth.Rows; row++) cloth.Pin(cloth.ParticleAt(0, row));
            for (var i = 0; i < 3 * 60; i++) world.Step(1f / 60);
            return cloth.Positions[cloth.ParticleAt(15, 5)].Z;
        }
        var (blown, hanging) = (Tip(new(0.6f, 2, 0)), Tip(new(0.6f, 2, 30)));
        Assert.True(blown > 0.6f && MathF.Abs(hanging) < 0.05f, $"Free edge at {blown} in the wind and {hanging} outside it.");
    }

    [Fact]
    public void An_ocean_that_follows_the_wind_takes_it_in_steps()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node { Components = new() { Water = new() { WindSpeed = 12, WindDirectionDegrees = 40 } } });
        scene.Wind.Velocity = new(0, 7.1f);
        scene.Wind.Refresh();
        var water = node.Runtime.Water!;
        Assert.Equal(new(12, 40), water.OceanWind);
        water.Settings = water.Settings with { FollowWind = true };
        scene.Wind.Refresh();
        Assert.Equal(new(7, 90), water.OceanWind);
        scene.Wind.Velocity = new(-10, 0.1f);
        Assert.Equal(new(10, 180), water.OceanWind);
    }

    [Fact]
    public void Fog_that_follows_the_wind_drifts_with_the_mean()
    {
        var settings = new VolumetricFogSettings { Enabled = true, Wind = new(1, 0, 0) };
        new FogHistory().Prepare(settings, Matrix4x4.Identity, 0.1f, 100, 2, null, out var own, new(3, 4));
        Assert.Equal(new(2, 0, 0, 0), own.Drift);
        settings.FollowWind = true;
        new FogHistory().Prepare(settings, Matrix4x4.Identity, 0.1f, 100, 2, null, out var scene, new(3, 4));
        Assert.Equal(new(6, 0, 8, 0), scene.Drift);
    }

    [Fact]
    public void Fog_drifts_on_from_where_it_is_when_the_wind_changes()
    {
        var settings = new VolumetricFogSettings { Enabled = true, FollowWind = true };
        var history = new FogHistory();
        history.Prepare(settings, Matrix4x4.Identity, 0.1f, 100, 600, null, out var before, new(1, 0));
        history.Prepare(settings, Matrix4x4.Identity, 0.1f, 100, 601, null, out _, new(1, 0));
        history.Prepare(settings, Matrix4x4.Identity, 0.1f, 100, 601.1f, null, out var after, new(1.1f, 0));
        Assert.InRange(after.Drift.X - before.Drift.X, 1, 1.3f);
        Assert.Equal(1, after.PreviousGrid.Z); // The picture of the frame before still counts.
    }

    [Fact]
    public void A_force_zone_passes_on_only_the_wind_for_the_layer_of_what_it_pushes()
    {
        var scene = Calm();
        scene.CreateWindZone("Fan", Vector3.Zero, Steady with { LayerMask = 2 });
        scene.Root.Add(new Node { Components = new() { ForceZone = new() { Size = new(500), Strength = 40, FollowWind = true } } });
        var emitter = new ParticleEmitter(1) { Gravity = Vector3.Zero, SpeedMin = 0, SpeedMax = 0, LifetimeMin = 100, LifetimeMax = 100, WindInfluence = 0, LayerMask = 1 };
        scene.Emitters.Add(emitter);
        emitter.Burst(1);
        for (var i = 0; i < 60; i++) scene.UpdateEmitters(1f / 60);
        Assert.Equal(0, emitter.Particles[0].Velocity.Length(), 0.01f);
        emitter.LayerMask = 2;
        for (var i = 0; i < 20; i++) scene.UpdateEmitters(1f / 60);
        Assert.True(emitter.Particles[0].Velocity.Length() > 0.5f);
    }

    [Fact]
    public void Looking_for_zones_in_a_still_scene_costs_nothing()
    {
        var scene = Calm();
        for (var i = 0; i < 500; i++) scene.Root.Add(new Node("Group")).Add(new Node("Leaf"));
        var fan = scene.CreateWindZone("Fan", Vector3.Zero, Steady);
        scene.Wind.Refresh();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10; i++) scene.Wind.Refresh();
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 10_000);
        fan.Visible = false;
        scene.Wind.Refresh();
        Assert.True(scene.Wind.Zones.IsEmpty);
    }

    [Fact]
    public void The_shaders_get_the_nearest_zones_on_the_ground_layer()
    {
        var scene = Calm();
        for (var i = 0; i < 20; i++) scene.CreateWindZone($"Zone {i}", new(i * 20, 0, 0), Steady with { Strength = i });
        scene.CreateWindZone("Other layer", Vector3.Zero, Steady with { LayerMask = 2, Strength = 99 });
        scene.Wind.Refresh();
        var sources = new WindSource[WindMath.MaxSources];
        Assert.Equal(16, scene.Wind.Fill(new(380, 0, 0), 1, sources));
        Assert.Equal(Enumerable.Range(4, 16).Reverse().Select(i => (float)i), sources.Select(source => source.Speeds.X));
        // The CPU sees them all.
        Near(new(1, 0, 0), scene.Wind.At(new(20, 0, 0)));
    }

    [Fact]
    public void Settings_that_make_no_wind_are_refused()
    {
        var scene = new Scene();
        var zone = scene.CreateWindZone("Zone", Vector3.Zero, Steady).Runtime.WindZone!;
        Assert.Throws<ArgumentException>(() => zone.Settings = Steady with { Size = Vector3.Zero });
        Assert.Throws<ArgumentException>(() => zone.Settings = Steady with { Direction = Vector3.Zero });
        Assert.Throws<ArgumentException>(() => zone.Settings = Steady with { Falloff = 2 });
        Assert.Throws<ArgumentException>(() => zone.Settings = Steady with { Strength = float.NaN });
        Assert.Throws<ArgumentException>(() => scene.Wind.Settings = new() { Gustiness = 1.5f });
        Assert.Throws<ArgumentException>(() => scene.Wind.Velocity = new(float.NaN, 0));
        Assert.Same(Steady, zone.Settings);
    }
}
