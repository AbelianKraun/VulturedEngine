using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Bodies made of several shapes in a running scene: what they weigh, what hits report, and what scripts change.</summary>
[Collection("Physics")]
public sealed class CompoundColliderTests : IDisposable
{
    private const float Frame = 1f / 60;

    private sealed class Listener : Behaviour
    {
        public List<Collision> Entered { get; } = [];
        public List<string> Triggers { get; } = [];
        public int Exits { get; private set; }
        public Collision? Last { get; private set; }

        public override void OnCollisionEnter(Collision collision) => Entered.Add(Last = collision);
        public override void OnCollisionStay(Collision collision) => Last = collision;
        public override void OnCollisionExit(Collision collision) => Exits++;
        public override void OnTriggerEnter(Node other) => Triggers.Add("enter " + other.Name);
        public override void OnTriggerExit(Node other) => Triggers.Add("exit " + other.Name);
    }

    private readonly ScriptAssembly _scripts = new(Type.EmptyTypes);
    private readonly Time _time = new();
    private readonly Scene _scene = new();
    private readonly SceneRuntime _runtime;

    public CompoundColliderTests() => _runtime = new(null!, _scene, null, new()
    {
        Saves = new(new SaveGames(new FileSaveStorage(Path.Combine(Path.GetTempPath(), "vultured-compound-tests")))),
    }, isolatedWidgets: true, sharedScripts: _scripts);

    private AppServices App => _runtime.App;

    public void Dispose()
    {
        _runtime.Dispose();
        _scripts.Unload();
    }

    private void Run(float seconds)
    {
        for (var frame = 0; frame < MathF.Round(seconds / Frame); frame++)
        {
            _time.Advance(Frame);
            _runtime.Update(_time);
        }
    }

    private static Node Make(string name, NodeComponents? components, Vector3 position = default, params Node[] children)
    {
        var node = new Node(name) { Components = components };
        node.Transform.Position = position;
        foreach (var child in children) node.Add(child);
        return node;
    }

    private Node Floor() => App.Spawn(Make("Floor", new() { Body = new() { BoxSize = new(20, 1, 20), Offset = new(0, -0.5f, 0) } }));

    private Node Ball(Vector3 position, float radius = 0.1f) => App.Spawn(Make("Ball", new()
    {
        Body = new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Radius = radius, Restitution = 0, AngularDamping = 2 },
    }, position));

    /// <summary>A table of one body: the top on its node, two legs in one component of a child, and a trigger under it.</summary>
    private Node Table(BodySettings? body = null) => App.Spawn(Make("Table", new()
    {
        Body = body ?? new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.None, Density = 100 },
        Colliders = new() { Shapes = [new() { Name = "Top", BoxSize = new(2, 0.1f, 1), Offset = new(0, 1, 0) }] },
    }, default,
        Make("Legs", new()
        {
            Colliders = new() { Shapes = [new() { Name = "Left", BoxSize = new(0.1f, 0.95f, 1), Offset = new(-0.9f, 0, 0) }, new() { BoxSize = new(0.1f, 0.95f, 1), Offset = new(0.9f, 0, 0) }] },
        }, new(0, 0.475f, 0)),
        Make("Space", new() { Colliders = new() { Shapes = [new() { IsTrigger = true, BoxSize = new(1, 0.5f, 0.8f), Offset = new(0, 0.5f, 0) }] } })));

    [PhysXFact]
    public void Shapes_on_a_node_and_below_it_make_one_body_and_hits_name_them()
    {
        Floor();
        var table = Table();
        var body = App.GetBody(table)!;
        Assert.Equal(["Top", "Left", "Legs", "Space"], body.Colliders.Select(collider => collider.Name));
        Assert.Equal(100 * (0.2f + 2 * 0.095f), body.Mass, 0.01f);
        Run(1);
        Assert.InRange(MathF.Abs(table.WorldMatrix.Translation.Y), 0, 0.02f); // Stands on its legs.

        Assert.True(App.Physics.Raycast(new Ray(new(0, 3, 0), -Vector3.UnitY), 5, out var top));
        Assert.Equal((table, "Top", 1.05f), (top.Body.Tag, top.ColliderName, MathF.Round(top.Point.Y, 2)));
        Assert.True(App.Physics.Raycast(new Ray(new(-3, 0.5f, 0), Vector3.UnitX), 5, out var left));
        Assert.Equal(("Left", "Legs"), (left.ColliderName, left.Collider!.Node!.Name));
        Assert.True(App.Physics.SphereCast(new(3, 0.5f, 0), 0.1f, -Vector3.UnitX, 5, out var right));
        Assert.Equal("Legs", right.ColliderName);

        List<PhysicsCollider> near = [];
        Assert.Equal(2, App.Physics.OverlapSphereColliders(new(-0.9f, 0.95f, 0), 0.1f, near));
        Assert.Equal(["Left", "Top"], near.Select(collider => collider.Name).Order());
        List<PhysicsBody> bodies = [];
        Assert.Equal(1, App.Physics.OverlapSphere(new(-0.9f, 0.95f, 0), 0.1f, bodies));
        Assert.Same(body.FindCollider("Top"), near.Single(collider => collider.Name == "Top"));
    }

    [PhysXFact]
    public void Contacts_say_which_shape_touches_and_only_the_trigger_shape_is_one()
    {
        Floor();
        var table = Table();
        var ball = Ball(new(0, 1.4f, 0));
        var (onBall, onTable) = (App.AddBehaviour<Listener>(ball), App.AddBehaviour<Listener>(table));
        Run(1);
        Assert.Equal(("Top", "Ball"), (onBall.Last!.Collider, onBall.Last.OwnCollider));
        Assert.All(onBall.Last.Contacts, contact => Assert.Equal("Top", contact.Collider));
        var landing = onTable.Entered.Single(collision => collision.Other == ball);
        Assert.Equal(("Ball", "Top"), (landing.Collider, landing.OwnCollider));
        Assert.Empty(onBall.Triggers);

        App.GetBody(ball)!.SetPose(new(0, 0.5f, 0), Quaternion.Identity);
        Run(0.1f);
        Assert.Equal(["enter Table"], onBall.Triggers);
        Assert.Equal(["enter Ball"], onTable.Triggers);
    }

    [PhysXFact]
    public void Mass_and_the_centre_of_mass_follow_the_shapes()
    {
        var table = Table(new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.None, Density = 100, GravityScale = 0 });
        var body = App.GetBody(table)!;
        var (mass, inertia) = (body.Mass, body.InertiaTensor!.Value);
        Assert.Equal(0, body.CenterOfMass.X, 0.001f);

        body.FindCollider("Left")!.Enabled = false;
        Assert.Equal(mass - 9.5f, body.Mass, 0.01f);
        Assert.InRange(body.CenterOfMass.X, 0.1f, 0.5f);
        Assert.False(App.Physics.Raycast(new Ray(new(-3, 0.5f, 0), Vector3.UnitX), 2.5f, out _));
        body.FindCollider("Left")!.Enabled = true;
        Assert.Equal(mass, body.Mass, 0.01f);

        var added = body.AddCollider(new ColliderSettings { Name = "Vase", Shape = BodyShape.Sphere, Radius = 0.2f, Offset = new(0, 1.3f, 0) });
        Assert.Equal(mass + 100 * 4f / 3 * MathF.PI * 0.008f, body.Mass, 0.01f);
        added.Destroy();
        Assert.Equal(mass, body.Mass, 0.01f);
        Assert.Null(body.FindCollider("Vase"));

        // An explicit mass stays, and the inertia still follows.
        body.Mass = 10;
        body.FindCollider("Top")!.Shape = new ColliderShape.Box(new(4, 0.1f, 1));
        Assert.Equal(10, body.Mass, 0.001f);
        Assert.True(body.InertiaTensor!.Value.Y > inertia.Y * 10 / mass);
    }

    [PhysXFact]
    public void Scripts_change_the_components_and_nodes_of_a_running_body()
    {
        var table = Table(new() { Shape = BodyShape.None });
        var body = App.GetBody(table)!;
        var top = body.FindCollider("Top")!;
        var legs = table.Children[0];

        // The handle survives a change of its settings.
        table.Components = table.Components! with { Colliders = new() { Shapes = [table.Components.Colliders!.Shapes[0] with { Offset = new(0, 2, 0) }] } };
        Run(Frame);
        Assert.Same(top, body.FindCollider("Top"));
        Assert.True(App.Physics.Raycast(new Ray(new(0, 5, 0), -Vector3.UnitY), 5, out var high));
        Assert.Equal(2.05f, high.Point.Y, 0.001f);

        // A node below moves its shapes, and takes them along when it leaves.
        legs.Transform.Position += new Vector3(0, 0, 5);
        Run(Frame);
        Assert.True(App.Physics.Raycast(new Ray(new(-0.9f, 5, 5), -Vector3.UnitY), 9, out var moved));
        Assert.Equal("Left", moved.ColliderName);
        App.Destroy(legs);
        Run(Frame);
        Assert.Equal(["Top", "Space"], body.Colliders.Select(collider => collider.Name));

        // A new node joins; one with a body of its own does not.
        App.Spawn(Make("Shelf", new() { Colliders = new() }, new(5, 0, 0)), table);
        App.Spawn(Make("Cup", new() { Body = new() { Shape = BodyShape.Sphere }, Colliders = new() }, new(9, 0, 0)), table);
        Run(Frame);
        Assert.Equal(["Top", "Space", "Shelf"], body.Colliders.Select(collider => collider.Name));
        Assert.Equal(2, App.GetBody(table.Children.Single(node => node.Name == "Cup"))!.Colliders.Count);

        table.Components = table.Components with { Colliders = null };
        Run(Frame);
        Assert.Null(body.FindCollider("Top"));
        Assert.True(top.IsDestroyed);
    }

    [PhysXFact]
    public void Each_shape_has_its_own_material_and_layer()
    {
        var bench = App.Spawn(Make("Bench", new()
        {
            Body = new() { Layer = 2, BoxSize = Vector3.One },
            Colliders = new()
            {
                Shapes = [new() { Name = "Ice", Offset = new(2, 0, 0), StaticFriction = 0, DynamicFriction = 0.01f }, new() { Name = "Glass", Offset = new(4, 0, 0), Layer = 5, Surface = "Glass" }],
            },
        }));
        App.Surfaces.Types.Register("Glass", new() { Tag = "Fragile" });
        var body = App.GetBody(bench)!;
        Assert.Equal((0.6f, 0.01f), (body.Colliders[0].Material.StaticFriction, body.FindCollider("Ice")!.Material.DynamicFriction));

        Assert.False(Down(4, 1u << 2, out _));
        Assert.True(Down(4, 1u << 5, out var glass));
        Assert.Equal(("Glass", "Fragile"), (glass.ColliderName, glass.Surface!.Tag));
        body.Layer = 3; // The shapes without a layer of their own follow.
        Assert.True(Down(2, 1u << 3, out _));
        Assert.True(Down(4, 1u << 5, out _));
        body.FindCollider("Glass")!.Layer = null;
        Assert.True(Down(4, 1u << 3, out _));

        // What falls on a shape whose layer it ignores passes.
        App.Physics.SetLayerCollision(0, 6, false);
        body.FindCollider("Glass")!.Layer = 6;
        var (stays, falls) = (Ball(new(2, 1, 0)), Ball(new(4, 1, 0)));
        Run(1);
        Assert.InRange(stays.Transform.Position.Y, 0.5f, 0.7f);
        Assert.True(falls.Transform.Position.Y < -1);

        bool Down(float x, uint layers, out RaycastHit hit) =>
            App.Physics.Raycast(new Ray(new(x, 3, 0), -Vector3.UnitY), 5, out hit, new QueryFilter { LayerMask = layers });
    }

    [PhysXFact]
    public void A_shape_that_goes_off_wakes_what_rests_on_it()
    {
        var shelf = App.Spawn(Make("Shelf", new() { Body = new() { Shape = BodyShape.None }, Colliders = new() { Shapes = [new() { Name = "Board", BoxSize = new(2, 0.2f, 2) }] } }));
        var ball = Ball(new(0, 0.2f, 0));
        var listener = App.AddBehaviour<Listener>(ball);
        Run(3);
        Assert.True(App.GetBody(ball)!.IsSleeping);
        App.GetBody(shelf)!.FindCollider("Board")!.Enabled = false;
        Run(1);
        Assert.True(ball.Transform.Position.Y < -2);
        Assert.Equal(1, listener.Exits);
    }

    [PhysXFact]
    public void A_ball_rests_inside_a_decomposed_bowl_that_moves()
    {
        Floor();
        var bowl = App.Spawn(Bowl("Bowl", new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.ConvexPieces, Density = 700, Decomposition = new() { MaxHulls = 24 } }));
        var filled = App.Spawn(Bowl("Filled", new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.ConvexMesh, Density = 700 }, x: 4));
        var body = App.GetBody(bowl)!;
        Assert.Single(body.Colliders);
        Assert.InRange(body.Mass, 700 * 0.6f, 700 * 1.1f); // Its wall weighs, not the space inside.
        Assert.True(App.GetBody(filled)!.Mass > 700 * 1.7f);

        var (inside, onTop) = (Ball(new(0.2f, 1.3f, 0), 0.15f), Ball(new(4, 1.3f, 0), 0.15f));
        var (heard, triggers) = (App.AddBehaviour<Listener>(inside), new List<string>());
        App.Physics.TriggerEntered += e => triggers.Add($"{e.Trigger.Name} {e.Other.Name}");
        App.Physics.TriggerExited += e => triggers.Add($"left {e.Trigger.Name} {e.Other.Name}");
        Run(4);
        var at = inside.Transform.Position - bowl.Transform.Position;
        Assert.InRange(at.Y, 0.2f, 0.5f);
        Assert.InRange(new Vector2(at.X, at.Z).Length(), 0, 0.5f);
        Assert.InRange(App.GetBody(inside)!.LinearVelocity.Length(), 0, 0.05f);
        Assert.Single(heard.Entered);
        Assert.Equal("Bowl", heard.Last!.Collider);
        Assert.False(MathF.Abs((onTop.Transform.Position - filled.Transform.Position).Y) < 0.9f && onTop.Transform.Position.Y > 0.5f);

        List<RaycastHit> hits = [];
        Assert.Equal(1, App.Physics.RaycastAll(new Ray(bowl.Transform.Position + new Vector3(-2, 0.7f, 0), Vector3.UnitX), 4, hits, new QueryFilter { Ignore = App.GetBody(inside) }));
        Assert.Equal("Bowl", hits[0].ColliderName);

        // As a trigger it still counts as one shape.
        body.IsKinematic = true;
        body.Colliders[0].IsTrigger = true;
        Run(0.2f);
        Assert.Equal(["Bowl Ball", "Bowl Floor"], triggers.Order());
        Assert.Equal(["enter Bowl"], heard.Triggers.Take(1));
    }

    /// <summary>A kinematic body whose child carries a split bowl, with a still ball inside it and a list of what triggers say.</summary>
    private (Node Bowl, PhysicsCollider Trigger, Node Ball, List<string> Heard) BowlOfTriggers()
    {
        var child = Bowl("Bowl", null!);
        child.Components = child.Components! with { Colliders = new() { Shapes = [new() { Shape = BodyShape.ConvexPieces, IsTrigger = true }] } };
        var owner = App.Spawn(Make("Owner", new() { Body = new() { Motion = BodyMotion.Kinematic, Shape = BodyShape.None } }, default, child));
        // Wide enough to touch several pieces at once.
        var ball = App.Spawn(Make("Ball", new() { Body = new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Radius = 0.95f, GravityScale = 0 } }, new(0, 1, 0)));
        List<string> heard = [];
        App.Physics.TriggerEntered += e => heard.Add($"enter {e.Other.Name}");
        App.Physics.TriggerExited += e => heard.Add($"exit {e.Other.Name}");
        Run(0.1f);
        var trigger = App.GetBody(owner)!.Colliders[0];
        Assert.True(trigger.Natives.Length > 2);
        return (child, trigger, ball, heard);
    }

    [PhysXFact]
    public void A_child_that_turns_keeps_its_shape_and_what_it_overlaps()
    {
        var (bowl, trigger, _, heard) = BowlOfTriggers();
        var shape = trigger.Shape;
        for (var frame = 1; frame <= 120; frame++)
        {
            bowl.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.Normalize(new(0.2f, 1, 0.1f)), frame * 0.037f);
            Run(Frame);
        }
        Assert.Same(shape, trigger.Shape);
        Assert.Equal(["enter Ball"], heard);

        // A change of size, however slow, still arrives.
        for (var step = 1; step <= 300; step++)
        {
            bowl.Transform.Scale = new(1 + step * 0.00005f);
            Run(Frame);
        }
        Assert.NotSame(shape, trigger.Shape);
    }

    [PhysXFact]
    public void A_split_trigger_that_goes_off_ends_its_overlap_once()
    {
        var (_, trigger, _, heard) = BowlOfTriggers();
        trigger.Enabled = false;
        Run(0.1f);
        Assert.Equal(["enter Ball", "exit Ball"], heard);
        trigger.Enabled = true;
        Run(0.1f);
        Assert.Equal(["enter Ball", "exit Ball", "enter Ball"], heard);
        trigger.IsTrigger = false;
        Run(0.1f);
        trigger.IsTrigger = true;
        Run(0.1f);
        Assert.Equal(heard.Count(line => line.StartsWith("enter", StringComparison.Ordinal)), heard.Count(line => line.StartsWith("exit", StringComparison.Ordinal)) + App.Physics.OverlappingPieces);
    }

    [PhysXFact]
    public void A_split_body_destroyed_inside_a_trigger_is_forgotten()
    {
        var (_, _, ball, _) = BowlOfTriggers();
        Assert.Equal(1, App.Physics.OverlappingPieces);
        App.GetBody(ball)!.Destroy();
        Run(0.1f);
        Assert.Equal(0, App.Physics.OverlappingPieces);
    }

    [PhysXFact]
    public void A_skewed_shape_is_reported_once_and_comes_back()
    {
        var arm = Make("Arm", new() { Colliders = new() { Shapes = [new() { BoxSize = new(1, 0.2f, 0.2f) }] } });
        var wide = Make("Wide", null, default, arm);
        wide.Transform.Scale = new(2, 1, 1);
        var owner = App.Spawn(Make("Owner", new() { Body = new() { Motion = BodyMotion.Kinematic, Shape = BodyShape.None } }, default, wide));
        List<string> lines = [];
        void Hear(LogLevel level, string text, LogContext context) { if (text.Contains("'Arm'", StringComparison.Ordinal)) lines.Add(text); }
        Log.Traced += Hear;
        try
        {
            for (var frame = 1; frame <= 30; frame++)
            {
                arm.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, frame * 0.02f);
                Run(Frame);
            }
        }
        finally { Log.Traced -= Hear; }
        Assert.Single(lines);
        Assert.Empty(App.GetBody(owner)!.Colliders);
        arm.Transform.Rotation = Quaternion.Identity;
        Run(Frame);
        Assert.Single(App.GetBody(owner)!.Colliders);
    }

    [PhysXFact]
    public void Bodies_without_colliders_cost_no_garbage_when_a_component_changes()
    {
        for (var index = 0; index < 200; index++) App.Spawn(Make("Block", new() { Body = new() }, new(index * 2, 0, 0), Make("Child", null)));
        var other = App.Spawn(Make("Other", new()));
        Run(0.1f);
        var before = Measure(changes: false);
        var after = Measure(changes: true);
        Assert.InRange(after - before, long.MinValue, 60 * 2048);

        long Measure(bool changes)
        {
            var start = GC.GetAllocatedBytesForCurrentThread();
            for (var frame = 0; frame < 60; frame++)
            {
                if (changes) other.Components = other.Components! with { };
                Run(Frame);
            }
            return GC.GetAllocatedBytesForCurrentThread() - start;
        }
    }

    private static Node Bowl(string name, BodySettings body, float x = 0)
    {
        var node = Make(name, new() { Body = body }, new(x, 0.01f, 0));
        node.AddMeshRenderer(new Mesh(null, ConvexDecompositionTests.Bowl(around: 32, down: 10), MeshUsage.Static));
        return node;
    }

    [PhysXFact]
    public void A_character_pushes_a_compound_once()
    {
        var speeds = new List<float>();
        foreach (var parts in new[] { 1, 4 })
        {
            using var world = new PhysicsWorld(new() { Gravity = default });
            var body = world.CreateCompound(default);
            // The same box, whole or in slices.
            for (var i = 0; i < parts; i++) body.AddCollider(new ColliderShape.Box(new(1, 1f / parts, 1)), new(0, (i + 0.5f) / parts - 0.5f, 0));
            body.Mass = 5;
            world.PushCharacterContacts(new(-0.75f, 0, 0), 0.3f, 0.3f, new(2, 0, 0), 100, 100);
            world.Advance(0.02f);
            speeds.Add(body.LinearVelocity.X);
        }
        Assert.Equal(speeds[0], speeds[1], 0.001f);
        Assert.Equal(2, speeds[0], 0.01f);
    }

    [PhysXFact]
    public void Nothing_native_outlives_the_shapes()
    {
        var before = PhysicsWorld.LiveNativeObjects;
        using (var world = new PhysicsWorld())
        {
            var materials = world.MaterialCount;
            var body = world.CreateCompound(default);
            for (var i = 0; i < 3; i++) body.AddCollider(new ColliderSettings { Name = $"{i}", Offset = new(i, 0, 0) });
            body.FindCollider("1")!.Destroy();
            Assert.Equal(materials + 2, world.MaterialCount);
            body.Destroy();
            Assert.Equal(materials, world.MaterialCount);
            Assert.Throws<ArgumentException>(() => world.CreateCompound(default).AddCollider(new ColliderSettings { Shape = BodyShape.None }));
            Assert.Throws<InvalidOperationException>(() => world.CreateCompound(default).AddCollider(new ColliderSettings { Shape = BodyShape.ConvexPieces }));
        }
        Assert.Equal(before, PhysicsWorld.LiveNativeObjects);
    }

    [Fact]
    public void Scenes_keep_the_shapes_and_an_old_body_reads_and_writes_as_before()
    {
        var root = new Node("Root");
        root.Add(Make("Chair", new() { Body = new() { Shape = BodyShape.None, Density = 50 }, Colliders = new() { Shapes = [new() { Name = "Seat", Layer = 4, Decomposition = new() { MaxHulls = 7 } }] } }));
        root.Add(Make("Crate", new() { Body = new() { Motion = BodyMotion.Dynamic } }));
        var json = SceneSerializer.Save(new Scene { Root = { Name = "x" } });
        Assert.DoesNotContain("colliders", json);
        var scene = new Scene();
        foreach (var child in root.Children.ToArray()) scene.Root.Add(child);
        json = SceneSerializer.Save(scene);
        var crate = System.Text.Json.Nodes.JsonNode.Parse(json)!["root"]!["children"]![1]!["components"]!["body"]!.AsObject();
        Assert.True(crate.ContainsKey("mass"));
        Assert.False(crate.ContainsKey("density") || crate.ContainsKey("decomposition"));
        var read = SceneSerializer.Load(json, _ => null, _ => null);
        var chair = read.Root.Children.Single(node => node.Name == "Chair").Components!;
        Assert.Equal((BodyShape.None, 50f), (chair.Body!.Shape, chair.Body.Density));
        Assert.Equal(("Seat", 4, 7), (chair.Colliders!.Shapes[0].Name, chair.Colliders.Shapes[0].Layer, chair.Colliders.Shapes[0].Decomposition!.MaxHulls));
    }
}
