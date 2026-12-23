using System.Numerics;
using Vultured.Animation;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Runs a scene through the desktop's runtime without a window, as Play does.</summary>
internal sealed class ForceStage : IDisposable
{
    public const float Frame = 1f / 60;
    private readonly ScriptAssembly _scripts = new(Type.EmptyTypes);
    private readonly Time _time = new();
    private readonly SaveGames _games;
    /// <summary>A folder of its own, so no test starts with the settings of another. It exists once something is saved.</summary>
    private readonly string _saves = Path.Combine(Path.GetTempPath(), $"vultured-stage-{Guid.NewGuid():N}");
    private SceneRuntime? _runtime;

    public ForceStage() => _games = new(new FileSaveStorage(_saves));

    public Scene Scene { get; } = new();
    public AppServices App => Runtime.App;
    private SceneRuntime Runtime => _runtime ??= new SceneRuntime(null!, Scene, null,
        new() { Saves = new(_games) },
        isolatedWidgets: true, sharedScripts: _scripts);

    public Node Add(string name, NodeComponents components, Vector3 position = default)
    {
        var node = new Node(name) { Components = components };
        node.Transform.Position = position;
        return _runtime is null ? Scene.Root.Add(node) : App.Spawn(node);
    }

    public Node Floor(float top = 0) =>
        Add("Floor", new() { Body = new() { BoxSize = new(40, 1, 40), Offset = new(0, -0.5f, 0) } }, new(0, top, 0));

    public Node Crate(Vector3 position, float mass = 10, float gravityScale = 1, int layer = 0) => Add("Crate", new()
    {
        Body = new() { Motion = BodyMotion.Dynamic, BoxSize = Vector3.One, Mass = mass, GravityScale = gravityScale, Layer = layer },
    }, position);

    public PhysicsBody Body(Node node) => App.GetBody(node)!;

    public void Run(float seconds, Action? each = null)
    {
        for (var frame = 0; frame < MathF.Round(seconds / Frame); frame++)
        {
            _time.Advance(Frame);
            Runtime.Update(_time);
            Scene.UpdateEmitters(Frame);
            each?.Invoke();
        }
    }

    public void Dispose()
    {
        _runtime?.Dispose();
        _scripts.Unload();
        _games.Close();
        if (Directory.Exists(_saves)) Directory.Delete(_saves, recursive: true);
    }
}

/// <summary>Force zones, conveyors and explosions on bodies, characters and particles, changed from scripts.</summary>
[Collection("Physics")]
public sealed class ForceZoneTests
{
    private static readonly Keyframe[] Fading =
        [new(0, 1, Interpolation: KeyInterpolation.Linear), new(1, 0, Interpolation: KeyInterpolation.Linear)];

    /// <summary>The example script: a fan that makes its zone, turns round, and packs it away.</summary>
    private sealed class Fan : Behaviour
    {
        public ForceZone? Zone;

        public override void Start()
        {
            Node.Components = new() { ForceZone = new() { Size = new(8), Direction = Vector3.UnitX, Strength = 6 } };
            Zone = App.GetForceZone(Node);
        }

        public void Reverse() => Zone!.Settings = Zone.Settings with { Direction = -Zone.Settings.Direction };
        public void PackAway() => Node.Components = Node.Components! with { ForceZone = null };
    }

    [PhysXFact]
    public void A_script_blows_a_body_one_way_then_the_other_and_stops()
    {
        using var stage = new ForceStage();
        var crate = stage.Crate(Vector3.Zero, gravityScale: 0);
        var body = stage.Body(crate);
        var fan = stage.App.AddBehaviour<Fan>(stage.Scene.Root.Add(new Node("Fan")));
        stage.Run(0.5f);
        Assert.InRange(body.LinearVelocity.X, 2.8f, 3.1f);
        Assert.InRange(crate.Transform.Position.X, 0.6f, 0.9f);

        fan.Reverse();
        stage.Run(0.5f);
        Assert.InRange(body.LinearVelocity.X, -0.2f, 0.2f);

        fan.PackAway();
        Assert.Null(stage.App.GetForceZone(fan.Node));
        var speed = body.LinearVelocity.X;
        stage.Run(0.5f);
        Assert.Equal(speed, body.LinearVelocity.X, 1e-3f);
    }

    [PhysXFact]
    public void Wind_stops_at_its_top_speed_and_skips_other_layers_and_hidden_zones()
    {
        using var stage = new ForceStage();
        var zone = stage.Add("Wind", new()
        {
            ForceZone = new() { Size = new(100), Direction = Vector3.UnitX, Strength = 20, MaxSpeed = 3, LayerMask = 1u << 2 },
        });
        var blown = stage.Body(stage.Crate(new(0, 0, 5), gravityScale: 0, layer: 2));
        var spared = stage.Body(stage.Crate(new(0, 0, -5), gravityScale: 0));
        stage.Run(1);
        Assert.Equal(3, blown.LinearVelocity.X, 0.01f);
        Assert.Equal(0, spared.LinearVelocity.X, 1e-4f);

        zone.Visible = false;
        blown.LinearVelocity = Vector3.Zero;
        stage.Run(0.5f);
        Assert.Equal(0, blown.LinearVelocity.X, 1e-4f);
    }

    [Theory]
    [InlineData(ForceZoneShape.Box, 1.9f, true)]
    [InlineData(ForceZoneShape.Box, 2.1f, false)]
    [InlineData(ForceZoneShape.Sphere, 0.9f, true)]
    [InlineData(ForceZoneShape.Sphere, 1.1f, false)]
    [InlineData(ForceZoneShape.Capsule, 0.9f, true)]
    [InlineData(ForceZoneShape.Capsule, 1.1f, false)]
    public void Shapes_follow_the_node_and_the_falloff_fades_to_the_edge(ForceZoneShape shape, float distance, bool inside)
    {
        // Turned a quarter and doubled along Z, which is then the world's X.
        var node = new Node("Zone") { Components = new() { ForceZone = new() { Shape = shape, Size = new(2), Radius = 0.5f, Height = 4, Falloff = Fading } } };
        node.Transform.Position = new(10, 0, 0);
        node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        node.Transform.Scale = new(1, 1, 2);
        var zone = node.Runtime.ForceZone!;
        Assert.Equal(1, zone.WeightAt(node.Transform.Position), 1e-4f);
        var weight = zone.WeightAt(new(10 + distance, 0, 0));
        var edge = shape == ForceZoneShape.Box ? 2 : 1;
        Assert.Equal(inside ? 1 - distance / edge : 0, weight, 1e-3f);
        if (shape == ForceZoneShape.Capsule) Assert.Equal(1, zone.WeightAt(new(10, 1.4f, 0)), 1e-4f);
    }

    [PhysXFact]
    public void A_radial_zone_repels_and_with_a_negative_strength_attracts()
    {
        using var stage = new ForceStage();
        var node = stage.Add("Magnet", new() { ForceZone = new() { Shape = ForceZoneShape.Sphere, Radius = 5, Mode = ForceZoneMode.Radial, Strength = -4, Falloff = Fading } });
        var near = stage.Body(stage.Crate(new(1, 0, 0), gravityScale: 0));
        var far = stage.Body(stage.Crate(new(0, 0, -4), gravityScale: 0));
        stage.Run(0.1f);
        Assert.InRange(near.LinearVelocity.X, -0.4f, -0.28f);
        Assert.InRange(far.LinearVelocity.Z, 0.05f, 0.11f);

        var zone = stage.App.GetForceZone(node)!;
        zone.Settings = zone.Settings with { Strength = 40 };
        stage.Run(0.2f);
        Assert.True(near.LinearVelocity.X > 2 && far.LinearVelocity.Z < -0.5f);
    }

    [PhysXFact]
    public void Gravity_zones_replace_gravity_and_leave_weightless_bodies_alone()
    {
        using var stage = new ForceStage();
        stage.Add("Lift", new() { ForceZone = new() { Size = new(10, 200, 10), Mode = ForceZoneMode.Gravity, Direction = Vector3.UnitY, Strength = 2 } });
        var planet = stage.Add("Planet", new() { ForceZone = new() { Shape = ForceZoneShape.Sphere, Radius = 20, Mode = ForceZoneMode.GravityWell, Strength = 5 } }, new(100, 0, 0));
        var lifted = stage.Body(stage.Crate(Vector3.Zero));
        var weightless = stage.Body(stage.Crate(new(3, 0, 0), gravityScale: 0));
        var falling = stage.Body(stage.Crate(new(110, 0, 0)));
        stage.Run(0.5f);
        Assert.Equal(1, lifted.LinearVelocity.Y, 0.03f);
        Assert.Equal(0, weightless.LinearVelocity.Y, 1e-4f);
        Assert.Equal(-2.5f, falling.LinearVelocity.X, 0.08f);
        Assert.Equal(0, falling.LinearVelocity.Y, 0.02f);

        planet.Components = null;
        stage.Run(0.5f);
        Assert.InRange(falling.LinearVelocity.Y, -5.1f, -4.7f);
    }

    [PhysXFact]
    public void Drag_slows_movement_and_spin()
    {
        using var stage = new ForceStage();
        stage.Add("Mud", new() { ForceZone = new() { Size = new(100), Mode = ForceZoneMode.Drag, Strength = 2 } });
        var body = stage.Body(stage.Crate(Vector3.Zero, gravityScale: 0));
        body.LinearVelocity = new(10, 0, 0);
        body.AngularVelocity = new(0, 10, 0);
        body.AngularDamping = 0;
        stage.Run(1);
        Assert.InRange(body.LinearVelocity.X, 1.25f, 1.45f);
        Assert.InRange(body.AngularVelocity.Y, 1.25f, 1.45f);
    }

    [PhysXFact]
    public void A_body_at_rest_in_a_steady_zone_sleeps_and_wakes_when_the_zone_changes()
    {
        using var stage = new ForceStage();
        stage.Floor();
        var node = stage.Add("Breeze", new() { ForceZone = new() { Size = new(10), Direction = Vector3.UnitX, Strength = 1 } });
        var body = stage.Body(stage.Crate(new(0, 0.5f, 0)));
        stage.Run(3);
        Assert.True(body.IsSleeping, "Friction holds the crate against the breeze.");

        var zone = stage.App.GetForceZone(node)!;
        zone.Settings = zone.Settings with { Strength = 20 };
        stage.Run(0.5f);
        Assert.True(body.LinearVelocity.X > 2, $"The gust moves it: {body.LinearVelocity}");

        zone.Settings = zone.Settings with { Mode = ForceZoneMode.Gravity, Direction = Vector3.UnitY, Strength = 0 };
        body.LinearVelocity = Vector3.Zero;
        body.AngularVelocity = Vector3.Zero;
        body.SetPose(new(0, 2, 0), Quaternion.Identity);
        stage.Run(3);
        Assert.True(body.IsSleeping && body.Position.Y > 1.9f, "It floats without gravity.");
        node.Components = null;
        stage.Run(1);
        Assert.InRange(body.Position.Y, 0.4f, 0.6f);
    }

    [PhysXFact]
    public void A_conveyor_carries_crates_at_its_speed_until_a_script_reverses_it()
    {
        using var stage = new ForceStage();
        stage.Floor();
        var parcel = stage.Add("Parcel", new() { Body = new() { Motion = BodyMotion.Dynamic, BoxSize = new(0.6f), Mass = 5 } }, new(-6, 0.3f, 0));
        var body = stage.Body(parcel);
        var beside = stage.Body(stage.Crate(new(-6, 0.5f, 5)));
        stage.Run(2);
        Assert.True(body.IsSleeping);

        var belt = stage.Add("Belt", new() { ForceZone = new() { Mode = ForceZoneMode.Conveyor, Size = new(30, 0.4f, 2), Direction = Vector3.UnitX, Strength = 1.5f } });
        stage.Run(2);
        Assert.Equal(1.5f, body.LinearVelocity.X, 0.03f);
        Assert.True(Vector3.Transform(Vector3.UnitY, body.Rotation).Y > 0.999f, "The crate stays upright.");
        Assert.Equal(-6, beside.Position.X, 0.01f);

        var zone = stage.App.GetForceZone(belt)!;
        zone.Settings = zone.Settings with { Direction = -Vector3.UnitX, Strength = 0.5f };
        stage.Run(2);
        Assert.Equal(-0.5f, body.LinearVelocity.X, 0.03f);

        belt.Visible = false;
        stage.Run(1);
        Assert.Equal(0, body.LinearVelocity.X, 0.01f);

        // A body made after the first conveyor rides too.
        belt.Visible = true;
        var late = stage.App.Physics.CreateDynamic(new ColliderShape.Sphere(0.25f), new(3, 0.25f, 0));
        var kinematic = stage.App.Physics.CreateKinematic(new ColliderShape.Box(new(4, 0.2f, 1)), new(3, 0.1f, 0.8f));
        var riding = stage.App.Physics.CreateDynamic(new ColliderShape.Box(new(0.2f)), new(3, 0.3f, 0.8f));
        stage.Run(2);
        Assert.True(late.LinearVelocity.X < -0.1f, "A ball rolls against the belt and is carried slower.");
        Assert.Equal(-0.5f, riding.LinearVelocity.X, 0.05f);
        Assert.Equal(3, kinematic.Position.X, 1e-4f);
    }

    [PhysXFact]
    public void An_explosion_throws_light_bodies_further_and_respects_cover_layers_and_reach()
    {
        using var stage = new ForceStage();
        var light = stage.Body(stage.Crate(new(2, 0, 0), mass: 2, gravityScale: 0));
        var heavy = stage.Body(stage.Crate(new(-2, 0, 0), mass: 20, gravityScale: 0));
        var behindWall = stage.Body(stage.Crate(new(0, 0, 4), gravityScale: 0));
        var otherLayer = stage.Body(stage.Crate(new(0, 0, -2), gravityScale: 0, layer: 3));
        var far = stage.Body(stage.Crate(new(0, 9, 0), gravityScale: 0));
        stage.Add("Wall", new() { Body = new() { BoxSize = new(6, 6, 0.2f) } }, new(0, 0, 2));

        Assert.Equal(2, stage.App.Explode(Vector3.Zero, 6, 40, ~(1u << 3), lineOfSight: true));
        stage.Run(ForceStage.Frame);
        // The nearest faces are 1.5 m away, a quarter of the reach.
        Assert.Equal(15, light.LinearVelocity.X, 0.2f);
        Assert.Equal(-1.5f, heavy.LinearVelocity.X, 0.05f);
        Assert.Equal(Vector3.Zero, behindWall.LinearVelocity);
        Assert.Equal(Vector3.Zero, otherLayer.LinearVelocity);
        Assert.Equal(Vector3.Zero, far.LinearVelocity);

        Assert.Equal(1, stage.App.Explode(new(0, 0, 3), 1, 40));
        stage.Run(ForceStage.Frame);
        Assert.True(behindWall.LinearVelocity.Z > 1);
        Assert.Throws<ArgumentException>(() => stage.App.Explode(Vector3.Zero, 0, 1));
    }

    [PhysXFact]
    public void Characters_are_lifted_blown_carried_slowed_and_knocked_back()
    {
        using var stage = new ForceStage();
        stage.Floor();
        var node = stage.Add("Walker", new() { Character = new() { Keyboard = false } }, new(0, 0.05f, 0));
        var walker = stage.App.GetCharacter(node)!;
        var walk = Vector3.Zero;
        var zoneNode = stage.Add("Zone", new());
        void Zone(ForceZoneSettings settings) => zoneNode.Components = new() { ForceZone = settings with { Size = new(30) } };
        void Run(float seconds) => stage.Run(seconds, () => walker.Move(walk, ForceStage.Frame));
        void Back()
        {
            zoneNode.Components = null;
            walker.FootPosition = new(0, 0.05f, 0);
            Run(0.5f);
            Assert.True(walker.IsGrounded);
        }

        Back();
        Zone(new() { Direction = Vector3.UnitX, Strength = 8 });
        Run(1);
        Assert.InRange(walker.FootPosition.X, 1, 2.2f);
        Assert.True(walker.IsGrounded);

        Back();
        Zone(new() { Direction = Vector3.UnitY, Strength = 15, MaxSpeed = 3 });
        Run(1);
        Assert.False(walker.IsGrounded);
        Assert.InRange(walker.FootPosition.Y, 1.5f, 3.5f);
        Zone(new() { Direction = Vector3.UnitY, Strength = 15, MaxSpeed = 3, AffectCharacters = false });
        Run(1.5f);
        Assert.True(walker.IsGrounded);

        Back();
        Zone(new() { Mode = ForceZoneMode.Conveyor, Direction = Vector3.UnitX, Strength = 2 });
        Run(1);
        Assert.Equal(2, walker.FootPosition.X, 0.1f);

        Back();
        walk = new(4, 0, 0);
        Zone(new() { Mode = ForceZoneMode.Drag, Strength = 4 });
        Run(1);
        Assert.Equal(2, walker.FootPosition.X, 0.1f);
        walk = Vector3.Zero;

        Back();
        Assert.Equal(1, stage.App.Explode(new(-1, 0.2f, 0), 4, 700));
        Run(0.1f);
        Assert.False(walker.IsGrounded);
        Assert.InRange(walker.FootPosition.X, 0.3f, 1);
        Run(3);
        Assert.True(walker.IsGrounded);
        var rest = walker.FootPosition;
        Run(0.5f);
        Assert.Equal(rest.X, walker.FootPosition.X, 1e-3f);
    }

    [Fact]
    public void A_zone_scaled_to_nothing_works_again_when_its_size_returns()
    {
        var node = new Node("Zone") { Components = new() { ForceZone = new() { Direction = Vector3.UnitX } } };
        var zone = node.Runtime.ForceZone!;
        Assert.Equal(1, zone.WeightAt(Vector3.Zero));
        node.Transform.Scale = Vector3.Zero;
        Assert.Equal(0, zone.WeightAt(Vector3.Zero));
        zone.Settings = zone.Settings with { Direction = -Vector3.UnitZ };
        Assert.Equal(0, zone.WeightAt(Vector3.Zero));
        node.Transform.Scale = Vector3.One;
        Assert.Equal(1, zone.WeightAt(Vector3.Zero));
        Assert.Equal(-Vector3.UnitZ, zone.Direction);
    }

    [PhysXFact]
    public void A_wall_stops_the_wind_from_building_up_speed_in_a_character()
    {
        using var stage = new ForceStage();
        var wall = stage.Add("Wall", new() { Body = new() { BoxSize = new(1, 40, 40) } }, new(2, 0, 0));
        var character = stage.App.GetCharacter(stage.Add("Walker", new() { Character = new() { Keyboard = false } }))!;
        stage.Add("Weightless", new() { ForceZone = new() { Size = new(40), Mode = ForceZoneMode.Gravity, Strength = 0 } });
        // Partly along the wall, so the character still slides.
        stage.Add("Wind", new() { ForceZone = new() { Size = new(40), Direction = new(1, 0, 0.1f), Strength = 15 } });
        stage.Run(3, () => character.Move(Vector3.Zero, ForceStage.Frame));
        var held = character.FootPosition;
        Assert.InRange(held.X, 0.5f, 1.5f);
        Assert.True(held.Z > 2);
        stage.App.Destroy(wall);
        stage.Run(0.1f, () => character.Move(Vector3.Zero, ForceStage.Frame));
        Assert.InRange(character.FootPosition.X - held.X, 0.01f, 0.3f);
    }

    [Fact]
    public void In_the_browser_a_wall_stops_the_wind_too()
    {
        var scene = new Scene();
        var wall = scene.Root.Add(new Node { Components = new() { Body = new() { BoxSize = new(1, 40, 40) } } });
        wall.Transform.Position = new(2, 0, 0);
        var node = scene.Root.Add(new Node { Components = new() { Character = new() { Keyboard = false } } });
        scene.Root.Add(new Node { Components = new() { ForceZone = new() { Size = new(40), Mode = ForceZoneMode.Gravity, Strength = 0 } } });
        scene.Root.Add(new Node { Components = new() { ForceZone = new() { Size = new(40), Direction = Vector3.UnitX, Strength = 15 } } });
        var walker = new WebCharacter(node, new(() => [scene], _ => null));
        void Run(int frames)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                scene.UpdateEmitters(1f / 60);
                walker.Move(Vector3.Zero, 1f / 60);
            }
        }
        Run(180);
        var held = node.Transform.Position.X;
        Assert.InRange(held, 0.5f, 1.5f);
        scene.Root.Remove(wall);
        Run(6);
        Assert.InRange(node.Transform.Position.X - held, 0.01f, 0.5f);
    }

    [PhysXFact]
    public void A_distant_zone_costs_the_bodies_no_garbage()
    {
        using var world = new PhysicsWorld();
        for (var i = 0; i < 100; i++) world.CreateDynamic(new ColliderShape.Sphere(0.4f), new(i, 0, 0));
        var root = new Node("Root");
        var node = root.Add(new Node("Far") { Components = new() { ForceZone = new() { Mode = ForceZoneMode.Drag } } });
        node.Transform.Position = new(0, 1000, 0);
        world.Zones = new();
        world.Zones.Refresh(root);
        world.ApplyForces(null, 1f / 60);
        var before = GC.GetAllocatedBytesForCurrentThread();
        world.ApplyForces(null, 1f / 60);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1000);
    }

    [Fact]
    public void The_browsers_character_feels_the_same_zones_and_explosions()
    {
        var scene = new Scene();
        scene.Root.Add(new Node { Components = new() { Body = new() { BoxSize = new(60, 1, 60), Offset = new(0, -0.5f, 0) } } });
        var node = scene.Root.Add(new Node { Components = new() { Character = new() { Keyboard = false } } });
        var zone = scene.Root.Add(new Node { Components = new() { ForceZone = new() { Size = new(30), Direction = Vector3.UnitX, Strength = 8 } } });
        var walker = new WebCharacter(node, new(() => [scene], _ => null));
        void Run(float seconds)
        {
            for (var frame = 0; frame < seconds * 60; frame++)
            {
                walker.Move(Vector3.Zero, 1f / 60);
                scene.UpdateEmitters(1f / 60);
            }
        }

        Run(1);
        Assert.InRange(node.Transform.Position.X, 1, 2.2f);
        Assert.True(walker.Grounded);

        var x = node.Transform.Position.X;
        zone.Runtime.ForceZone!.Settings = new() { Size = new(30), Mode = ForceZoneMode.Conveyor, Direction = -Vector3.UnitX, Strength = 2 };
        Run(2);
        Assert.InRange(node.Transform.Position.X, x - 4.2f, x - 2.5f);

        zone.Runtime.ForceZone!.Settings = new() { Size = new(30), Mode = ForceZoneMode.Gravity, Direction = Vector3.UnitY, Strength = 3 };
        Run(1);
        Assert.False(walker.Grounded);
        Assert.InRange(node.Transform.Position.Y, 1.3f, 1.7f);

        zone.Components = null;
        Run(2);
        Assert.True(walker.Grounded);
        var feet = node.Transform.Position;
        Assert.False(walker.Explode(feet + new Vector3(-9, 0, 0), 4, 700, lineOfSight: false));
        Assert.True(walker.Explode(feet + new Vector3(-1, 0.2f, 0), 4, 700, lineOfSight: true));
        Run(0.1f);
        Assert.True(node.Transform.Position.X > feet.X + 0.3f && !walker.Grounded);
    }

    [Fact]
    public void Particles_drift_with_the_wind_and_lose_their_gravity_until_the_zone_goes()
    {
        var scene = new Scene();
        var emitter = new ParticleEmitter(1) { Rate = 0, SpeedMin = 0, SpeedMax = 0, LifetimeMin = 100, LifetimeMax = 100 };
        scene.Emitters.Add(emitter);
        var node = scene.Root.Add(new Node { Components = new() { ForceZone = new() { Size = new(50), Direction = Vector3.UnitX, Strength = 2 } } });
        emitter.Burst(1);
        void Run() { for (var i = 0; i < 60; i++) scene.UpdateEmitters(1f / 60); }
        Run();
        Assert.Equal(2, emitter.Particles[0].Velocity.X, 0.01f);
        Assert.Equal(-9.81f, emitter.Particles[0].Velocity.Y, 0.01f);

        node.Components = new() { ForceZone = new() { Size = new(50), Mode = ForceZoneMode.Gravity, Strength = 0 } };
        Run();
        Assert.Equal(-9.81f, emitter.Particles[0].Velocity.Y, 0.02f);

        node.Components = new() { ForceZone = new() { Size = new(50), Strength = 5, AffectParticles = false } };
        Run();
        Assert.Equal(2, emitter.Particles[0].Velocity.X, 0.02f);
        Assert.Equal(0, emitter.Particles[0].Velocity.Z, 0.02f);
    }

    [Fact]
    public void Settings_survive_the_scene_file_and_refuse_what_makes_no_zone()
    {
        var scene = new Scene();
        var settings = new ForceZoneSettings { Shape = ForceZoneShape.Capsule, Mode = ForceZoneMode.Radial, Strength = -3, MaxSpeed = 5, Falloff = Fading, LayerMask = 6, AffectParticles = false };
        scene.Root.Add(new Node("Zone") { Components = new() { ForceZone = settings } });
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null).Root.Find("Zone")!.Components!.ForceZone!;
        Assert.Equal(settings.Falloff, loaded.Falloff);
        Assert.Equal(settings, loaded with { Falloff = settings.Falloff });

        var zone = scene.Root.Find("Zone")!.Runtime.ForceZone!;
        Assert.Throws<ArgumentException>(() => zone.Settings = settings with { Radius = 0 });
        Assert.Throws<ArgumentException>(() => zone.Settings = settings with { Direction = Vector3.Zero });
        Assert.Throws<ArgumentException>(() => zone.Settings = settings with { Mode = ForceZoneMode.Drag });
        Assert.Throws<ArgumentException>(() => zone.Settings = settings with { Falloff = [new(2, 1)] });
        Assert.Same(settings, zone.Settings);
    }
}
