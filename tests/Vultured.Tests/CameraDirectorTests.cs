using System.Numerics;
using Vultured.Animation;

namespace Vultured.Tests;

/// <summary>Runs a scene with virtual cameras through the desktop's runtime without a window, as Play does.</summary>
internal sealed class CameraStage : IDisposable
{
    public const float Frame = 1f / 60;
    /// <summary>The picture of a runtime without a window.</summary>
    public static readonly Vector2 Picture = new(16, 9);
    private readonly ScriptAssembly _scripts = new(Type.EmptyTypes);
    private readonly DirectoryInfo _saves = Directory.CreateTempSubdirectory("vultured-cameras-");
    private readonly Time _time = new();
    private SceneRuntime? _runtime;

    public CameraStage(bool cameraNode = true)
    {
        if (cameraNode) Scene.Root.Add(new Node("Main camera") { Components = new() { Camera = new() { Main = true } } });
    }

    public Scene Scene { get; } = new();
    public Camera Main => Scene.MainCamera;
    public CameraDirector Director => Scene.Cameras;
    public AppServices App => Runtime.App;
    private SceneRuntime Runtime => _runtime ??= new SceneRuntime(null!, Scene, null, new() { Saves = new(new SaveGames(new FileSaveStorage(_saves.FullName))) },
        isolatedWidgets: true, sharedScripts: _scripts);

    /// <summary>A camera that stands still and looks along -Z.</summary>
    public Node Shot(string name, Vector3 position, int priority, float fieldOfView = 1) =>
        Scene.CreateVirtualCamera(name, position, new() { Priority = priority, FieldOfView = fieldOfView });

    public Node Add(string name, Vector3 position, NodeComponents? components = null)
    {
        var node = new Node(name) { Components = components };
        node.Transform.Position = position;
        return _runtime is null ? Scene.Root.Add(node) : App.Spawn(node);
    }

    public VirtualCamera Camera(Node node) => App.GetVirtualCamera(node)!;

    public void Run(int frames = 1, Action? each = null, float seconds = Frame)
    {
        for (var frame = 0; frame < frames; frame++)
        {
            _time.Advance(seconds);
            Runtime.Update(_time);
            each?.Invoke();
        }
    }

    /// <summary>Where a point of the world is in the picture, from the camera's own matrices.</summary>
    public Vector2 OnScreen(Vector3 point) => Main.WorldToViewportPoint(point, Picture).Position;

    public void Dispose()
    {
        _runtime?.Dispose();
        _scripts.Unload();
        // The settings are written in the background, which may still hold a file.
        try { _saves.Delete(true); }
        catch (IOException) { }
    }
}

/// <summary>Virtual cameras, the director's blends and camera shake, driven from scripts and checked on the main camera.</summary>
[Collection("Physics")]
public sealed class CameraDirectorTests
{
    private static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-3f) =>
        Assert.True(Vector3.Distance(expected, actual) <= tolerance, $"Expected {expected}, got {actual}.");

    /// <summary>The example script: cuts to a camera of its own and packs it away.</summary>
    private sealed class Cutaway : Behaviour
    {
        public Node? Shot;

        public override void Start()
        {
            Shot = Scene.CreateVirtualCamera("Cutaway", new(0, 9, 0), new() { Priority = 50 });
            App.Cameras.SetBlend(null, Shot, seconds: 0);
        }

        public void PackAway() => Scene.Root.Remove(Shot!);
    }

    [Fact]
    public void A_script_cuts_to_its_camera_and_blends_back_when_it_removes_it()
    {
        using var stage = new CameraStage();
        stage.Shot("Wide", new(0, 1, 0), 10);
        stage.Run();
        Near(new(0, 1, 0), stage.Main.Position);
        var script = stage.App.AddBehaviour<Cutaway>(stage.Add("Script", default));
        stage.Run(2);
        Near(new(0, 9, 0), stage.Main.Position);
        Assert.Same(script.Shot, stage.Director.Live!.Node);
        script.PackAway();
        stage.Run(30);
        Near(new(0, 5, 0), stage.Main.Position, 0.05f);
        stage.Run(31);
        Near(new(0, 1, 0), stage.Main.Position);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Raising_a_priority_blends_position_rotation_and_lens_along_the_curve(bool cameraNode)
    {
        using var stage = new CameraStage(cameraNode);
        stage.Director.Settings = new() { BlendSeconds = 1, BlendEase = EaseType.Linear };
        var a = stage.Shot("A", Vector3.Zero, 10, fieldOfView: 0.8f);
        var b = stage.Shot("B", new(8, 4, 0), 5, fieldOfView: 1.2f);
        b.Transform.Rotation = Camera.Orientation(MathF.PI / 2, 0);
        stage.Run();
        Assert.Same(a, stage.Director.Live!.Node);
        Assert.False(stage.Director.IsBlending);

        stage.Camera(b).Priority = 20;
        stage.Run(15);
        Assert.True(stage.Director.IsBlending);
        Assert.Equal(0.25f, stage.Director.BlendProgress, 1e-3f);
        Near(new(2, 1, 0), stage.Main.Position);
        Near(Camera.Orientation(MathF.PI / 8, 0) is var turned ? Vector3.Transform(-Vector3.UnitZ, turned) : default, stage.Main.Forward);
        Assert.Equal(0.9f, stage.Main.FieldOfView, 1e-3f);

        stage.Run(46);
        Assert.False(stage.Director.IsBlending);
        Near(new(8, 4, 0), stage.Main.Position);
        Near(Vector3.UnitX, stage.Main.Forward);
        Assert.Equal(1.2f, stage.Main.FieldOfView, 1e-4f);
    }

    [Fact]
    public void The_most_specific_blend_rule_counts()
    {
        var (a, b, c) = (new Node("A"), new Node("B"), new Node("C"));
        var director = new CameraDirector { Settings = new() { BlendSeconds = 9 } };
        director.SetBlend(a, null, 1);
        director.SetBlend(null, b, 2);
        director.SetBlend(a, b, 3, EaseType.Linear);
        director.SetBlend(a, b, 4, EaseType.BackOut);
        Assert.Equal(3, director.Settings.Blends.Length);
        Assert.Equal((4, EaseType.BackOut), director.Settings.Between(a, b));
        Assert.Equal(2, director.Settings.Between(c, b).Seconds);
        Assert.Equal(1, director.Settings.Between(a, c).Seconds);
        Assert.Equal(9, director.Settings.Between(null, c).Seconds);
        Assert.Throws<ArgumentException>(() => director.SetBlend(a, b, -1));
    }

    [Fact]
    public void An_interrupted_blend_goes_on_from_the_picture_shown()
    {
        using var stage = new CameraStage();
        stage.Director.Settings = new() { BlendSeconds = 1, BlendEase = EaseType.Linear };
        var a = stage.Shot("A", Vector3.Zero, 10);
        var b = stage.Shot("B", new(8, 0, 0), 5);
        var c = stage.Shot("C", new(4, 6, 0), 0);
        stage.Run();
        stage.Director.BlendTo(b);
        stage.Run(30);
        Near(new(4, 0, 0), stage.Main.Position);
        stage.Director.BlendTo(c);
        stage.Run(30);
        Near(new(4, 3, 0), stage.Main.Position);

        // Back where the first blend came from: half the way takes half the time.
        stage.Run(31);
        stage.Director.BlendTo(a);
        stage.Run(30);
        stage.Director.BlendTo(c);
        stage.Run(15);
        Near(new(3, 4.5f, 0), stage.Main.Position);
        stage.Run(16);
        Assert.False(stage.Director.IsBlending);
        Near(new(4, 6, 0), stage.Main.Position);
    }

    [Fact]
    public void BlendTo_holds_its_camera_until_Release_or_until_it_is_hidden()
    {
        using var stage = new CameraStage();
        var a = stage.Shot("A", Vector3.Zero, 10);
        var b = stage.Shot("B", new(8, 0, 0), 5);
        stage.Run();
        stage.Director.BlendTo(b, seconds: 0);
        stage.Run(3);
        Near(new(8, 0, 0), stage.Main.Position);
        stage.Director.Release(0.5f, EaseType.Linear);
        stage.Run(15);
        Near(new(4, 0, 0), stage.Main.Position);
        stage.Run(16);

        stage.Director.BlendTo(b, 0);
        stage.Run();
        b.Visible = false;
        stage.Run();
        Assert.Same(a, stage.Director.Live!.Node);
        b.Visible = true;
        stage.Run(90);
        Near(Vector3.Zero, stage.Main.Position);
        Assert.Throws<ArgumentException>(() => stage.Director.BlendTo(stage.Scene.Root));
    }

    [Fact]
    public void Scripts_own_the_main_camera_while_no_virtual_camera_is_live()
    {
        using var stage = new CameraStage();
        stage.Director.Settings = new() { BlendSeconds = 1, BlendEase = EaseType.Linear };
        var shot = stage.Camera(stage.Shot("A", new(4, 0, 0), 10));
        shot.Enabled = false;
        stage.Main.Position = new(0, 2, 0);
        stage.Run();
        Assert.Null(stage.Director.Live);
        Near(new(0, 2, 0), stage.Main.Position);
        shot.Enabled = true;
        stage.Run(30);
        Near(new(2, 1, 0), stage.Main.Position);
        shot.Enabled = false;
        stage.Run();
        stage.Main.Position = new(7, 7, 7);
        stage.Run(2);
        Near(new(7, 7, 7), stage.Main.Position);
    }

    [Fact]
    public void Follow_damping_closes_99_percent_in_its_time_and_the_offset_swings_with_the_heading()
    {
        using var stage = new CameraStage();
        var hero = stage.Add("Hero", Vector3.Zero);
        var node = stage.Scene.CreateVirtualCamera("Follow", default, new()
        {
            Body = VirtualCameraBody.Follow, FollowNode = hero.Id.ToString(), FollowOffset = new(0, 2, 5), Damping = new(1, 0, 1),
            Space = VirtualCameraSpace.TargetHeading, HeadingDamping = 0,
        });
        stage.Run();
        Near(new(0, 2, 5), stage.Main.Position);
        hero.Transform.Position = new(10, 3, 0);
        stage.Run(60);
        Near(new(9.9f, 5, 5), stage.Main.Position, 0.01f);
        hero.Transform.Rotation = Camera.Orientation(MathF.PI / 2, 0);
        stage.Camera(node).Snap();
        stage.Run();
        Near(new(5, 5, 0), stage.Main.Position);
        Near(new(5, 5, 0), node.WorldMatrix.Translation);
    }

    [Theory]
    [InlineData(ProjectionMode.Perspective)]
    [InlineData(ProjectionMode.Orthographic)]
    public void The_dead_zone_ignores_and_the_soft_zone_holds_the_target(ProjectionMode projection)
    {
        using var stage = new CameraStage();
        var subject = stage.Add("Subject", new(0, 0, -10));
        stage.Scene.CreateVirtualCamera("Watch", default, new()
        {
            Projection = projection, LookAtNode = subject.Id.ToString(), ScreenPosition = new(0.4f, 0.6f), DeadZone = new(0.2f, 0.2f), SoftZone = new(0.5f, 0.6f), AimDamping = 0.5f,
        });
        stage.Run();
        var seen = stage.OnScreen(subject.Transform.Position);
        Assert.Equal(0.4f, seen.X, 1e-3f);
        Assert.Equal(0.6f, seen.Y, 1e-3f);

        var steady = stage.Main.Forward;
        subject.Transform.Position = new(0.5f, 0, -10);
        stage.Run(10);
        Near(steady, stage.Main.Forward, 1e-5f);

        // One frame puts it back on the edge of the soft zone, and time on the edge of the dead zone.
        subject.Transform.Position = new(9, 0, -10);
        stage.Run();
        Assert.Equal(0.65f, stage.OnScreen(subject.Transform.Position).X, 2e-3f);
        stage.Run(120);
        Assert.Equal(0.5f, stage.OnScreen(subject.Transform.Position).X, 2e-3f);

        // Behind the camera it turns round the short way.
        subject.Transform.Position = new(3, 0, 10);
        stage.Run(120);
        Assert.InRange(stage.OnScreen(subject.Transform.Position).X, 0.29f, 0.51f);
        Assert.True(stage.Main.Forward.Z > 0);
    }

    [Fact]
    public void A_first_person_camera_sits_in_the_head_and_turns_by_yaw_and_pitch()
    {
        using var stage = new CameraStage();
        var hero = stage.Add("Hero", new(1, 0, 2));
        var camera = stage.Camera(stage.Scene.CreateVirtualCamera("Eyes", default,
            new() { Body = VirtualCameraBody.FirstPerson, FollowNode = hero.Id.ToString(), FollowOffset = new(0, 1.7f, -0.1f), Pitch = 0 }));
        camera.Orbit(MathF.PI / 2, 5, maxPitch: 0.5f);
        stage.Run();
        Near(new(1.1f, 1.7f, 2), stage.Main.Position);
        Near(new(MathF.Cos(0.5f), MathF.Sin(0.5f), 0), stage.Main.Forward);
    }

    [PhysXFact]
    public void A_third_person_camera_stops_at_a_wall_and_backs_away_again()
    {
        using var stage = new CameraStage();
        stage.Director.Settings = new() { BlendSeconds = 0 };
        var hero = stage.Add("Hero", Vector3.Zero, new() { Body = new() { Motion = BodyMotion.Kinematic, BoxSize = new(1, 3, 1) } });
        stage.Add("Wall", new(0, 1, 2), new() { Body = new() { BoxSize = new(6, 6, 0.2f) } });
        stage.Run();
        var camera = stage.Camera(stage.Scene.CreateVirtualCamera("Orbit", default, new()
        {
            Body = VirtualCameraBody.ThirdPerson, FollowNode = hero.Id.ToString(), FollowOffset = new(0, 1, 0), Pitch = 0, Shoulder = 0, Distance = 4,
            CollisionRadius = 0.2f, CollisionReturn = 0.5f, Damping = default,
        }));
        stage.Run();
        // The wall's face at 1.9, less the sphere and 2 cm. The hero's own box does not count.
        Near(new(0, 1, 1.68f), stage.Main.Position, 0.01f);

        // Without the wall's layer in the mask the camera backs away smoothly; with it, it stops again at once.
        var settings = camera.Settings;
        camera.Settings = settings with { CollisionLayers = 1u << 5 };
        stage.Run();
        Assert.InRange(stage.Main.Position.Z, 1.7f, 2.5f);
        stage.Run(40);
        Near(new(0, 1, 4), stage.Main.Position, 0.02f);
        camera.Settings = settings;
        stage.Run();
        Near(new(0, 1, 1.68f), stage.Main.Position, 0.01f);
    }

    /// <summary>The limbs of a ragdoll carry no node for the scripts' callbacks, only an owner.</summary>
    [PhysXFact]
    public void A_third_person_camera_looks_past_the_limbs_of_its_target()
    {
        using var stage = new CameraStage();
        stage.Director.Settings = new() { BlendSeconds = 0 };
        var hero = stage.Add("Hero", Vector3.Zero);
        stage.Run();
        var limb = stage.App.Physics.CreateKinematic(new Physics.ColliderShape.Box(new(0.5f, 0.5f, 0.1f)), new(0, 1, 1), Quaternion.Identity);
        stage.Scene.CreateVirtualCamera("Orbit", default, new()
        {
            Body = VirtualCameraBody.ThirdPerson, FollowNode = hero.Id.ToString(), FollowOffset = new(0, 1, 0), Pitch = 0, Shoulder = 0, Distance = 4,
            CollisionRadius = 0.2f, CollisionReturn = 0, Damping = default,
        });
        stage.Run(2);
        Assert.InRange(stage.Main.Position.Z, 0.5f, 0.95f);

        limb.Owner = hero;
        stage.Run(30);
        Near(new(0, 1, 4), stage.Main.Position, 0.02f);
        Assert.Null(limb.Tag);
    }

    [Fact]
    public void The_browsers_rays_stop_a_third_person_camera_too()
    {
        var scene = new Scene();
        var hero = scene.Root.Add(new Node("Hero") { Components = new() { Body = new() { BoxSize = new(1, 3, 1) } } });
        var wall = scene.Root.Add(new Node("Wall") { Components = new() { Body = new() { BoxSize = new(6, 6, 0.2f), Layer = 3 } } });
        wall.Transform.Position = new(0, 0, 2);
        var physics = new WebPhysics(() => [scene]);
        Assert.Equal(1.7f, physics.CameraRoom(new(0, 1, 0), Vector3.UnitZ, 4, 0.2f, uint.MaxValue, hero), 1e-3f);
        Assert.Equal(4, physics.CameraRoom(new(0, 1, 0), Vector3.UnitZ, 4, 0.2f, 1u << 2, hero), 1e-3f);
        // Past the wall's side: the middle ray misses it and the sphere does not.
        Assert.Equal(1.9f, physics.CameraRoom(new(3.1f, 1, 0), Vector3.UnitZ, 4, 0.2f, uint.MaxValue, hero), 1e-3f);
    }

    [Fact]
    public void A_dolly_rides_between_its_points_along_a_path_and_beside_its_target()
    {
        using var stage = new CameraStage();
        var node = stage.Scene.CreateVirtualCamera("Dolly", default,
            new() { Body = VirtualCameraBody.Dolly, DollyStart = new(0, 1, 0), DollyEnd = new(10, 1, 0), DollyPosition = 0.5f, Damping = default });
        var camera = stage.Camera(node);
        stage.Run();
        Near(new(5, 1, 0), stage.Main.Position);
        camera.Settings = camera.Settings with { DollySpeed = 2 };
        stage.Run(60);
        Near(new(7, 1, 0), stage.Main.Position, 0.01f);
        Assert.Equal(0.7f, camera.DollyPosition, 1e-3f);

        var hero = stage.Add("Hero", new(3, 0, 8));
        camera.Follow = hero;
        camera.Settings = camera.Settings with { DollySpeed = 0, DollyToTarget = true };
        stage.Run();
        Near(new(3, 1, 0), stage.Main.Position, 0.01f);

        var path = stage.Add("Path", new(0, 0, 100), new()
        {
            Path = new() { Type = Splines.SplineType.Linear, Points = [new(Vector3.Zero), new(new(0, 4, 0))] },
        });
        camera.Settings = camera.Settings with { PathNode = path.Id.ToString(), DollyToTarget = false, DollyPosition = 0.25f };
        stage.Run();
        Near(new(0, 1, 100), stage.Main.Position, 0.01f);
    }

    [Fact]
    public void Shakes_fade_with_distance_and_time_and_leave_the_camera_where_it_was()
    {
        using var stage = new CameraStage();
        stage.Shot("A", Vector3.Zero, 10);
        stage.Run();
        stage.App.Shake(new(6, 0, 0), strength: 1, radius: 10, seconds: 1);
        stage.Run();
        Assert.Equal(0.4f, stage.Director.Trauma, 1e-3f);
        var (moved, turned) = (0f, 0f);
        stage.Run(30, () =>
        {
            moved = MathF.Max(moved, stage.Main.Position.Length());
            turned = MathF.Max(turned, Vector3.Distance(stage.Main.Forward, -Vector3.UnitZ));
        });
        Assert.Equal(0.2f, stage.Director.Trauma, 1e-3f);
        Assert.InRange(moved, 0.002f, 0.25f * 0.16f * 1.5f);
        Assert.InRange(turned, 0.0005f, 0.07f * 0.16f * 1.5f);
        stage.Run(31);
        Assert.Equal(0, stage.Director.Trauma);
        Assert.Equal(Vector3.Zero, stage.Main.Position);
    }

    private sealed class Slider : Behaviour
    {
        public override void Update(Time time) => Scene.MainCamera.Position += Vector3.UnitX * 0.1f;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_shake_never_drifts_a_camera_a_script_moves(bool cameraNode)
    {
        using var stage = new CameraStage(cameraNode);
        stage.Main.Position = Vector3.Zero;
        stage.App.AddBehaviour<Slider>(stage.Add("Script", default));
        stage.App.Shake(1, 0.5f);
        var moved = 0f;
        stage.Run(40, () => moved = MathF.Max(moved, MathF.Abs(stage.Main.Position.Y)));
        Assert.InRange(moved, 0.01f, 0.25f);
        Near(new(4, 0, 0), stage.Main.Position);
    }

    [Fact]
    public void The_player_turns_shake_off_and_a_camera_can_ignore_it()
    {
        using var stage = new CameraStage();
        var camera = stage.Camera(stage.Shot("A", Vector3.Zero, 10));
        Assert.Equal(1, stage.App.ShakeScale);
        float Shaken()
        {
            var shake = stage.App.Shake(1, 1);
            var most = 0f;
            stage.Run(20, () => most = MathF.Max(most, stage.Main.Position.Length()));
            shake.Stop();
            stage.Run();
            return most;
        }
        var full = Shaken();
        Assert.True(full > 0.05f);
        stage.App.ShakeScale = 0;
        Assert.Equal(0, Shaken());
        Assert.Equal(0, stage.App.ShakeScale);
        Assert.True(stage.App.Settings.Has("vultured.camera"));
        stage.App.ShakeScale = 5;
        Assert.Equal(1, stage.App.ShakeScale);
        camera.Settings = camera.Settings with { ShakeGain = 0 };
        Assert.Equal(0, Shaken());
    }

    [Fact]
    public void A_shake_source_goes_off_from_script_and_each_time_it_appears()
    {
        using var stage = new CameraStage();
        stage.Shot("A", Vector3.Zero, 10);
        var node = stage.Add("Bomb", new(0, 0, 14), new() { CameraShakeSource = new() { Strength = 0.8f, InnerRadius = 4, Radius = 24, Seconds = 0.1f, OnAppear = true } });
        stage.Run();
        Assert.Equal(0.4f, stage.Director.Trauma, 1e-3f);
        stage.Run(10);
        Assert.Equal(0, stage.Director.Trauma);
        node.Visible = false;
        stage.Run();
        node.Visible = true;
        stage.Run();
        Assert.Equal(0.4f, stage.Director.Trauma, 1e-3f);
        stage.Run(10);
        stage.App.GetShakeSource(node)!.Emit(0.5f);
        stage.Run();
        Assert.Equal(0.2f, stage.Director.Trauma, 1e-3f);
    }

    [Fact]
    public void The_scene_file_and_copies_keep_cameras_and_their_references()
    {
        var scene = new Scene();
        var rig = scene.Root.Add(new Node("Rig"));
        var hero = rig.Add(new Node("Hero"));
        var shot = rig.Add(new Node("Shot")
        {
            Components = new()
            {
                VirtualCamera = new() { Priority = 7, Body = VirtualCameraBody.ThirdPerson, FollowNode = hero.Id.ToString(), LookAtNode = hero.Id.ToString(), CollisionLayers = 5 },
                CameraShakeSource = new() { Strength = 0.3f, OnAppear = true },
            },
        });
        scene.Cameras.SetBlend(null, shot, 0.25f, EaseType.QuadOut);
        scene.Cameras.Settings = scene.Cameras.Settings with { ShakeAngle = 0.2f };

        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        var read = Scene.AuthoredNodes(loaded.Root).Single(node => node.Name == "Shot").Components!;
        Assert.Equal(shot.Components!.VirtualCamera, read.VirtualCamera);
        Assert.Equal(shot.Components.CameraShakeSource, read.CameraShakeSource);
        Assert.Equal(0.2f, loaded.Cameras.Settings.ShakeAngle);
        Assert.Equal(scene.Cameras.Settings.Blends, loaded.Cameras.Settings.Blends);
        loaded.Clear();
        Assert.Empty(loaded.Cameras.Settings.Blends);

        var copy = new NodeCopy(rig).Root;
        var settings = copy.Children.Single(node => node.Name == "Shot").Components!.VirtualCamera!;
        Assert.Equal(copy.Children.Single(node => node.Name == "Hero").Id.ToString(), settings.FollowNode);
        Assert.Equal(settings.FollowNode, settings.LookAtNode);
    }

    [Fact]
    public void Bad_settings_say_what_is_wrong_and_leave_the_camera_out()
    {
        using var stage = new CameraStage();
        var node = stage.Shot("A", Vector3.Zero, 10);
        Assert.Contains("dead zone", Assert.Throws<ArgumentException>(() => stage.Camera(node).Settings = new() { DeadZone = new(1) }).Message);
        Assert.Throws<ArgumentException>(() => stage.Camera(node).Settings = new() { FollowNode = "nobody" });
        Assert.Throws<ArgumentOutOfRangeException>(() => stage.App.Shake(float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => stage.App.Shake(Vector3.One, 1, float.PositiveInfinity));
        node.Components = node.Components! with { VirtualCamera = new() { FieldOfView = 0 } };
        stage.Run();
        Assert.Null(stage.Director.Live);
    }
}
