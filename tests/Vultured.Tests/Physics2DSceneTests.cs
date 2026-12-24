using System.Numerics;
using Vultured.Physics;
using Vultured.Physics2D;

namespace Vultured.Tests;

/// <summary>The 2D components in a running scene: scripts that make, change and remove them, callbacks, tilemaps and characters.</summary>
[Collection("Physics")]
public sealed class Physics2DSceneTests : IDisposable
{
    private const int Ground = 1, Platform = 2, SlopeUp = 3, Half = 4, SlopeDown = 5;

    private static readonly Tileset Tiles = new()
    {
        Tiles =
        [
            new() { Id = Ground, Region = "0", Collision = TileCollision.Full },
            new() { Id = Platform, Region = "1", OneWay = true, Collision = TileCollision.Polygon, Polygon = [new(0, 0.8f), new(1, 0.8f), new(1, 1), new(0, 1)] },
            new() { Id = SlopeUp, Region = "2", Collision = TileCollision.Polygon, Polygon = [new(0, 0), new(1, 0), new(1, 1)] },
            new() { Id = Half, Region = "3", Collision = TileCollision.Polygon, Polygon = [new(0, 0), new(1, 0), new(1, 0.5f), new(0, 0.5f)] },
            new() { Id = SlopeDown, Region = "4", Collision = TileCollision.Polygon, Polygon = [new(0, 0), new(1, 0), new(0, 1)] },
        ],
    };

    private readonly ForceStage _stage = new();

    public void Dispose() => _stage.Dispose();

    /// <summary>The example of a listener: it notes what it is told.</summary>
    private sealed class Recorder : Behaviour
    {
        public List<(string Kind, Node? Other)> Calls { get; } = [];
        public Collision? Last { get; private set; }

        public override void OnCollisionEnter(Collision collision)
        {
            Calls.Add(("enter", collision.Other));
            Last = collision;
        }
        public override void OnCollisionStay(Collision collision) => Calls.Add(("stay", collision.Other));
        public override void OnCollisionExit(Collision collision) => Calls.Add(("exit", collision.Other));
        public override void OnTriggerEnter(Node other) => Calls.Add(("trigger enter", other));
        public override void OnTriggerExit(Node other) => Calls.Add(("trigger exit", other));
        public int Count(string kind) => Calls.Count(call => call.Kind == kind);
    }

    private static RigidBody2DSettings Box(float width, float height, BodyMotion motion = BodyMotion.Dynamic) =>
        new() { Motion = motion, Colliders = [new() { Size = new(width, height) }] };

    private Node Add(string name, RigidBody2DSettings body, float x = 0, float y = 0) => _stage.Add(name, new() { RigidBody2D = body }, new(x, y, 0));
    private Node Floor() => Add("Floor", Box(60, 1, BodyMotion.Static), 0, -0.5f);

    private Node Map(Vector3 position, params (TileCell From, TileCell To, int Tile)[] fills)
    {
        var node = new Node("Map")
        {
            Components = new() { Tilemap = new() { Layers = [new() { Tiles = fills.Aggregate(TileGrid.Empty, (grid, fill) => grid.WithRectangle(fill.From, fill.To, fill.Tile)) }] } },
        };
        node.Transform.Position = position;
        node.Runtime.Tilemap!.Tileset = Tiles;
        return _stage.Scene.Root.Add(node);
    }

    [Fact]
    public void A_scene_without_2D_components_makes_no_world()
    {
        _stage.Add("Empty", new());
        Map(default, (new(0, 0), new(3, 0), Ground));
        _stage.Run(0.1f);
        Assert.Equal(0, _stage.App.Scene2D.Tracked);
    }

    [Fact]
    public void A_script_makes_changes_and_removes_a_body()
    {
        Floor();
        var crate = _stage.Scene.CreateBody2D("Crate", new(0, 3, 7), Box(1, 1), angle: 0.1f);
        var body = _stage.App.GetBody2D(crate)!;
        Assert.Equal((new Vector2(0, 3), BodyMotion.Dynamic), (body.Position, body.Motion));
        _stage.Run(3);
        Assert.Equal(0.5f, crate.Transform.Position.Y, 0.02f);
        Assert.Equal(7, crate.Transform.Position.Z);
        Assert.False(body.IsAwake);

        // Gravity is the scene's, and a change reaches what sleeps.
        _stage.Scene.Gravity2D = new(0, 5);
        _stage.Run(0.5f);
        Assert.True(crate.Transform.Position.Y > 0.9f);
        _stage.Scene.Gravity2D = new(0, -9.81f);

        // Another component value changes the running body.
        crate.Components = crate.Components! with { RigidBody2D = Box(2, 2) with { Mass = 4, FixedRotation = true } };
        _stage.Run(3);
        Assert.Same(body, _stage.App.GetBody2D(crate));
        Assert.Equal((4f, 1f), (body.Mass, MathF.Round(crate.Transform.Position.Y, 1)));

        // A script that moves the node moves the body.
        crate.Transform.Position = new(5, 6, 7);
        _stage.Run(0.1f);
        Assert.InRange(body.Position.X, 4.99f, 5.01f);
        Assert.True(body.Position.Y > 5.5f);

        crate.Components = null;
        Assert.Null(_stage.App.GetBody2D(crate));
        _stage.Run(0.1f);
        Assert.True(body.IsDestroyed);
        Assert.Single(_stage.App.Physics2D.Bodies);
    }

    [Fact]
    public void A_turned_scaled_and_mirrored_node_has_its_own_shape()
    {
        var node = _stage.Add("Ramp", new()
        {
            RigidBody2D = new()
            {
                Motion = BodyMotion.Static,
                Colliders = [new() { Shape = Collider2DShape.Polygon, Points = [new(0, 0), new(1, 0), new(1, 1)] }],
            },
        });
        node.Transform.Scale = new(-4, 2, 1);
        Assert.True(Ray(-3.9f, out var hit));
        Assert.Equal(2 * 3.9f / 4, hit.Point.Y, 0.01f);
        Assert.False(Ray(1, out _));

        // Turned over about the upright axis it is the same ramp.
        (node.Transform.Scale, node.Transform.Rotation) = (new(4, 2, 1), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI));
        _stage.Run(0.1f);
        Assert.True(Ray(-3.9f, out hit));
        Assert.Equal(2 * 3.9f / 4, hit.Point.Y, 0.01f);
        Assert.Same(node, hit.Node);

        bool Ray(float x, out RaycastHit2D found) => _stage.App.Physics2D.Raycast(new(x, 10), -Vector2.UnitY, 20, out found);
    }

    [Fact]
    public void A_mirrored_body_may_turn_all_the_way()
    {
        _stage.Scene.Gravity2D = Vector2.Zero;
        var node = Add("Spinner", Box(2, 1) with { AngularDamping = 0 });
        node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        var body = _stage.App.GetBody2D(node)!;
        var shape = body.Colliders[0];
        body.AngularVelocity = 3;
        _stage.Run(3, () => Assert.InRange(body.AngularVelocity, 2.99f, 3.01f));
        Assert.Same(shape, body.Colliders[0]);
        var axis = Vector3.TransformNormal(Vector3.UnitY, node.WorldMatrix);
        Assert.Equal(MathF.Cos(9), axis.Y, 0.06f);
        Assert.Equal(-1, Vector3.TransformNormal(Vector3.UnitZ, node.WorldMatrix).Z, 0.001f);
    }

    [Fact]
    public void A_child_of_a_moved_parent_follows_its_body()
    {
        var parent = _stage.Add("Parent", new(), new(10, 5, 0));
        parent.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        parent.Transform.Scale = new(2);
        var node = new Node("Child") { Components = new() { RigidBody2D = Box(1, 1) } };
        node.Transform.Position = new(1, 0, 0);
        parent.Add(node);
        var body = _stage.App.GetBody2D(node)!;
        Assert.Equal(new Vector2(10, 7), body.Position, (a, b) => Vector2.Distance(a, b) < 1e-4f);
        _stage.Run(0.5f);
        Assert.True(body.Position.Y < 6);
        Assert.Equal(body.Position.Y, node.WorldMatrix.M42, 0.1f);
        Assert.Equal(10, node.WorldMatrix.M41, 1e-3f);
    }

    [Fact]
    public void Contacts_reach_both_scripts_once()
    {
        var floor = Floor();
        var crate = Add("Crate", Box(1, 1), 0, 2);
        var (above, below) = (_stage.App.AddBehaviour<Recorder>(crate), _stage.App.AddBehaviour<Recorder>(floor));
        _stage.Run(3);
        Assert.Equal((1, 0), (above.Count("enter"), above.Count("exit")));
        Assert.Equal((1, 0), (below.Count("enter"), below.Count("exit")));
        Assert.Equal(("enter", (Node?)floor), above.Calls[0]);
        Assert.Equal(("enter", (Node?)crate), below.Calls[0]);
        Assert.Equal(1, above.Last!.Normal.Y, 0.01f);
        Assert.Equal(-1, below.Last!.Normal.Y, 0.01f);
        Assert.Equal(2, above.Last.Contacts.Count);
        Assert.InRange(above.Last.Impulse.Y, 3, 8);

        // Rest is silent, and the end of it is told once.
        Assert.False(_stage.App.GetBody2D(crate)!.IsAwake);
        var calls = above.Calls.Count;
        _stage.Run(0.5f);
        Assert.Equal(calls, above.Calls.Count);
        _stage.App.GetBody2D(crate)!.ApplyImpulse(new(0, 5));
        _stage.Run(0.3f);
        Assert.Equal((1, 1), (above.Count("exit"), below.Count("exit")));

        _stage.Run(2);
        Assert.Equal(2, below.Count("enter"));
        _stage.App.Destroy(crate);
        _stage.Run(0.1f);
        Assert.Equal(2, below.Count("exit"));
    }

    [Fact]
    public void A_script_added_later_hears_of_what_rests_there()
    {
        var floor = Floor();
        var crate = Add("Crate", Box(1, 1), 0, 0.5f);
        _stage.App.AddBehaviour<Recorder>(Add("Other", Box(1, 1), 20, 0.5f));
        _stage.Run(2);
        var late = _stage.App.AddBehaviour<Recorder>(floor);
        _stage.Run(2);
        Assert.Contains(("enter", (Node?)crate), late.Calls);
        Assert.Equal(2, late.Count("enter"));
    }

    [Fact]
    public void Triggers_report_what_passes_and_stop_nothing()
    {
        var zone = Add("Zone", new() { Motion = BodyMotion.Static, Colliders = [new() { Size = new(4, 1), IsTrigger = true }] });
        var ball = Add("Ball", new() { Colliders = [new() { Shape = Collider2DShape.Circle, Radius = 0.3f }] }, 0, 3);
        var recorder = _stage.App.AddBehaviour<Recorder>(zone);
        _stage.Run(1.5f);
        Assert.Equal([("trigger enter", (Node?)ball), ("trigger exit", ball)], recorder.Calls);
        Assert.Equal(3 - 9.81f * 1.5f * 1.5f / 2, _stage.App.GetBody2D(ball)!.Position.Y, 0.2f);
    }

    [Fact]
    public void Collision_layers_of_the_project_apply_in_2D()
    {
        var matrix = new CollisionMatrix();
        matrix.Set(1, 0, false);
        var world = new PhysicsWorld2D(matrix);
        world.CreateBody(BodyMotion.Static, Vector2.Zero).AddCollider(new Shape2D.Box(new(10, 1)));
        var ghost = world.CreateBody(BodyMotion.Dynamic, new(0, 2));
        ghost.AddCollider(new Shape2D.Circle(0.5f));
        ghost.Layer = 1;
        for (var step = 0; step < 120; step++) world.Step(1 / 60f);
        Assert.True(ghost.Position.Y < -3);
    }

    [Fact]
    public void Joint_components_hold_and_a_script_drives_them()
    {
        var hub = Add("Hub", Box(1, 1, BodyMotion.Static), 0, 5);
        var arm = Add("Arm", Box(2, 0.2f), 1.5f, 5);
        arm.Components = arm.Components! with { Joint2D = new() { Kind = Joint2DKind.Hinge, BodyB = hub.Id.ToString(), Anchor = new(-1.5f, 0) } };
        _stage.Run(6);
        var joint = Assert.IsType<HingeJoint2D>(_stage.App.GetJoint2D(arm));
        Assert.Equal(1.5f, Vector2.Distance(_stage.App.GetBody2D(arm)!.Position, new(0, 5)), 0.02f);
        Assert.True(Vector2.Distance(joint.AnchorA, new(0, 5)) < 0.02f);

        // A motor is a change of the running joint, not a new one.
        arm.Components = arm.Components! with { Joint2D = arm.Components!.Joint2D! with { Motor = true, MotorSpeed = -180, MaxMotorForce = 1000 } };
        _stage.Run(1);
        Assert.Same(joint, _stage.App.GetJoint2D(arm));
        Assert.Equal(MathF.PI, MathF.Abs(_stage.App.GetBody2D(arm)!.AngularVelocity), 0.1f);

        arm.Components = arm.Components! with { Joint2D = null };
        _stage.Run(0.5f);
        Assert.Null(_stage.App.GetJoint2D(arm));
        Assert.Empty(_stage.App.Physics2D.Joints);

        // The first body goes and the joint of the second goes with it, and comes back with another.
        arm.Components = arm.Components! with { Joint2D = new() { Kind = Joint2DKind.Fixed, BodyB = hub.Id.ToString() } };
        Assert.NotNull(_stage.App.GetJoint2D(arm));
        var settings = hub.Components;
        hub.Components = null;
        _stage.Run(0.1f);
        Assert.Null(_stage.App.GetJoint2D(arm));
        hub.Components = settings;
        _stage.Run(0.1f);
        Assert.NotNull(_stage.App.GetJoint2D(arm));
    }

    [Fact]
    public void A_kinematic_node_carries_and_a_velocity_moves_the_node()
    {
        var lift = Add("Lift", Box(4, 0.2f, BodyMotion.Kinematic));
        var crate = Add("Crate", Box(1, 1), 0, 0.6f);
        _stage.Run(1, () => lift.Transform.Position += new Vector3(0.02f, 0.01f, 0));
        Assert.Equal(lift.Transform.Position.Y + 0.6f, crate.Transform.Position.Y, 0.03f);
        Assert.InRange(crate.Transform.Position.X, 0.8f, 1.25f);

        _stage.Run(0.1f);
        _stage.App.GetBody2D(lift)!.LinearVelocity = new(0, 2);
        var from = lift.Transform.Position.Y;
        _stage.Run(1);
        Assert.Equal(from + 2, lift.Transform.Position.Y, 0.05f);
        Assert.Equal(lift.Transform.Position.Y + 0.6f, crate.Transform.Position.Y, 0.05f);
    }

    [Fact]
    public void Drawn_poses_lie_between_two_steps()
    {
        _stage.Scene.Gravity2D = Vector2.Zero;
        var ball = Add("Ball", new() { Colliders = [new() { Shape = Collider2DShape.Circle }] });
        var body = _stage.App.GetBody2D(ball)!;
        body.LinearVelocity = new(6, 0);
        _stage.App.Scene2D.Step(1 / 60f, null);
        _stage.App.Scene2D.Present(0.25f);
        Assert.Equal(0.025f, ball.Transform.Position.X, 1e-4f);
        _stage.App.Scene2D.Present(0.75f);
        Assert.Equal(0.075f, ball.Transform.Position.X, 1e-4f);
        Assert.Equal(0.1f, body.Position.X, 1e-4f);
    }

    [Fact]
    public void Boxes_and_balls_slide_over_tiles_as_over_one_floor()
    {
        // Two chunks and more, made of several layers of rows.
        Map(new(-20, -2, 0), (new(0, 0), new(90, 1), Ground), (new(10, -3), new(30, -1), Ground));
        var smooth = new Collider2DSettings { Size = new(0.7f, 0.7f), Friction = 0 };
        var box = Add("Box", new() { Colliders = [smooth] }, -18, 0.35f);
        var ball = Add("Ball", new() { AngularDamping = 0, Colliders = [new() { Shape = Collider2DShape.Circle, Radius = 0.4f }] }, -15, 0.4f);
        _stage.App.GetBody2D(box)!.LinearVelocity = new(12, 0);
        _stage.App.GetBody2D(ball)!.LinearVelocity = new(12, 0);
        _stage.App.GetBody2D(ball)!.AngularVelocity = -12 / 0.4f;
        _stage.Run(4, () =>
        {
            Assert.InRange(_stage.App.GetBody2D(box)!.Position.Y, 0.33f, 0.37f);
            Assert.InRange(_stage.App.GetBody2D(ball)!.Position.Y, 0.38f, 0.42f);
        });
        Assert.Equal(12, _stage.App.GetBody2D(box)!.LinearVelocity.X, 0.05f);
        Assert.Equal(12, _stage.App.GetBody2D(ball)!.LinearVelocity.X, 0.1f);
    }

    [Fact]
    public void Painting_and_erasing_tiles_changes_what_stops_things()
    {
        var node = Map(default, (new(-5, -1), new(5, -1), Ground));
        var crate = Add("Crate", Box(0.8f, 0.8f), 0.5f, 1);
        var recorder = _stage.App.AddBehaviour<Recorder>(crate);
        _stage.Run(2);
        Assert.Equal(0.4f, crate.Transform.Position.Y, 0.02f);
        Assert.Equal((1, 0), (recorder.Count("enter"), recorder.Count("exit")));
        Assert.Same(node, recorder.Calls[0].Other);

        var map = _stage.App.GetTilemap(node)!;
        map.Fill(0, new(-1, -1), new(1, -1), 0);
        _stage.Run(1);
        Assert.True(crate.Transform.Position.Y < -2);
        Assert.False(_stage.App.Physics2D.Raycast(new(0.5f, 5), -Vector2.UnitY, 20, out var hit) && hit.Node == node);
        Assert.True(_stage.App.Physics2D.Raycast(new(3.5f, 5), -Vector2.UnitY, 20, out hit));
        Assert.Equal((0, Vector2.UnitY), (hit.Point.Y, hit.Normal));
    }

    [Fact]
    public void The_outline_joins_tiles_and_goes_round_corners()
    {
        // A step: three cells below, one on top of the last.
        List<TileCollider> pieces = [new(new(0, 0), new(3, 1), null, false), new(new(2, 1), new(3, 2), null, false), new(new(5, 0), new(6, 1), null, true)];
        var edges = TileOutline.Build(at => at == new TileCell(0, 0) ? pieces : [], new(0, 0));
        Assert.Equal(6, edges.Count);
        var top = edges.Single(edge => edge.A == new Vector2(2, 1) && edge.B == new Vector2(0, 1));
        Assert.Equal((new Vector2(2, 2), new Vector2(0, 0)), (top.Before, top.After));
        var wall = edges.Single(edge => edge.A == new Vector2(3, 0));
        Assert.Equal(new Vector2(3, 2), wall.B);
    }

    [Fact]
    public void A_character_component_runs_a_tile_level()
    {
        // Floor, a slope of three tiles, high ground, and a platform over the start.
        Map(default, (new(-20, -1), new(40, -1), Ground), (new(5, 0), new(5, 0), SlopeUp), (new(6, 0), new(20, 0), Ground), (new(6, 1), new(6, 1), SlopeUp),
            (new(7, 1), new(20, 1), Ground), (new(-3, 1), new(1, 1), Platform), (new(-6, 0), new(-6, 0), Half));
        var hero = _stage.Add("Hero", new() { Character2D = new() { Keyboard = false } }, new(0.5f, 0.5f, 2));
        var recorder = _stage.App.AddBehaviour<Recorder>(hero);
        _stage.Run(0.5f);
        var character = _stage.App.GetCharacter2D(hero)!;
        Assert.True(character.IsGrounded);
        Assert.Equal(1, recorder.Count("enter"));

        character.Jump();
        _stage.Run(1.2f);
        Assert.Equal(2.01f, hero.Transform.Position.Y, 0.02f);
        Assert.True(character.DropThrough());
        _stage.Run(0.8f);
        Assert.Equal(0.01f, hero.Transform.Position.Y, 0.02f);

        character.Move(5);
        var ups = 0;
        _stage.Run(3, () => ups += character.IsGrounded ? 0 : 1);
        Assert.Equal(0, ups);
        Assert.Equal(2.01f, hero.Transform.Position.Y, 0.02f);
        Assert.True(hero.Transform.Position.X > 13);
        Assert.Equal(2, hero.Transform.Position.Z);

        // The half tile is too high to walk up, and moving the node teleports.
        hero.Transform.Position = new(-3, 0.02f, 2);
        character.Move(-5);
        _stage.Run(1);
        Assert.Equal(-5 + 0.31f, hero.Transform.Position.X, 0.02f);
        hero.Components = hero.Components! with { Character2D = hero.Components!.Character2D! with { StepOffset = 0.6f } };
        _stage.Run(0.15f);
        Assert.True(hero.Transform.Position.Y > 0.4f);
    }

    [Theory]
    [InlineData(5, 0.3f)]
    [InlineData(6, 0.36f)]
    [InlineData(1.3f, 0.3f)]
    public void A_character_walks_down_both_sides_of_a_hill(float speed, float radius)
    {
        // Two tiles up, a flat top from 7 to 10 and two tiles down.
        Map(default, (new(-20, -1), new(40, -1), Ground), (new(5, 0), new(5, 0), SlopeUp), (new(6, 0), new(10, 0), Ground), (new(6, 1), new(6, 1), SlopeUp),
            (new(7, 1), new(9, 1), Ground), (new(10, 1), new(10, 1), SlopeDown), (new(11, 0), new(11, 0), SlopeDown));
        var hero = _stage.Add("Hero", new() { Character2D = new() { Keyboard = false, Radius = radius } }, new(4, 0.02f, 0));
        var character = _stage.App.GetCharacter2D(hero)!;
        // Every start meets the top of the slope at another point of the step.
        for (var start = 0; start < 12; start++)
            foreach (var way in new[] { 1, -1 })
            {
                character.Position = new(8 + way * start * 0.017f, 2.01f);
                character.Move(way * speed);
                _stage.Run(7 / speed);
                Assert.True(way > 0 ? character.Position.X > 12.3f : character.Position.X < 4.7f, $"It stopped at {character.Position}.");
                Assert.Equal(0.01f, character.Position.Y, 0.02f);
            }
    }

    [Fact]
    public void A_character_does_not_catch_on_the_seams_of_a_flat_floor()
    {
        // The colliders of a tilemap end where its chunks do, at 0 and at 32.
        Map(default, (new(-20, -1), new(60, -1), Ground));
        var hero = _stage.Add("Hero", new() { Character2D = new() { Keyboard = false, Radius = 0.36f, MoveSpeed = 6 } }, new(30, 0.02f, 0));
        var character = _stage.App.GetCharacter2D(hero)!;
        for (var start = 0; start < 100; start++)
        {
            character.Position = new(30 + start * 0.013f, 0.01f);
            character.Move(6);
            _stage.Run(0.75f);
            Assert.True(character.Position.X > 33.5f, $"From {30 + start * 0.013f} it stopped at {character.Position}.");
        }
    }

    [Fact]
    public void Broken_settings_are_refused_and_do_not_stop_the_scene()
    {
        Floor();
        var node = Add("Bad", new() { Mass = -1 });
        var joint = _stage.Add("Loose", new() { Joint2D = new() { BodyA = Guid.NewGuid().ToString() } });
        var hero = _stage.Add("Hero", new() { Character2D = new() { Radius = 0 } });
        _stage.Run(0.1f);
        Assert.Null(_stage.App.GetBody2D(node));
        Assert.Null(_stage.App.GetJoint2D(joint));
        Assert.Null(_stage.App.GetCharacter2D(hero));
        node.Components = new() { RigidBody2D = new() };
        Assert.NotNull(_stage.App.GetBody2D(node));
        Assert.Throws<ArgumentException>(() => _stage.Scene.CreateBody2D("Worse", default, new() { Colliders = [] }));
    }

    [Fact]
    public void The_components_and_the_gravity_are_saved()
    {
        var scene = new Scene { Gravity2D = new(1, -20) };
        scene.Root.Add(new Node("All")
        {
            Components = new()
            {
                RigidBody2D = new() { Mass = 3, Layer = 2, CollidesWith = 5, Colliders = [new() { Shape = Collider2DShape.Edge, Points = [new(0, 1), new(2, 3)], OneWay = true, Bounce = 0.5f }] },
                Joint2D = new() { Kind = Joint2DKind.Wheel, Axis = new(1, 2), Frequency = 6 },
                Character2D = new() { CoyoteTime = 0.3f },
            },
        });
        var json = SceneSerializer.Save(scene);
        var loaded = SceneSerializer.Load(json, _ => null, _ => null);
        Assert.Equal(new Vector2(1, -20), loaded.Gravity2D);
        var (before, after) = (scene.Root.Children[0].Components!, loaded.Root.Children[0].Components!);
        Assert.Equal((before.Joint2D, before.Character2D), (after.Joint2D, after.Character2D));
        Assert.Equal(before.RigidBody2D!.Colliders[0].Points, after.RigidBody2D!.Colliders[0].Points);
        Assert.Equal(before.RigidBody2D.Colliders[0] with { Points = null }, after.RigidBody2D.Colliders[0] with { Points = null });
        Assert.Equal((3, 2, 5u), (after.RigidBody2D.Mass, after.RigidBody2D.Layer, after.RigidBody2D.CollidesWith));
        Assert.DoesNotContain("gravity2D", SceneSerializer.Save(new Scene()));
        scene.Clear();
        Assert.Equal(new Vector2(0, -9.81f), scene.Gravity2D);
    }

    [Fact]
    public void Ground_that_gives_way_under_a_character_is_one_contact()
    {
        Node? last = null;
        for (var index = 0; index < 8; index++)
        {
            var plank = _stage.Add($"Plank {index}", new()
            {
                RigidBody2D = Box(0.5f, 0.12f) with { Mass = 4 },
                Joint2D = new() { BodyB = last?.Id.ToString(), Anchor = new(-0.25f, 0) },
            }, new(-1.75f + index * 0.5f, 0, 0));
            last = plank;
        }
        _stage.Add("End", new() { Joint2D = new() { BodyA = last!.Id.ToString() } }, new(2, 0, 0));
        _stage.Run(1);
        var hero = _stage.Add("Hero", new() { Character2D = new() { Keyboard = false } }, new(0.25f, 0.6f, 0));
        var recorder = _stage.App.AddBehaviour<Recorder>(hero);
        _stage.Run(2);
        Assert.True(_stage.App.GetCharacter2D(hero)!.IsGrounded);
        foreach (var plank in recorder.Calls.Select(call => call.Other).Distinct())
            Assert.Single(recorder.Calls, call => call.Kind == "enter" && call.Other == plank);
        Assert.NotEmpty(recorder.Calls);
    }

    [Fact]
    public void A_kinematic_target_from_a_script_moves_the_node_with_the_body()
    {
        var lift = Add("Lift", Box(4, 0.2f, BodyMotion.Kinematic));
        var crate = Add("Crate", Box(1, 1), 0, 0.6f);
        var body = _stage.App.GetBody2D(lift)!;
        var height = 0f;
        _stage.Run(1, () => body.SetKinematicTarget(new(0, height += 1 / 60f), 0));
        Assert.Equal(body.Position.Y, lift.Transform.Position.Y, 0.03f);
        Assert.InRange(lift.Transform.Position.Y, 0.9f, 1);
        Assert.Equal(lift.Transform.Position.Y + 0.6f, crate.Transform.Position.Y, 0.05f);

        // The node leads again as soon as something moves it.
        lift.Transform.Position = new(0, 2, 0);
        _stage.Run(0.1f);
        Assert.Equal((2f, 2f), (body.Position.Y, lift.Transform.Position.Y));
    }

    [Fact]
    public void A_trigger_that_moves_away_from_a_sleeping_body_lets_go_of_it()
    {
        Floor();
        var zone = Add("Zone", new() { Motion = BodyMotion.Static, Colliders = [new() { Size = new(4, 4), IsTrigger = true }] });
        var crate = Add("Crate", Box(1, 1), 0, 0.5f);
        var recorder = _stage.App.AddBehaviour<Recorder>(zone);
        _stage.Run(3);
        Assert.False(_stage.App.GetBody2D(crate)!.IsAwake);
        zone.Transform.Position = new(20, 0, 0);
        _stage.Run(0.1f);
        Assert.Equal([("trigger enter", (Node?)crate), ("trigger exit", crate)], recorder.Calls);
    }
}
