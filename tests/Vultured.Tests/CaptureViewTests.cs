using System.Numerics;
using Vultured.Editor;
using Vultured.Testing;
using Assert = Xunit.Assert;

namespace Vultured.Tests;

public sealed class CaptureViewTests
{
    private const float Aspect = 16f / 9;
    private static readonly Vector2 Size = new(1600, 900);
    private static readonly Aabb Box = new(new(9, 0, -3), new(11, 6, 1));

    [Theory]
    [InlineData("front", 0, 0, 1)]
    [InlineData("back", 0, 0, -1)]
    [InlineData("left", -1, 0, 0)]
    [InlineData("right", 1, 0, 0)]
    [InlineData("top", 0, 1, 0)]
    [InlineData("bottom", 0, -1, 0)]
    public void An_axis_view_is_orthographic_and_stands_just_outside_its_side(string angle, float x, float y, float z)
    {
        var camera = CaptureView.Frame(angle, Box, Aspect, 1);
        var side = new Vector3(x, y, z);
        Assert.Equal(ProjectionMode.Orthographic, camera.Projection);
        Assert.True(Vector3.Distance(-side, camera.Forward) < 1e-4f);
        var distance = Vector3.Dot(camera.Position - Box.Center, side) - Vector3.Dot(Box.Extents, Vector3.Abs(side));
        Assert.InRange(distance, camera.Near, 1);
    }

    [Theory]
    [InlineData("front")]
    [InlineData("top")]
    [InlineData("perspective")]
    [InlineData("120, -10")]
    public void Every_angle_shows_the_whole_box_and_fills_the_picture_with_it(string angle)
    {
        var camera = CaptureView.Frame(angle, Box, Aspect, 1);
        var (min, max) = CaptureView.Project(camera, Box, Size)!.Value;
        Assert.True(min.X > 0 && min.Y > 0 && max.X < Size.X && max.Y < Size.Y, $"{min} {max}");
        Assert.True(MathF.Max((max.X - min.X) / Size.X, (max.Y - min.Y) / Size.Y) > 0.5f, $"{min} {max}");
    }

    [Fact]
    public void An_angle_in_degrees_turns_right_and_looks_down()
    {
        var (forward, axis) = CaptureView.Direction("90,-30");
        Assert.Null(axis);
        Assert.True(Vector3.Distance(new(MathF.Cos(MathF.PI / 6), -0.5f, 0), forward) < 1e-4f, forward.ToString());
        Assert.Throws<ArgumentException>(() => CaptureView.Direction("sideways"));
        Assert.Throws<ArgumentException>(() => CaptureView.Direction("10,95"));
    }

    [Fact]
    public void A_box_around_the_camera_ends_at_the_near_plane_and_one_behind_it_does_not_show()
    {
        var camera = new Camera { Position = Vector3.Zero };
        camera.LookAt(-Vector3.UnitZ);
        Assert.Equal((Vector2.Zero, Size), CaptureView.Project(camera, new(new(-5), new(5)), Size));
        Assert.Null(CaptureView.Project(camera, new(new(-1, -1, 3), new(1, 1, 5)), Size));
        Assert.Null(CaptureView.Project(camera, new(new(100, -1, -5), new(102, 1, -4)), Size));
    }

    [Fact]
    public void The_options_name_their_views_and_refuse_what_does_not_fit_together()
    {
        Assert.True(new CaptureOptions().IsPlain);
        Assert.Equal(["main"], new CaptureOptions(Labels: true).Views());
        Assert.Equal(["perspective"], new CaptureOptions(Nodes: ["Door"]).Views());
        Assert.Equal(["camera", "position", "top", "front"], new CaptureOptions(Vector3.One, Vector3.Zero, Camera: "Shot", Angles: ["Top", "front", "top"]).Views());
        Assert.Throws<ArgumentException>(new CaptureOptions(Isolate: true).Check);
        Assert.Throws<ArgumentException>(new CaptureOptions(Position: Vector3.One).Check);
        Assert.Throws<ArgumentException>(new CaptureOptions(Target: Vector3.One).Check);
        Assert.Throws<ArgumentException>(new CaptureOptions(Position: Vector3.One, Target: Vector3.One).Check);
        Assert.Throws<ArgumentException>(new CaptureOptions(Angles: ["up"]).Check);
        new CaptureOptions(Position: Vector3.One, Nodes: ["Door"]).Check();
    }

    [Fact]
    public void Nodes_are_found_by_name_or_identifier()
    {
        var scene = new Scene();
        var (first, second) = (scene.Root.Add(new Node("Door")), scene.Root.Add(new Node("Door")));
        Assert.Equal([first, second], CaptureView.Resolve([scene.Root], ["Door", first.Id.ToString()]));
        Assert.Equal([second], CaptureView.Resolve([scene.Root], [second.Id.ToString()]));
        Assert.Contains("'Window'", Assert.Throws<ArgumentException>(() => CaptureView.Resolve([scene.Root], ["Window"])).Message);
    }

    [Fact]
    public void Isolating_leaves_the_chosen_nodes_and_every_light()
    {
        var scene = new Scene();
        var chosen = scene.Root.Add(new Node("Chosen") { Components = new() { Water = new() } });
        var other = scene.Root.Add(new Node("Other") { Components = new() { Water = new(), PointLight = new() } });
        var sun = scene.CreateSun(-Vector3.UnitY, DirectionalLightSettings.Daylight);
        scene.Emitters.Add(new ParticleEmitter(4));

        CaptureView.Isolate(scene, [chosen]);

        Assert.NotNull(chosen.Components!.Water);
        Assert.Null(other.Components!.Water);
        Assert.NotNull(other.Components.PointLight);
        Assert.Same(sun, scene.SunNode);
        Assert.Empty(scene.Emitters);
    }

    [Fact]
    public void A_contact_sheet_holds_every_picture_in_reading_order()
    {
        var sheet = CaptureView.ContactSheet([Flat(10), Flat(20), Flat(30)], width: 204);
        Assert.Equal((204, 104), (sheet.Width, sheet.Height));
        Assert.Equal((10, 20, 30, 0), (At(50, 25), At(150, 25), At(50, 80), At(150, 80)));

        int At(int x, int y) => sheet.Rgba[(y * sheet.Width + x) * 4];
        static Picture Flat(byte value) => new(400, 200, [.. Enumerable.Repeat(value, 400 * 200 * 4)]);
    }
}
