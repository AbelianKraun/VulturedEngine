using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Marks in snow, mud and sand: what scripts, characters, wheels and bodies press in, how it fills in, and what a save holds.</summary>
[Collection("Physics")]
public sealed class GroundMarksTests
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
