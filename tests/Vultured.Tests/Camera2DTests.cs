using System.Numerics;

namespace Vultured.Tests;

/// <summary>The Camera 2D component moved by scripts in a running scene: what it follows, where it stops and which pixels it shows.</summary>
public sealed class Camera2DTests : IDisposable
{
    private readonly ForceStage _stage = new();
    private readonly Node _hero;
    private readonly Node _eye;

    public Camera2DTests()
    {
        _hero = _stage.Add("Hero", new(), new(3, 1, 0));
        _eye = _stage.Add("Camera", new()
        {
            Camera = new() { Main = true, Projection = ProjectionMode.Orthographic, OrthographicSize = 5 },
            Camera2D = new() { TargetNode = _hero.Id.ToString(), Smoothing = 0, LookAheadSmoothing = 0 },
        }, new(0, 0, 10));
        _stage.App.Window.Resolution = new(1600, 800);
    }

    public void Dispose() => _stage.Dispose();

    private sealed class Runner : Behaviour
    {
        public Vector3 Velocity;
        public Camera2D Camera = null!;
        public override void Update(Time time) => Node.Transform.Position += Velocity * time.Delta;
        public void Set(Func<Camera2DSettings, Camera2DSettings> change) => Camera.Settings = change(Camera.Settings);
    }

    private Runner Run()
    {
        var runner = _stage.App.AddBehaviour<Runner>(_hero);
        runner.Camera = _stage.App.GetCamera2D(_eye)!;
        return runner;
    }

    private Vector2 Center => _stage.App.GetCamera2D(_eye)!.Position;

    private void Same(Vector2 expected, Vector2 actual, float tolerance = 1e-4f)
    {
        Assert.Equal(expected.X, actual.X, tolerance);
        Assert.Equal(expected.Y, actual.Y, tolerance);
    }

    [Fact]
    public void It_follows_its_target_and_leaves_the_depth_alone()
    {
        var runner = Run();
        runner.Set(settings => settings with { Offset = new(0, 1) });
        runner.Velocity = new(2, 0, 0);
        _stage.Run(1);
        Same(new(5, 2), Center);
        Assert.Equal(10, _eye.Transform.Position.Z);

        // The target's removal leaves the camera where it is, and a script can then move it.
        _stage.Scene.Root.Remove(_hero);
        _stage.Run(0.1f);
        Same(new(5, 2), Center, 0.05f);
        _eye.Transform.Position = new(-4, 0, 10);
        _stage.Run(0.1f);
        Same(new(-4, 0), Center);
    }

    [Fact]
    public void The_target_moves_freely_in_the_dead_zone_and_drags_the_camera_by_its_edge()
    {
        var runner = Run();
        runner.Set(settings => settings with { DeadZone = new(4, 2) });
        _stage.Run(0.1f);
        _hero.Transform.Position = new(4.9f, 1.9f, 0);
        _stage.Run(0.1f);
        Same(new(3, 1), Center);
        _hero.Transform.Position = new(6, -1, 0);
        _stage.Run(0.1f);
        Same(new(4, 0), Center);
    }

    [Fact]
    public void It_looks_ahead_of_a_running_target_up_to_the_limit()
    {
        var runner = Run();
        runner.Set(settings => settings with { LookAhead = new(0.5f, 0), LookAheadLimit = 2 });
        runner.Velocity = new(2, 1, 0);
        _stage.Run(1);
        Same(new(_hero.Transform.Position.X + 1, _hero.Transform.Position.Y), Center, 1e-3f);
        runner.Velocity = new(-20, 0, 0);
        _stage.Run(1);
        Same(new(_hero.Transform.Position.X - 2, _hero.Transform.Position.Y), Center, 1e-3f);
    }

    [Fact]
    public void Smoothing_does_not_depend_on_the_frame_rate_and_a_cut_skips_it()
    {
        var steps = new[] { 1, 6 }.Select(parts =>
        {
            var target = new Node("Target");
            var root = new Node("Root");
            var camera = new Node("Camera") { Components = new() { Camera2D = new() { TargetNode = target.Id.ToString(), Smoothing = 0.3f } } };
            root.Add(target);
            root.Add(camera);
            var flat = camera.Runtime.Camera2D!;
            flat.Follow(0.1f, new(100));
            target.Transform.Position = new(10, 0, 0);
            for (var part = 0; part < parts; part++) flat.Follow(0.3f / parts, new(100));
            var way = flat.Position.X;
            flat.Cut();
            flat.Follow(0.01f, new(100));
            Assert.Equal(10, flat.Position.X);
            return way;
        }).ToArray();
        Assert.InRange(steps[0], 4, 9);
        Assert.Equal(steps[0], steps[1], 1e-3f);
    }

    [Fact]
    public void The_view_stays_in_the_level_and_centres_on_a_smaller_one()
    {
        // Half the view is 10 by 5.
        var runner = Run();
        runner.Set(settings => settings with { Confine = true, BoundsMin = new(-20, -2), BoundsMax = new(20, 2) });
        _hero.Transform.Position = new(100, 100, 0);
        _stage.Run(0.1f);
        Same(new(10, 0), Center);
        _hero.Transform.Position = new(-100, 0, 0);
        _stage.Run(0.1f);
        Same(new(-10, 0), Center);
    }

    [Fact]
    public void Pixel_perfect_picks_a_whole_scale_and_puts_every_art_pixel_on_screen_pixels()
    {
        var runner = Run();
        runner.Set(settings => settings with { PixelPerfect = true, ReferenceWidth = 320, ReferenceHeight = 180, PixelsPerUnit = 16 });
        var camera = _stage.App.GetCamera(_eye)!;
        foreach (var (width, height, scale) in new[] { (1600, 800, 4), (1281, 721, 4), (640, 360, 2), (200, 100, 1) })
        {
            _stage.App.Window.Resolution = new(width, height);
            _hero.Transform.Position = new(3.018f, 1.293f, 0);
            _stage.Run(ForceStage.Frame);
            Assert.Equal(scale, runner.Camera.PixelScale);
            Assert.Equal(height / (2f * scale * 16), camera.OrthographicSize, 1e-5f);
            var screen = new Vector2(width, height);
            var at = camera.WorldToScreenPoint(new(1, 1, 0), screen).Position;
            Same(new(MathF.Round(at.X), MathF.Round(at.Y)), at, 2e-2f);
            var next = camera.WorldToScreenPoint(new(1 + 1f / 16, 1, 0), screen).Position;
            Assert.Equal(scale, next.X - at.X, 1e-2f);
            // The way back meets the same point.
            Same(new(1, 1), new(camera.ScreenToWorldPoint(at, 10, screen).X, camera.ScreenToWorldPoint(at, 10, screen).Y), 1e-3f);
        }
        // The camera keeps its smooth position, and its own size comes back.
        Same(new(3.018f, 1.293f), Center);
        runner.Set(settings => settings with { PixelPerfect = false });
        _stage.Run(ForceStage.Frame);
        Assert.Equal((5f, 0), (camera.OrthographicSize, runner.Camera.PixelScale));
    }

    [Theory]
    [InlineData(1600, 900)]
    [InlineData(1367, 771)]
    [InlineData(1921, 1081)]
    public void The_enlarged_picture_covers_the_screen_and_shares_its_centre(int width, int height)
    {
        var runner = Run();
        runner.Set(settings => settings with { PixelPerfect = true, Upscale = true });
        _stage.App.Window.Resolution = new(width, height);
        _stage.Run(ForceStage.Frame);
        var layout = runner.Camera.Layout!.Value;
        var (left, top) = layout.Origin(width, height);
        Assert.True(layout.Upscale && layout.Width % 2 == 0 && layout.Height % 2 == 0);
        Assert.True(left <= 0 && top <= 0 && left + layout.Width * layout.Scale >= width && top + layout.Height * layout.Scale >= height);

        var camera = _stage.App.GetCamera(_eye)!;
        var small = runner.Camera.Small(camera)!;
        var on = small.WorldToScreenPoint(new(2, 1, 0), new(layout.Width, layout.Height)).Position;
        Same(new(MathF.Round(on.X), MathF.Round(on.Y)), on, 1e-3f);
        Same(new Vector2(left, top) + on * layout.Scale, camera.WorldToScreenPoint(new(2, 1, 0), new(width, height)).Position, 0.51f);
        Assert.Same(small, runner.Camera.Small(camera));
        Assert.Equal(16, small.PixelGrid);
    }

    [Fact]
    public void A_shake_moves_the_picture_fades_and_never_the_node()
    {
        var runner = Run();
        var camera = _stage.App.GetCamera(_eye)!;
        _stage.Run(0.1f);
        runner.Camera.Shake(0.5f, 0.5f);
        var most = 0f;
        _stage.Run(0.4f, () =>
        {
            Same(new(3, 1), Center);
            most = MathF.Max(most, new Vector2(camera.Eye.X - 3, camera.Eye.Y - 1).Length());
        });
        Assert.InRange(most, 0.05f, 0.71f);
        _stage.Run(0.2f);
        Assert.Equal(camera.Position, camera.Eye);
        runner.Camera.ShakeOffset = new(0, 0.25f);
        _stage.Run(ForceStage.Frame);
        Assert.Equal(camera.Position + new Vector3(0, 0.25f, 0), camera.Eye);
        // The camera's own component gone, nothing moves the picture.
        _eye.Components = _eye.Components! with { Camera2D = null };
        Assert.Null(_stage.App.GetCamera2D(_eye));
        Assert.Equal(camera.Position, camera.Eye);
    }

    /// <summary>One rule for the main camera: a live virtual camera has it, and the Camera 2D takes it back smoothly.</summary>
    [Fact]
    public void A_virtual_camera_takes_over_and_the_2D_camera_moves_back_to_its_target()
    {
        var runner = Run();
        runner.Set(settings => settings with { Smoothing = 0.5f, PixelPerfect = true, ReferenceWidth = 400, ReferenceHeight = 200, PixelsPerUnit = 16, Confine = true, BoundsMin = new(-20, -20), BoundsMax = new(30, 20) });
        _stage.App.Cameras.Settings = new() { BlendSeconds = 0 };
        _stage.Run(0.1f);
        Same(new(3, 1), Center);

        // Outside the level's bounds, and between two pixels of the art.
        var shot = _stage.Scene.CreateVirtualCamera("Vista", new(60.03f, 5, 10), new() { Priority = 1, Projection = ProjectionMode.Orthographic, OrthographicSize = 8 });
        _stage.Run(1, () => Same(new(60.03f, 5), Center));
        var camera = _stage.App.GetCamera(_eye)!;
        Assert.Equal(60, camera.Eye.X, 1e-4f);
        Assert.Equal(4, runner.Camera.PixelScale);

        // Both shakes reach the picture and leave the node.
        runner.Camera.ShakeOffset = new(0, 1);
        _stage.Run(ForceStage.Frame);
        Same(new(60.03f, 5), Center);
        Assert.Equal(6, camera.Eye.Y, 1e-4f);
        runner.Camera.ShakeOffset = default;
        _stage.App.Shake(1);
        _stage.Run(3 * ForceStage.Frame);
        Assert.NotEqual(new Vector2(60.03f, 5), Center);
        _stage.Run(1);
        Same(new(60.03f, 5), Center);

        runner.Set(settings => settings with { Confine = false });
        _stage.App.GetVirtualCamera(shot)!.Enabled = false;
        var before = 60.03f;
        _stage.Run(0.25f, () =>
        {
            Assert.InRange(Center.X, 3, before);
            Assert.True(before - Center.X < 4, $"The camera jumped from {before} to {Center.X}.");
            before = Center.X;
        });
        _stage.Run(3);
        Same(new(3, 1), Center, 0.05f);
    }

    [Fact]
    public void Parallax_layers_move_by_their_share_of_the_camera_and_stay_on_the_pixel_grid()
    {
        var runner = Run();
        runner.Set(settings => settings with { PixelPerfect = true, Smoothing = 0 });
        Vector4 Drawn(Vector2 parallax, Vector3 at)
        {
            var node = _stage.Scene.CreateSprite("Layer", at, new() { PixelsPerUnit = 16, Parallax = parallax, Pivot = Vector2.Zero });
            var items = new List<SpriteItem>();
            _stage.Scene.CollectSprites(items);
            var camera = _stage.App.GetCamera(_eye)!;
            var batcher = new SpriteBatcher();
            batcher.Prepare(camera, WebSceneRendering.ViewProjection(camera, 2), items.ToArray(), uint.MaxValue, SpriteSortMode.Depth);
            _stage.Scene.Root.Remove(node);
            return batcher.InstanceCount == 0 ? default : batcher.Instances[0].Origin;
        }
        _hero.Transform.Position = new(8, 4, 0);
        _stage.Run(ForceStage.Frame);
        Same(new(1, 0), Drawn(Vector2.One, new(1, 0, 0)).AsVector2());
        Same(new(9, 4), Drawn(Vector2.Zero, new(1, 0, 0)).AsVector2());
        Same(new(5, 0), Drawn(new(0.5f, 1), new(1, 0, 0)).AsVector2());
        // Culling follows the layer, not its node.
        Assert.NotEqual(default, Drawn(Vector2.Zero, new(-9, -4, 0)));
        // 0.03 of a unit is less than half a pixel.
        Same(new(9, 4), Drawn(Vector2.Zero, new(1.03f, -0.03f, 0)).AsVector2());
    }

    [Fact]
    public void Copies_follow_the_copied_target_and_the_scene_file_keeps_the_settings()
    {
        var root = new Node("Player");
        var body = root.Add(new Node("Body"));
        root.Add(new Node("Camera") { Components = new() { Camera2D = new() { TargetNode = body.Id.ToString(), Confine = true, DeadZone = new(1, 2) } } });
        var copy = new NodeCopy(root).Root;
        Assert.Equal(copy.Children[0].Id.ToString(), copy.Children[1].Components!.Camera2D!.TargetNode);

        var scene = new Scene();
        scene.Root.Add(root);
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(root.Children[1].Components!.Camera2D, loaded.Root.Children[0].Children[1].Components!.Camera2D);

        Assert.Throws<ArgumentException>(() => new Camera2DSettings { ReferenceWidth = 0 }.Validate());
        Assert.Throws<ArgumentException>(() => new Camera2DSettings { TargetNode = "hero" }.Validate());
        Assert.Throws<ArgumentException>(() => new Camera2DSettings { BoundsMin = new(5, 0), BoundsMax = new(-5, 0) }.Validate());
    }
}
