using System.Numerics;
using Vultured.Physics;
using Xunit.Abstractions;

namespace Vultured.Tests;

/// <summary>Marks in snow, mud and sand: what scripts, characters, wheels and bodies press in, how it fills in, and what a save holds.</summary>
[Collection("Physics")]
public sealed class GroundMarksTests(ITestOutputHelper output)
{
    private static readonly SurfaceMarks Lasting = SurfaceMarks.Mud with { Fill = 0 };

    /// <summary>The example script: turns the marks on, writes in the ground, reads it and wipes it.</summary>
    private sealed class Marker : Behaviour
    {
        public override void Start() => Scene.GroundMarks.Settings = new() { Enabled = true };
        public bool Press(Vector3 at, float size = 0.6f) => Scene.GroundMarks.Stamp(new(at, new(size)));
        public float Depth(Vector3 at) => Scene.GroundMarks.DepthAt(at);
        public void Wipe(Vector3 at, float radius) => Scene.GroundMarks.Clear(at, radius);
        public void Switch(bool on) => Scene.GroundMarks.Enabled = on;
        public void Slow(float speed) => Scene.GroundMarks.Settings = Scene.GroundMarks.Settings with { FillSpeed = speed };
    }

    private static ForceStage Stage(out Marker marker, SurfaceMarks? marks, bool shows = true)
    {
        var stage = new ForceStage();
        stage.App.Surfaces.Types.Register("Ground", new() { Marks = marks });
        stage.Add("Ground", new()
        {
            Body = new() { BoxSize = new(80, 1, 80), Offset = new(0, -0.5f, 0), Surface = "Ground" },
            MeshRenderer = new() { GroundMarks = shows },
        });
        marker = stage.App.AddBehaviour<Marker>(stage.Scene.Root.Add(new Node("Marker")));
        stage.Run(0.05f);
        return stage;
    }

    /// <summary>A flat terrain of 40 m with sixteen layers.</summary>
    private sealed class Field : ITerrainGround
    {
        public Heightfield Heightfield { get; } = new(new float[81 * 81], 81, 0.5f, new(-20));
        public SplatMap Splat { get; } = new(80, new(-20), 40, SplatMap.MaxLayers);
        public IReadOnlyList<string> LayerNames { get; } = [.. Enumerable.Range(0, SplatMap.MaxLayers).Select(static layer => $"Layer {layer}")];
        public void Paint(int layer, Vector2 center, float radius, float strength, float falloff) => Splat.Paint(layer, center, radius, strength, falloff);
    }

    private static WeatherSystem Weather(WeatherState state) => new(WeatherProfile.From(state));

    [Fact]
    public void A_script_presses_reads_and_wipes_marks()
    {
        using var stage = Stage(out var marker, Lasting);
        Assert.True(marker.Press(Vector3.Zero));
        Assert.Equal(Lasting.Depth, marker.Depth(Vector3.Zero), 3);
        Assert.True(marker.Depth(new(0.33f, 0, 0)) < 0, "The ground rises beside the mark.");
        Assert.Equal(0, marker.Depth(new(2, 0, 0)));
        Assert.Equal(Lasting, stage.Scene.GroundMarks.Read(Vector3.Zero)!.Value.Marks);
        Assert.Equal(Lasting.Depth, stage.Scene.GroundMarks.SoftnessAt(new(5, 0, 5)), 3);

        Assert.True(marker.Press(new(3, 0, 0)));
        marker.Wipe(Vector3.Zero, 1);
        Assert.Equal(0, marker.Depth(Vector3.Zero));
        Assert.True(marker.Depth(new(3, 0, 0)) > 0);

        marker.Switch(false);
        Assert.False(marker.Press(new(-3, 0, 0)));
        Assert.True(marker.Depth(new(3, 0, 0)) > 0, "Marks stay while they are off.");
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Hard_ground_and_meshes_that_do_not_take_marks_stay_smooth(bool soft, bool shows)
    {
        using var stage = Stage(out var marker, soft ? Lasting : null, shows);
        Assert.False(marker.Press(Vector3.Zero));
        Assert.Equal(0, marker.Depth(Vector3.Zero));
        Assert.Equal(0, stage.Scene.GroundMarks.Stats.Tiles);
    }

    [Fact]
    public void The_surface_and_the_snow_decide_the_depth()
    {
        using var stage = Stage(out var marker, null);
        stage.Scene.Weather = Weather(new() { SnowCover = 0.5f });
        Assert.True(marker.Press(Vector3.Zero));
        Assert.Equal(0.5f * SurfaceMarks.Snow.Depth, marker.Depth(Vector3.Zero), 3);

        stage.App.Surfaces.Types.Register("Ground", new() { Marks = SurfaceMarks.Sand });
        Assert.True(marker.Press(new(4, 0, 0)));
        Assert.Equal(0.5f * SurfaceMarks.Snow.Depth + SurfaceMarks.Sand.Depth, marker.Depth(new(4, 0, 0)), 3);

        // A roof keeps the snow off.
        stage.Add("Roof", new() { Body = new() { BoxSize = new(4, 0.2f, 4) } }, new(10, 3, 0));
        stage.Run(0.05f);
        Assert.Equal(SurfaceMarks.Sand.Depth, stage.Scene.GroundMarks.SoftnessAt(new(10, 0, 0)), 3);
    }

    [Fact]
    public void Ground_as_soft_as_snow_keeps_its_marks_in_clear_weather()
    {
        using var stage = Stage(out var marker, SurfaceMarks.Snow with { });
        var marks = stage.Scene.GroundMarks;
        stage.Scene.Weather = Weather(new());
        marker.Press(Vector3.Zero);
        for (var i = 0; i < 30; i++) marks.Advance(1);
        Assert.InRange(marker.Depth(Vector3.Zero), 0.9f * SurfaceMarks.Snow.Depth, SurfaceMarks.Snow.Depth);
        // Other settings for the snow of the weather are not for this ground.
        marks.Settings = marks.Settings with { Snow = SurfaceMarks.Snow with { Depth = 0.3f } };
        Assert.Equal(SurfaceMarks.Snow, marks.Read(Vector3.Zero)!.Value.Marks);

        // Both are in the file as what they are.
        var bytes = marks.Save();
        Assert.True(marks.Load(bytes));
        for (var i = 0; i < 30; i++) marks.Advance(1);
        Assert.True(marker.Depth(Vector3.Zero) > 0.8f * SurfaceMarks.Snow.Depth);
    }

    [Fact]
    public void Marks_stop_at_a_hole_and_take_the_layer_they_are_on_among_sixteen()
    {
        using var stage = new ForceStage();
        var field = new Field();
        stage.Scene.Landscape = new() { Layers = [.. Enumerable.Range(0, SplatMap.MaxLayers).Select(static layer => new LandscapeLayer(null, 1, 1) { Name = $"Layer {layer}", Surface = $"Ground {layer}" })] };
        stage.App.Surfaces.Types.Register("Ground 3", new() { Marks = Lasting });
        stage.App.Surfaces.Types.Register("Ground 15", new() { Marks = SurfaceMarks.Snow with { Fill = 0 } });
        var marks = stage.Scene.GroundMarks;
        marks.Host = new() { Terrain = () => field, Surfaces = stage.App.Surfaces.Types };
        marks.Settings = new() { Enabled = true };
        field.Paint(3, new(-5, 0), 3, 1, 0);
        field.Paint(15, new(5, 0), 3, 1, 0);

        Assert.True(marks.Stamp(new(new(-5, 0, 0), new(0.6f))));
        Assert.True(marks.Stamp(new(new(5, 0, 0), new(0.6f))));
        Assert.False(marks.Stamp(new(new(0, 0, 10), new(0.6f))), "The other layers are hard.");
        Assert.Equal(Lasting.Depth, marks.DepthAt(new(-5, 0, 0)), 3);
        Assert.Equal(SurfaceMarks.Snow.Depth, marks.DepthAt(new(5, 0, 0)), 3);
        var uniforms = Follow(marks);
        Assert.Equal((Lasting.Depth, SurfaceMarks.Snow.Depth), (uniforms.Layers[0].W, uniforms.Layers[3].W));

        // A track that runs over a hole goes on behind it, and nothing hangs over the hole.
        field.Heightfield.Holes.Cut(new(5, 0), 0.6f, square: true);
        marks.Clear();
        Assert.True(marks.Track(new(3, 0, 0), new(7, 0, 0), 0.4f));
        for (var x = 3.1f; x < 6.9f; x += 0.1f)
            for (var z = -0.6f; z <= 0.6f; z += 0.1f)
                if (!field.Heightfield.HasGround(MathF.Floor(x / marks.Settings.TexelSize) * marks.Settings.TexelSize + marks.Settings.TexelSize / 2, MathF.Floor(z / marks.Settings.TexelSize) * marks.Settings.TexelSize + marks.Settings.TexelSize / 2))
                    Assert.Equal(0, marks.DepthAt(new(x, 0, z)));
        Assert.True(marks.DepthAt(new(3.5f, 0, 0)) > 0.1f && marks.DepthAt(new(6.5f, 0, 0)) > 0.1f);

        static GroundMarkUniforms Follow(SceneGroundMarks marks)
        {
            marks.Follow(Vector3.Zero);
            return marks.Uniforms(Vector3.Zero, followed: true);
        }
    }

    [Fact]
    public void Snow_of_a_weather_region_takes_marks_there_and_nowhere_else()
    {
        using var stage = Stage(out var marker, null);
        var marks = stage.Scene.GroundMarks;
        var weather = stage.Scene.Weather = Weather(new());
        weather.Profiles.Register("Drifts", WeatherProfile.From(new WeatherState { SnowCover = 1 }));
        var peak = stage.Scene.CreateWeatherRegion("Peak", new(20, 0, 0), new() { Profile = "Drifts", Size = new(20), BlendDistance = 2, TransitionSeconds = 0 });
        weather.Update(0.1f, Vector3.Zero);
        Assert.True(marker.Press(new(20, 0, 0)));
        Assert.False(marker.Press(new(-20, 0, 0)));
        Assert.Equal(SurfaceMarks.Snow.Depth, marker.Depth(new(20, 0, 0)), 3);
        for (var i = 0; i < 10; i++) marks.Advance(1);
        Assert.True(marker.Depth(new(20, 0, 0)) > 0.1f, "The clear weather around it does not melt them.");
        peak.Visible = false;
        weather.Update(0.1f, Vector3.Zero);
        for (var i = 0; i < 10; i++) marks.Advance(1);
        Assert.Equal(0, marker.Depth(new(20, 0, 0)));
    }

    [Fact]
    public void Clearing_from_a_scene_loaded_beside_the_active_one_clears_what_that_holds()
    {
        using var stage = Stage(out var marker, Lasting);
        var room = new Scene();
        stage.Scene.LoadedWith = room.LoadedWith = [stage.Scene, room];
        marker.Press(Vector3.Zero);
        Assert.True(room.GroundMarks.DepthAt(Vector3.Zero) > 0);
        room.GroundMarks.Clear();
        Assert.Equal(0, marker.Depth(Vector3.Zero));
        // A scene that goes away takes nothing with it.
        marker.Press(Vector3.Zero);
        room.Clear();
        Assert.True(marker.Depth(Vector3.Zero) > 0);
    }

    [Fact]
    public void Marks_fill_in_with_time_and_sooner_while_it_snows()
    {
        using var stage = Stage(out var marker, SurfaceMarks.Mud with { Fill = 0.03f });
        var marks = stage.Scene.GroundMarks;
        marker.Press(Vector3.Zero);
        for (var i = 0; i < 60; i++) marks.Advance(1);
        Assert.Equal(0.04f, marker.Depth(Vector3.Zero), 3);
        Assert.Equal(60, marks.Read(Vector3.Zero)!.Value.Age, 1);

        marker.Slow(0);
        for (var i = 0; i < 60; i++) marks.Advance(1);
        Assert.Equal(0.04f, marker.Depth(Vector3.Zero), 3);

        marker.Slow(1);
        stage.Scene.Weather = Weather(new() { Snow = 1 });
        for (var i = 0; i < 30; i++) marks.Advance(1);
        Assert.Equal(0.01f, marker.Depth(Vector3.Zero), 3);
        for (var i = 0; i < 60; i++) marks.Advance(1);
        Assert.Equal(0, marks.Stats.Tiles);
    }

    [Fact]
    public void The_store_is_bounded_and_drops_what_lies_farthest_from_the_camera()
    {
        using var stage = Stage(out var marker, Lasting);
        var marks = stage.Scene.GroundMarks;
        marks.Settings = marks.Settings with { MaxTiles = 16 };
        marks.Follow(new(-30, 2, 0));
        for (var x = -30; x <= 30; x += 2) marker.Press(new(x + 1, 0, 1), 0.4f);
        Assert.Equal(16, marks.Stats.Tiles);
        Assert.True(marker.Depth(new(-29, 0, 1)) > 0);
        Assert.Equal(0, marker.Depth(new(29, 0, 1)));
    }

    [Fact]
    public void Marks_come_back_into_the_picture_with_the_camera()
    {
        using var stage = Stage(out var marker, Lasting);
        var marks = stage.Scene.GroundMarks;
        marker.Press(new(1, 0, 1), 0.4f);
        var chain = new Half[GroundMarkTile.ChainSamples * 2];

        int Draw(Vector3 camera)
        {
            var map = marks.Follow(camera)!;
            var count = map.Pending.Count;
            for (var i = 0; i < count; i++) marks.Write(map, i, chain);
            return count;
        }
        Assert.Equal(1, Draw(Vector3.Zero));
        Assert.Equal(0, Draw(new(0.5f, 0, 0)));
        // Another part of the world takes the same place in the texture, and gives it back.
        var width = marks.Follow(Vector3.Zero)!.Tiles * marks.TileWidth;
        Assert.Equal(1, Draw(new(width, 0, 0)));
        Assert.Equal(1, Draw(Vector3.Zero));
        Assert.Contains(chain, sample => (float)sample < 0);
    }

    [Fact]
    public void A_walking_character_leaves_left_and_right_footprints()
    {
        using var stage = Stage(out var marker, Lasting);
        var walker = stage.Add("Walker", new() { Character = new() { Keyboard = false } }, new(0, 0.05f, 0));
        stage.Run(0.5f);
        var character = stage.App.GetCharacter(walker)!;
        stage.Run(3, () => character.Move(new Vector3(0, 0, -1.5f), ForceStage.Frame));
        var feet = character.FootPosition;
        Assert.True(feet.Z < -3, $"The character walked to {feet}.");
        int Prints(float side)
        {
            var count = 0;
            var on = false;
            for (var z = -1f; z > -3; z -= 0.02f)
            {
                var pressed = marker.Depth(new(side, 0, z)) > 0.02f;
                if (pressed && !on) count++;
                on = pressed;
            }
            return count;
        }
        Assert.InRange(Prints(-0.108f), 1, 4);
        Assert.InRange(Prints(0.108f), 1, 4);
        Assert.Equal(0, Prints(0.5f));
    }

    [Fact]
    public void Wheels_leave_continuous_tracks()
    {
        using var stage = Stage(out var marker, Lasting);
        using var car = new Vehicle(stage.App.Physics, VehicleDescription.Sedan(), new(0, 0.3f, 10), Quaternion.Identity);
        stage.Run(1);
        car.Throttle = 0.5f;
        var start = car.WheelStates[0].ContactPoint;
        stage.Run(3);
        var end = car.WheelStates[0].ContactPoint;
        Assert.True(Vector3.Distance(start, end) > 3, $"The car drove from {start} to {end}.");
        for (var t = 0.1f; t < 0.9f; t += 0.02f)
            Assert.True(marker.Depth(Vector3.Lerp(start, end, t)) > 0.5f * Lasting.Depth, $"No track at {t:0.00}.");
        // Between the wheels the chassis touches nothing.
        var middle = (start + car.WheelStates[1].ContactPoint) / 2;
        Assert.True(marker.Depth(middle) <= 0);

        stage.Scene.GroundMarks.Settings = stage.Scene.GroundMarks.Settings with { Vehicles = false };
        stage.Scene.GroundMarks.Clear();
        stage.Run(0.5f);
        Assert.Equal(0, stage.Scene.GroundMarks.Stats.Tiles);
    }

    [Fact]
    public void A_crate_at_rest_and_a_rolling_ball_press_in()
    {
        using var stage = Stage(out var marker, Lasting);
        stage.Crate(new(0, 0.6f, 0));
        stage.Add("Ball", new() { Body = new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Radius = 0.5f, Mass = 5 } }, new(5, 0.55f, 0));
        stage.Run(1);
        Assert.Equal(Lasting.Depth, marker.Depth(new(0.3f, 0, 0.3f)), 2);
        Assert.True(marker.Depth(new(0.7f, 0, 0)) <= 0);
        Assert.True(marker.Depth(new(5, 0, 0)) > 0.8f * Lasting.Depth);
        Assert.True(marker.Depth(new(5.4f, 0, 0)) <= 0);
        var samples = stage.Scene.GroundMarks.Stats.Samples;
        stage.Run(0.5f);
        Assert.Equal(samples, stage.Scene.GroundMarks.Stats.Samples);
    }

    [Fact]
    public void Debris_that_comes_to_rest_presses_in()
    {
        using var stage = Stage(out var marker, Lasting);
        stage.App.Breakables.Register("crate", FractureData.Create(FractureTests.Box(new(1)), new() { Pieces = 8, Seed = 2 }));
        var crate = new Node("Crate") { Components = new() { MeshRenderer = new(), Breakable = new() { Fracture = "crate", AnchorSides = AnchorSides.None, DebrisLifetime = 0 } } };
        crate.Transform.Position = new(0, 1.5f, 0);
        stage.App.Spawn(crate);
        stage.App.GetBreakable(crate)!.Shatter();
        stage.Run(3);
        Assert.NotEmpty(stage.App.Breakables.Debris);
        Assert.All(stage.App.Breakables.Debris, node =>
        {
            Assert.True(node.Transform.Position.Y < 1, $"{node.Transform.Position}");
            Assert.True(marker.Depth(node.Transform.Position) > 0.3f * Lasting.Depth, $"Nothing under the piece at {node.Transform.Position}.");
        });
        var samples = stage.Scene.GroundMarks.Stats.Samples;
        stage.App.Breakables.ClearDebris();
        stage.Run(0.5f);
        Assert.Equal(samples, stage.Scene.GroundMarks.Stats.Samples);
    }

    [Fact]
    public void Bodies_in_the_air_count_against_the_limit_of_a_frame_and_all_get_their_turn()
    {
        using var stage = Stage(out var marker, Lasting);
        stage.Scene.GroundMarks.Settings = stage.Scene.GroundMarks.Settings with { MaxBodies = 1 };
        for (var i = 0; i < 6; i++) stage.Crate(new(-10 + 3 * i, 20, 0), gravityScale: 0);
        stage.Crate(new(10, 0.5f, 0));
        stage.Run(ForceStage.Frame);
        stage.Run(0.5f);
        Assert.True(marker.Depth(new(10, 0, 0)) > 0);
    }

    [Fact]
    public void A_large_store_is_written_and_read_without_a_long_pause()
    {
        var random = new Random(3);
        var tiles = Enumerable.Range(0, 1024).Select(index =>
        {
            var tile = new GroundMarkTile(index % 32, index / 32) { Height = 2.5f };
            for (var i = 0; i < GroundMarkTile.Samples; i += random.Next(1, 4)) (tile.Depth[i], tile.Time[i], tile.Kind[i]) = (random.NextSingle() * 0.2f - 0.02f, 90, (byte)(index % 2));
            return tile;
        }).ToArray();
        GroundKind[] kinds = [new(SurfaceMarks.Snow, true), new(SurfaceMarks.Mud, false)];
        GroundMarkFile.Read(GroundMarkFile.Write(0.05f, 100, kinds, tiles[..4]));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var bytes = GroundMarkFile.Write(0.05f, 100, kinds, tiles);
        var written = clock.Elapsed;
        var read = GroundMarkFile.Read(bytes);
        var elapsed = clock.Elapsed;
        Assert.Equal(kinds, read.Kinds);
        Assert.Equal((31, 31, 2.5f), (read.Tiles[^1].X, read.Tiles[^1].Z, read.Tiles[^1].Height));
        for (var i = 0; i < GroundMarkTile.Samples; i++)
        {
            Assert.Equal(tiles[7].Depth[i], read.Tiles[7].Depth[i], 0.00026f);
            if (tiles[7].Depth[i] != 0) Assert.Equal(-10, read.Tiles[7].Time[i]);
        }
        output.WriteLine($"{written.TotalMilliseconds:0} ms to write, {(elapsed - written).TotalMilliseconds:0} ms to read, {bytes.Length >> 10} KiB");
        Assert.True(elapsed.TotalSeconds < 3, $"{elapsed}");
    }

    [Fact]
    public async Task A_list_of_the_slots_does_not_unpack_marks_and_a_load_refuses_damaged_ones()
    {
        using var stage = Stage(out var marker, Lasting);
        marker.Press(Vector3.Zero);
        await stage.App.Saves.Save("snow");
        var json = System.Text.Json.Nodes.JsonNode.Parse(stage.App.Saves.ReadText("snow")!)!;
        Assert.NotNull(json["scenes"]![0]!["groundMarks"]);
        json["scenes"]![0]!["groundMarks"] = Convert.ToBase64String([1, 2, 3, 4]);
        var file = SaveFile.Read(json.ToJsonString());
        Assert.Equal("snow", file.Info.Slot);
        Assert.Throws<InvalidDataException>(file.Scenes[0].Unpack);
    }

    [Fact]
    public void Saved_marks_come_back_and_broken_ones_are_refused()
    {
        using var stage = Stage(out var marker, Lasting);
        var marks = stage.Scene.GroundMarks;
        marker.Press(new(1, 0, 1));
        marks.Advance(5);
        var bytes = marks.Save();
        marks.Clear();
        Assert.True(marks.Load(bytes));
        Assert.Equal(Lasting.Depth, marker.Depth(new(1, 0, 1)), 3);
        Assert.Equal(5, marks.Read(new(1, 0, 1))!.Value.Age, 1);
        Assert.Throws<InvalidDataException>(() => marks.Load(bytes.AsSpan(0, bytes.Length / 2)));
        Assert.True(marker.Depth(new(1, 0, 1)) > 0, "What cannot be read changes nothing.");
        marks.Settings = marks.Settings with { TexelSize = 0.1f };
        Assert.False(marks.Load(bytes));
    }

    [Fact]
    public void Settings_are_saved_with_the_scene_and_checked()
    {
        var scene = new Scene();
        Assert.DoesNotContain("groundMarks", SceneSerializer.Save(scene), StringComparison.OrdinalIgnoreCase);
        scene.GroundMarks.Settings = new() { Enabled = true, Range = 30, Snow = SurfaceMarks.Snow with { Depth = 0.25f }, Bodies = false };
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(scene.GroundMarks.Settings, loaded.GroundMarks.Settings);
        Assert.Throws<ArgumentException>(() => scene.GroundMarks.Settings = new() { Range = 500 });
        Assert.Throws<ArgumentException>(() => scene.GroundMarks.Stamp(new(Vector3.Zero, Vector2.Zero)));
        loaded.Clear();
        Assert.False(loaded.GroundMarks.Enabled);
    }
}
