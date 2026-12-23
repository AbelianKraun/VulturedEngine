using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Collision and trigger callbacks: what scripts on both nodes hear, once per pair and step, and every enter with its exit.</summary>
[Collection("Physics")]
public sealed class ScriptCollisionTests
{
    /// <summary>The example of a listener: it notes each callback with the step it came in.</summary>
    private sealed class Recorder : Behaviour
    {
        public long Step;
        public List<(string Kind, Node? Other, long Step)> Calls { get; } = [];
        public List<Collision> Collisions { get; } = [];
        public Action? OnEnter { get; set; }

        public override void FixedUpdate(Time time) => Step = time.FrameCount;
        public override void OnCollisionEnter(Collision collision)
        {
            Note("enter", collision.Other);
            Collisions.Add(collision);
            OnEnter?.Invoke();
        }
        public override void OnCollisionStay(Collision collision)
        {
            Note("stay", collision.Other);
            Collisions.Add(collision);
        }
        public override void OnCollisionExit(Collision collision)
        {
            Assert.Empty(collision.Contacts);
            Note("exit", collision.Other);
        }
        public override void OnTriggerEnter(Node other) => Note("trigger enter", other);
        public override void OnTriggerExit(Node other) => Note("trigger exit", other);

        private void Note(string kind, Node? other) => Calls.Add((kind, other, Step));
        public int Count(string kind, Node? other = null) => Calls.Count(call => call.Kind == kind && (other is null || call.Other == other));
    }

    /// <summary>A scene's physics and scripts, joined as <see cref="SceneRuntime"/> joins them.</summary>
    private sealed class Stage : IDisposable
    {
        private readonly ScriptLifecycleTests.Game _game;
        public PhysicsWorld World { get; } = new();
        public AppServices App => _game.App;

        public Stage()
        {
            _game = new() { World = World };
            World.Stepping += seconds =>
            {
                _game.Session.FixedUpdate(seconds);
                World.ReportTouches(_game.Session);
            };
        }

        public Node Node(string name) => _game.Scene.Root.Add(new Node(name));

        public PhysicsBody Floor(Node? node, float top = 0) => Tagged(World.CreateStatic(new ColliderShape.Box(new(20, 1, 20)), new(0, top - 0.5f, 0)), node);

        public PhysicsBody Ball(Node node, Vector3 position, float radius = 0.25f) =>
            Tagged(World.CreateDynamic(new ColliderShape.Sphere(radius), position, material: World.CreateMaterial(restitution: 0)), node);

        public PhysicsBody Zone(Node node, Vector3 position, Vector3 size)
        {
            var body = Tagged(World.CreateStatic(new ColliderShape.Box(size), position), node);
            body.IsTrigger = true;
            return body;
        }

        private static PhysicsBody Tagged(PhysicsBody body, Node? node)
        {
            body.Tag = node;
            return body;
        }

        public Recorder Listen(Node node) => _game.Add(new Recorder(), node);

        public void Run(int frames, Action? each = null)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                _game.Frame();
                each?.Invoke();
                World.Advance(_game.Time.Delta);
            }
        }

        public void Dispose()
        {
            _game.Dispose();
            World.Dispose();
        }
    }

    private static void AssertBalanced(Recorder recorder)
    {
        foreach (var pairs in recorder.Calls.GroupBy(call => call.Other))
        {
            // At most one callback per pair and step.
            Assert.Equal(pairs.Count(), pairs.Select(call => (call.Step, call.Kind.StartsWith("trigger", StringComparison.Ordinal))).Distinct().Count());
            var touching = false;
            foreach (var (kind, _, _) in pairs)
            {
                Assert.Equal(!kind.EndsWith("enter", StringComparison.Ordinal), touching);
                touching = !kind.EndsWith("exit", StringComparison.Ordinal);
            }
            Assert.False(touching);
        }
    }

    [PhysXFact]
    public void A_ball_that_lands_and_is_lifted_reports_to_both_nodes_with_opposite_normals()
    {
        using var stage = new Stage();
        var (floor, ball) = (stage.Node("Floor"), stage.Node("Ball"));
        stage.Floor(floor);
        var body = stage.Ball(ball, new(0, 1, 0));
        var (below, above) = (stage.Listen(floor), stage.Listen(ball));

        stage.Run(60);
        Assert.Equal((1, 1), (above.Count("enter", floor), below.Count("enter", ball)));
        Assert.True(above.Count("stay") > 5);
        var landing = above.Collisions[0];
        Assert.True(landing.Normal.Y > 0.99f, landing.Normal.ToString());
        Assert.True(landing.Impulse.Y > 0);
        Assert.InRange(landing.Point.Y, -0.05f, 0.05f);
        Assert.Equal(-landing.Normal, below.Collisions[0].Normal);
        Assert.Equal(-landing.Impulse, below.Collisions[0].Impulse);
        // In steady rest the push of a step balances the weight over it.
        Assert.Equal(body.Mass * 9.81f / 60, above.Collisions[^1].Impulse.Y, body.Mass * 0.02f);

        body.LinearVelocity = new(0, 5, 0);
        stage.Run(10);
        Assert.Equal((1, 1), (above.Count("exit", floor), below.Count("exit", ball)));
        AssertBalanced(above);
        AssertBalanced(below);
    }

    [PhysXFact]
    public void A_ball_through_a_trigger_enters_and_exits_once_on_both_nodes()
    {
        using var stage = new Stage();
        var (zone, ball) = (stage.Node("Zone"), stage.Node("Ball"));
        stage.Zone(zone, new(0, 0, 0), new(2, 1, 2));
        stage.Ball(ball, new(0, 2, 0));
        var (gate, visitor) = (stage.Listen(zone), stage.Listen(ball));

        stage.Run(120);

        Assert.Equal([("trigger enter", ball), ("trigger exit", ball)], gate.Calls.Select(call => (call.Kind, call.Other!)));
        Assert.Equal([("trigger enter", zone), ("trigger exit", zone)], visitor.Calls.Select(call => (call.Kind, call.Other!)));
        AssertBalanced(gate);
    }

    [PhysXFact]
    public void A_body_destroyed_in_touch_gives_its_exits()
    {
        using var stage = new Stage();
        var (floor, zone, ball) = (stage.Node("Floor"), stage.Node("Zone"), stage.Node("Ball"));
        stage.Floor(floor);
        stage.Zone(zone, new(0, 0.5f, 0), new(2, 1, 2));
        var body = stage.Ball(ball, new(0, 0.5f, 0));
        var (below, gate) = (stage.Listen(floor), stage.Listen(zone));
        stage.Run(60);

        body.Destroy();
        stage.Run(2);

        Assert.Equal((1, 1), (below.Count("exit", ball), gate.Count("trigger exit", ball)));
        AssertBalanced(below);
        AssertBalanced(gate);
    }

    [PhysXFact]
    public void Destroying_the_other_body_inside_the_enter_callback_is_safe()
    {
        using var stage = new Stage();
        var (floor, ball) = (stage.Node("Floor"), stage.Node("Ball"));
        stage.Floor(floor);
        var body = stage.Ball(ball, new(0, 0.6f, 0));
        var below = stage.Listen(floor);
        below.OnEnter = body.Destroy;

        stage.Run(60);

        Assert.Equal((1, 0, 1), (below.Count("enter"), below.Count("stay"), below.Count("exit")));
        AssertBalanced(below);
    }

    [PhysXFact]
    public void A_script_attached_while_the_bodies_touch_gets_its_own_enter_and_the_first_no_second_one()
    {
        using var stage = new Stage();
        var (floor, ball) = (stage.Node("Floor"), stage.Node("Ball"));
        stage.Floor(floor);
        var body = stage.Ball(ball, new(0, 0.3f, 0));
        var first = stage.Listen(ball);
        stage.Run(20);
        var second = stage.Listen(floor);
        stage.Run(5);
        Assert.Equal((1, 1), (first.Count("enter"), second.Count("enter")));

        body.LinearVelocity = new(0, 5, 0);
        stage.Run(10);
        AssertBalanced(first);
        AssertBalanced(second);
    }

    [PhysXFact]
    public void A_pair_that_falls_asleep_still_touches_and_stops_reporting()
    {
        using var stage = new Stage();
        var (floor, ball) = (stage.Node("Floor"), stage.Node("Ball"));
        stage.Floor(floor);
        var body = stage.Ball(ball, new(0, 0.3f, 0));
        var above = stage.Listen(ball);
        stage.Run(300);
        Assert.True(body.IsSleeping);
        var stays = above.Count("stay");
        stage.Run(30);
        Assert.Equal((stays, 0), (above.Count("stay"), above.Count("exit")));

        body.LinearVelocity = new(0, 5, 0);
        stage.Run(10);
        Assert.Equal(1, above.Count("enter"));
        AssertBalanced(above);
    }

    [PhysXFact]
    public void A_second_script_attached_to_a_sleeping_body_gets_its_own_enter()
    {
        using var stage = new Stage();
        var (floor, ball) = (stage.Node("Floor"), stage.Node("Ball"));
        stage.Floor(floor);
        var body = stage.Ball(ball, new(0, 0.3f, 0));
        var first = stage.Listen(ball);
        stage.Run(300);
        Assert.True(body.IsSleeping);

        var second = stage.Listen(ball);
        stage.Run(5);

        Assert.Equal((1, 1, 0), (first.Count("enter"), second.Count("enter"), first.Count("exit")));
        Assert.NotEmpty(second.Collisions[0].Contacts);
        body.LinearVelocity = new(0, 5, 0);
        stage.Run(10);
        AssertBalanced(first);
        AssertBalanced(second);
    }

    [PhysXFact]
    public void Turning_a_collider_into_a_trigger_ends_the_collision_and_begins_the_overlap()
    {
        using var stage = new Stage();
        var (box, ball) = (stage.Node("Box"), stage.Node("Ball"));
        var solid = stage.World.CreateStatic(new ColliderShape.Box(new(4, 4, 4)), new(0, -2, 0));
        solid.Tag = box;
        stage.Ball(ball, new(0, 0.3f, 0));
        var above = stage.Listen(ball);
        stage.Run(20);

        solid.IsTrigger = true;
        stage.Run(5);
        Assert.Equal((1, 1, 0), (above.Count("exit"), above.Count("trigger enter"), above.Count("trigger exit")));
        stage.Run(90);
        Assert.Equal(1, above.Count("trigger exit"));
    }

    [PhysXFact]
    public void Moving_a_body_to_a_layer_that_does_not_collide_ends_the_touch()
    {
        using var stage = new Stage();
        var matrix = new CollisionMatrix();
        matrix.Set(0, 3, false);
        stage.World.SetCollisionMatrix(matrix);
        var (floor, ball) = (stage.Node("Floor"), stage.Node("Ball"));
        stage.Floor(floor);
        var body = stage.Ball(ball, new(0, 0.3f, 0));
        var above = stage.Listen(ball);
        stage.Run(20);
        body.Layer = 3;
        stage.Run(3);
        AssertBalanced(above);
    }

    [PhysXFact]
    public void A_swept_bullet_that_bounces_off_a_wall_stays_balanced()
    {
        using var stage = new Stage();
        var (wall, bullet) = (stage.Node("Wall"), stage.Node("Bullet"));
        stage.World.CreateStatic(new ColliderShape.Box(new(0.05f, 4, 4)), Vector3.Zero).Tag = wall;
        var body = stage.Ball(bullet, new(-3, 0, 0), radius: 0.05f);
        body.GravityScale = 0;
        body.CollisionDetection = CollisionDetection.Continuous;
        body.LinearVelocity = new(200, 0, 0);
        var (hit, shot) = (stage.Listen(wall), stage.Listen(bullet));
        stage.Run(5);
        Assert.True(hit.Count("enter", bullet) >= 1);
        body.LinearVelocity = new(-50, 0, 0);
        stage.Run(5);
        AssertBalanced(hit);
        AssertBalanced(shot);
    }

    [PhysXFact]
    public void Two_colliders_of_one_body_count_as_one_pair()
    {
        using var stage = new Stage();
        var (floor, sled) = (stage.Node("Floor"), stage.Node("Sled"));
        stage.Floor(floor);
        var body = stage.World.CreateDynamic(new ColliderShape.Box(new(0.4f, 0.4f, 0.4f)), new(-0.5f, 0.3f, 0));
        body.AddCollider(new ColliderShape.Box(new(0.4f, 0.4f, 0.4f)), new(1, 0, 0));
        body.Tag = sled;
        var above = stage.Listen(sled);
        stage.Run(30);
        Assert.Equal(1, above.Count("enter"));
        Assert.True(above.Collisions[^1].Contacts.Count >= 4);
        body.LinearVelocity = new(0, 5, 0);
        stage.Run(10);
        AssertBalanced(above);
    }

    [PhysXFact]
    public void A_character_touches_the_floor_a_wall_and_a_trigger()
    {
        using var stage = new Stage();
        var (floor, wall, zone, player) = (stage.Node("Floor"), stage.Node("Wall"), stage.Node("Zone"), stage.Node("Player"));
        stage.Floor(floor);
        stage.World.CreateStatic(new ColliderShape.Box(new(0.5f, 4, 4)), new(3, 2, 0)).Tag = wall;
        stage.Zone(zone, new(1.5f, 1, 0), new(0.5f, 2, 2));
        var character = stage.World.CreateCharacter(footPosition: new(0, 0, 0));
        character.Tag = player;
        var (body, gate) = (stage.Listen(player), stage.Listen(zone));

        stage.Run(90, () => character.Move(new(3, 0, 0), 1f / 60));
        Assert.Equal((1, 1), (body.Count("enter", floor), body.Count("enter", wall)));
        Assert.True(body.Collisions.First(collision => collision.Other == wall).Normal.X < -0.99f);
        Assert.True(body.Collisions.First(collision => collision.Other == floor).Normal.Y > 0.99f);
        Assert.Equal([("trigger enter", player), ("trigger exit", player)], gate.Calls.Select(call => (call.Kind, call.Other!)));

        stage.Run(20, () => character.Move(new(-3, 0, 0), 1f / 60));
        Assert.Equal(1, body.Count("exit", wall));
        character.Destroy();
        stage.Run(2);
        AssertBalanced(body);
        AssertBalanced(gate);
    }

    [PhysXFact]
    public void Nothing_is_reported_or_tracked_for_bodies_without_listeners()
    {
        using var stage = new Stage();
        var (floor, ball, other) = (stage.Node("Floor"), stage.Node("Ball"), stage.Node("Other"));
        stage.Floor(floor);
        stage.Ball(ball, new(0, 0.3f, 0));
        var silent = stage.Listen(other);
        stage.Run(30);
        Assert.Empty(silent.Calls);
        Assert.All(stage.World.Bodies, body => Assert.False(body.ReportCollisions));
    }

    [PhysXFact]
    public void FixedUpdate_runs_once_per_step_and_a_stopped_clock_freezes_the_bodies()
    {
        using var stage = new Stage();
        var ball = stage.Node("Ball");
        var body = stage.Ball(ball, new(0, 100, 0));
        var recorder = stage.Listen(ball);
        stage.Run(30);
        Assert.Equal((30L, 30L), (recorder.Step, stage.World.StepCount));

        stage.App.Time.Scale = 0;
        var height = body.Position.Y;
        var real = 0;
        stage.App.Every(0.1, () => real++, unscaled: true);
        stage.Run(60);
        Assert.Equal((30L, 30L, height, 10), (recorder.Step, stage.World.StepCount, body.Position.Y, real));

        stage.App.Time.Scale = 0.5f;
        stage.Run(60);
        Assert.Equal((60L, 60L), (recorder.Step, stage.World.StepCount));
    }

    /// <summary>A script-driven character in the browser may call Move only while there is input.</summary>
    [Theory]
    [InlineData("removed")]
    [InlineData("bodiless")]
    [InlineData("teleported")]
    public void In_the_browser_a_character_that_stands_still_leaves_what_is_gone(string change)
    {
        using var game = new ScriptLifecycleTests.Game();
        var floor = game.Scene.Root.Add(new Node("Floor") { Components = new() { Body = new() { BoxSize = new(20, 1, 20) } } });
        floor.Transform.Position = new(0, -0.5f, 0);
        var player = game.Scene.Root.Add(new Node("Player") { Components = new() { Character = new() } });
        var walker = new WebCharacter(player, new(() => [game.Scene], _ => null));
        var contacts = new WebContacts();
        var body = game.Add(new Recorder(), player);
        walker.Move(Vector3.Zero, 1 / 60f);
        for (var step = 0; step < 10; step++) contacts.Step([walker], game.Session);
        Assert.Equal((1, 9, 0), (body.Count("enter", floor), body.Count("stay", floor), body.Count("exit")));

        if (change == "removed") floor.Parent!.Remove(floor);
        else if (change == "bodiless") floor.Components = null;
        else player.Transform.Position = new(0, 50, 0);
        for (var step = 0; step < 10; step++) contacts.Step([walker], game.Session);

        Assert.Equal((9, 1), (body.Count("stay", floor), body.Count("exit", floor)));
    }

    /// <summary>The player moves a character with Keyboard on once more after the script, and draws faster than the fixed steps.</summary>
    [Theory]
    [InlineData(60, false)]
    [InlineData(60, true)]
    [InlineData(180, true)]
    [InlineData(20, true)]
    public void In_the_browser_a_walking_character_touches_the_floor_a_wall_and_a_trigger(int framesPerSecond, bool movedTwice)
    {
        using var game = new ScriptLifecycleTests.Game();
        Node Body(string name, Vector3 position, Vector3 size, bool trigger = false)
        {
            var node = game.Scene.Root.Add(new Node(name) { Components = new() { Body = new() { BoxSize = size, IsTrigger = trigger } } });
            node.Transform.Position = position;
            return node;
        }
        var floor = Body("Floor", new(0, -0.5f, 0), new(20, 1, 20));
        var wall = Body("Wall", new(3, 2, 0), new(0.5f, 4, 4));
        var zone = Body("Zone", new(1.5f, 1, 0), new(0.5f, 2, 2), trigger: true);
        var player = game.Scene.Root.Add(new Node("Player") { Components = new() { Character = new() } });
        var walker = new WebCharacter(player, new(() => [game.Scene], _ => null));
        var contacts = new WebContacts();
        var pace = new FixedTimestep();
        var (body, gate) = (game.Add(new Recorder(), player), game.Add(new Recorder(), zone));

        Walk(90, 3);
        Assert.Equal((1, 1), (body.Count("enter", floor), body.Count("enter", wall)));
        Assert.True(body.Collisions.First(collision => collision.Other == wall).Normal.X < -0.99f);
        Assert.Equal([("trigger enter", player), ("trigger exit", player)], gate.Calls.Select(call => (call.Kind, call.Other!)));
        Walk(12, -3);
        Assert.Equal(1, body.Count("exit", wall));
        contacts.Step([], game.Session);
        AssertBalanced(gate);
        Assert.Equal(1, body.Count("exit", floor));

        void Walk(int steps, float speed)
        {
            for (var frame = 0; frame < steps * framesPerSecond / 60; frame++)
            {
                walker.Move(new(speed, 0, 0), 1f / framesPerSecond);
                if (movedTwice) walker.Move(Vector3.Zero, 1f / framesPerSecond);
                for (var due = pace.Advance(1f / framesPerSecond); due > 0; due--)
                {
                    game.Session.FixedUpdate(pace.StepSeconds);
                    contacts.Step([walker], game.Session);
                }
            }
        }
    }
}
