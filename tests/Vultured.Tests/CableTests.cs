using System.Numerics;
using Vultured.Physics;
using Vultured.Physics2D;

namespace Vultured.Tests;

/// <summary>Cables that hang, pull, wind in, break and are cut, changed from scripts.</summary>
[Collection("Physics")]
public sealed class CableTests
{
    private const float G = 9.81f;

    /// <summary>The example script: hangs a load on a rope, winds it up, and lets it go.</summary>
    private sealed class Crane : Behaviour
    {
        public Node Load = null!;
        public Cable Rope = null!;

        public override void Start()
        {
            var rope = Scene.CreateCable("Rope", Node.WorldMatrix.Translation, Load.WorldMatrix.Translation + new Vector3(0, 0.5f, 0), new() { Slack = 0 });
            Rope = App.GetCable(rope)!;
            Rope.Attach(CableEnd.Start, Node);
            Rope.Attach(CableEnd.End, Load, new(0, 0.5f, 0));
        }

        public void WindTo(float length) => Rope.Length = length;
        public Node? Cut() => Rope.Cut(0.5f);
    }

    private static Crane Hang(ForceStage stage, float mass = 100)
    {
        var post = stage.Scene.Root.Add(new Node("Post"));
        post.Transform.Position = new(0, 5, 0);
        var crate = stage.Crate(new(0, 1.5f, 0), mass);
        return stage.App.AddBehaviour<Crane>(post, crane => crane.Load = crate);
    }

    [PhysXFact]
    public void A_rope_holds_a_heavy_crate_without_stretching_and_reads_its_weight()
    {
        using var stage = new ForceStage();
        var crane = Hang(stage);
        stage.Run(3);
        // 3 m of rope from the post to the top of the crate.
        Assert.Equal(1.5f, crane.Load.WorldMatrix.Translation.Y, 0.02f);
        Assert.InRange(crane.Rope.CurrentLength, 2.99f, 3.02f);
        Assert.Equal(100 * G, crane.Rope.EndTension.End, 100 * G * 0.03f);
        // The rope's own 1.5 kg hang from the top.
        Assert.InRange(crane.Rope.EndTension.Start - crane.Rope.EndTension.End, 0.8f * 1.5f * G, 1.2f * 1.5f * G);
        Assert.True(stage.Body(crane.Load).LinearVelocity.Length() < 0.01f);
    }

    [PhysXFact]
    public void A_crate_on_a_rope_falls_asleep_and_the_winch_wakes_it()
    {
        using var stage = new ForceStage();
        var crane = Hang(stage, 20);
        stage.Run(6);
        Assert.True(stage.Body(crane.Load).IsSleeping);
        crane.WindTo(2);
        stage.Run(2);
        Assert.Equal(2.5f, crane.Load.WorldMatrix.Translation.Y, 0.03f);
        Assert.Equal(2, crane.Rope.Length);
    }

    [PhysXFact]
    public void A_short_light_rope_keeps_its_length_under_a_heavy_load()
    {
        using var stage = new ForceStage();
        var crane = Hang(stage, 60);
        stage.Run(1);
        // Links of 5 cm and 25 g that hold 60 kg.
        crane.Rope.ReelSpeed = 1;
        crane.WindTo(0.8f);
        stage.Run(6);
        Assert.InRange(crane.Rope.CurrentLength, 0.79f, 0.82f);
        Assert.Equal(3.7f, crane.Load.WorldMatrix.Translation.Y, 0.03f);
        Assert.Equal(60 * G, crane.Rope.EndTension.End, 60 * G * 0.05f);
    }

    [PhysXFact]
    public void A_tight_rope_let_out_over_a_bar_comes_to_lie_on_it()
    {
        using var stage = new ForceStage();
        stage.Add("Bar", new() { Body = new() { BoxSize = new(0.3f, 0.3f, 2) } }, new(0, 1, 0));
        var cable = stage.App.GetCable(stage.Scene.CreateCable("Rope", new(-1, 2, 0), new(1, 2, 0), new() { Slack = 0, Segments = 24 }))!;
        cable.Length = 3.5f;
        stage.Run(4);
        Assert.InRange(cable.CurrentLength, 3.45f, 3.55f);
        Assert.InRange(cable.Points[cable.NearestPoint(new(0, 1.15f, 0), out _)].Y, 1.15f, 1.21f);
    }

    [PhysXFact]
    public void A_cut_drops_the_crate_and_leaves_two_ropes()
    {
        using var stage = new ForceStage();
        stage.Floor();
        var crane = Hang(stage);
        stage.Run(1);
        var other = stage.App.GetCable(crane.Cut()!)!;
        Assert.Equal(1.5f, crane.Rope.Length, 0.01f);
        Assert.Equal(1.5f, other.Length, 0.01f);
        Assert.Equal(8, other.Settings.Segments);
        stage.Run(2);
        Assert.Equal(0.5f, crane.Load.WorldMatrix.Translation.Y, 0.02f);
        // One half hangs from the post, the other lies with the crate.
        Assert.Equal(3.5f, crane.Rope.Points[^1].Y, 0.05f);
        Assert.True(other.Points[0].Y < 1.2f, $"{other.Points[0]}");
        Assert.All(other.Points.ToArray(), point => Assert.True(point.Y > 0.02f, $"{point} is in the floor"));
    }

    [PhysXFact]
    public void Letting_go_drops_the_crate_and_attaching_again_catches_it()
    {
        using var stage = new ForceStage();
        var crane = Hang(stage, 10);
        stage.Run(0.5f);
        crane.Rope.Detach(CableEnd.End);
        stage.Run(0.3f);
        Assert.InRange(crane.Load.WorldMatrix.Translation.Y, 0.9f, 1.2f);
        crane.Rope.Attach(CableEnd.End, crane.Load, new(0, 0.5f, 0));
        stage.Run(4);
        Assert.Equal(1.5f, crane.Load.WorldMatrix.Translation.Y, 0.1f);
    }

    [PhysXFact]
    public void A_rope_breaks_over_its_tension_and_says_so()
    {
        using var stage = new ForceStage();
        var crane = Hang(stage, 50);
        crane.Rope.Settings = crane.Rope.Settings with { BreakTension = 700 };
        Node? piece = null;
        crane.Rope.Broken += other => piece = other;
        stage.Run(1);
        Assert.Null(piece);
        stage.Body(crane.Load).Mass = 90;
        stage.Body(crane.Load).WakeUp();
        stage.Run(1);
        Assert.NotNull(piece);
        Assert.True(crane.Load.WorldMatrix.Translation.Y < 0);
    }

    [PhysXFact]
    public void A_tow_cable_pulls_the_body_behind_only_once_it_is_taut()
    {
        using var stage = new ForceStage();
        var (front, back) = (stage.Crate(new(0, 0, 0), 20, gravityScale: 0), stage.Crate(new(-4, 0, 0), 20, gravityScale: 0));
        var tow = stage.Scene.CreateCable("Tow", new(-3.5f, 0, 0), new(-0.5f, 0, 0), new()
        {
            StartNode = back.Id.ToString(), StartOffset = new(0.5f, 0, 0), EndNode = front.Id.ToString(), EndNodeOffset = new(-0.5f, 0, 0), Length = 4, MassPerMeter = 0.1f,
        });
        stage.Run(0.1f);
        stage.Body(front).LinearVelocity = new(2, 0, 0);
        stage.Run(0.3f);
        Assert.True(MathF.Abs(stage.Body(back).LinearVelocity.X) < 0.1f);
        stage.Run(3);
        // Both weigh the same and end up sharing the speed.
        Assert.InRange(stage.Body(back).LinearVelocity.X, 0.3f, 1.7f);
        Assert.Equal(2, stage.Body(back).LinearVelocity.X + stage.Body(front).LinearVelocity.X, 0.1f);
        Assert.True(front.WorldMatrix.Translation.X - back.WorldMatrix.Translation.X < 5.1f);
        Assert.NotNull(stage.App.GetCable(tow));
    }

    [PhysXFact]
    public void Two_ropes_share_a_weight()
    {
        using var stage = new ForceStage();
        var crate = stage.Crate(new(0, 0, 0), 40);
        var ropes = new[] { -0.4f, 0.4f }.Select(x => stage.App.GetCable(stage.Scene.CreateCable("Rope", new(x, 3, 0), new(x, 0.5f, 0), new()
        {
            EndNode = crate.Id.ToString(), EndNodeOffset = new(x, 0.5f, 0), Slack = 0,
        }))!).ToArray();
        stage.Run(3);
        Assert.Equal(0, crate.WorldMatrix.Translation.Y, 0.02f);
        foreach (var rope in ropes) Assert.Equal(20 * G, rope.EndTension.End, 20 * G * 0.05f);
    }

    [PhysXFact]
    public void A_loose_rope_lies_over_a_beam_and_misses_layers_it_does_not_meet()
    {
        using var stage = new ForceStage();
        var beam = stage.Add("Beam", new() { Body = new() { BoxSize = new(0.6f, 0.4f, 4), Layer = 3 } });
        Cable Drop(uint layers, float z) => stage.App.GetCable(stage.Scene.CreateCable("Rope", new(-1, 0.6f, z), new(1, 0.6f, z), new()
        {
            Length = 2, Segments = 24, LayerMask = layers, Friction = 1,
        }))!;
        var (caught, missed) = (Drop(uint.MaxValue, 0), Drop(~(1u << 3), 1));
        stage.Run(0.1f);
        caught.Detach(CableEnd.End);
        missed.Detach(CableEnd.End);
        stage.Run(3);
        Assert.Contains(caught.Points.ToArray(), point => point.X > 0 && point.Y > 0.2f);
        Assert.DoesNotContain(missed.Points.ToArray(), point => point.X > 0 && point.Y > 0.2f);
        Assert.DoesNotContain(caught.Points.ToArray(), point => MathF.Abs(point.X) < 0.28f && MathF.Abs(point.Y) < 0.18f);
        Assert.NotNull(beam);
    }

    [PhysXFact]
    public void Pins_hold_joints_and_a_joint_on_a_body_pulls_it()
    {
        using var stage = new ForceStage();
        var crate = stage.Crate(new(1.5f, -1, 0), 5);
        var cable = stage.App.GetCable(stage.Scene.CreateCable("Line", Vector3.Zero, new(3, 0, 0), new() { Length = 5, Segments = 20 }))!;
        stage.Run(0.1f);
        cable.Pin(5, new Vector3(0.5f, 1, 0));
        cable.Pin(10, crate, new(0, 0.5f, 0));
        stage.Run(3);
        Assert.Equal(new Vector3(0.5f, 1, 0), cable.Points[5]);
        Assert.True(cable.IsPinned(5));
        var held = crate.WorldMatrix.Translation.Y;
        Assert.InRange(held, -3, 0);
        Assert.True(cable.Unpin(10));
        Assert.False(cable.Unpin(10));
        stage.Run(0.5f);
        Assert.True(crate.WorldMatrix.Translation.Y < held - 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => cable.Pin(0));
    }

    [Fact]
    public void Wind_leans_a_hanging_cable()
    {
        using var stage = new ForceStage();
        Cable Line(float x, CableSettings settings) => stage.App.GetCable(stage.Scene.CreateCable("Line", new(x, 0, 0), new(x, -2, 0), settings with { EndFree = true, MassPerMeter = 0.05f, Slack = 0 }))!;
        var (still, own, scene) = (Line(0, new() { WindInfluence = 0 }), Line(5, new() { Wind = new(0, 0, 8), WindInfluence = 0 }), Line(10, new() { GlobalWind = true }));
        scene.Air = new Breeze(new(0, 0, -8));
        stage.Run(4);
        Assert.Equal(0, still.Points[^1].Z, 1e-3f);
        Assert.InRange(own.Points[^1].Z, 0.3f, 2);
        Assert.InRange(scene.Points[^1].Z, -2, -0.3f);
    }

    private sealed class Breeze(Vector3 air) : IWind
    {
        public Vector3 At(Vector3 position, uint layers, bool global) => global ? air : Vector3.Zero;
    }

    [Fact]
    public void A_cable_in_2D_holds_a_2D_body_and_stays_in_its_plane()
    {
        using var stage = new ForceStage();
        var crate = stage.Add("Crate", new() { RigidBody2D = new() { Motion = BodyMotion.Dynamic, Mass = 10 } }, new(0, -3, 0));
        var cable = stage.App.GetCable(stage.Scene.CreateCable("Rope", new(0, 0, 0.5f), new(0, -3, 0.5f), new() { In2D = true, EndNode = crate.Id.ToString(), Slack = 0 }))!;
        stage.Run(3);
        Assert.Equal(-3, crate.WorldMatrix.Translation.Y, 0.02f);
        Assert.Equal(10 * G, cable.EndTension.End, 5f);
        Assert.All(cable.Points.ToArray(), point => Assert.Equal(0.5f, point.Z, 1e-4f));
        cable.Detach(CableEnd.End);
        stage.Run(1);
        Assert.True(crate.WorldMatrix.Translation.Y < -5);
    }

    [Fact]
    public void A_cable_in_2D_lies_on_2D_colliders()
    {
        using var stage = new ForceStage();
        stage.Add("Ground", new() { RigidBody2D = new() { Motion = BodyMotion.Static, Colliders = [new() { Size = new(10, 1) }] } }, new(0, -0.5f, 0));
        var cable = stage.App.GetCable(stage.Scene.CreateCable("Rope", new(-1, 1, 0), new(1, 1, 0), new() { In2D = true, StartFree = true, EndFree = true, Slack = 0, Radius = 0.05f }))!;
        stage.Run(3);
        Assert.All(cable.Points.ToArray(), point => Assert.InRange(point.Y, 0.045f, 0.1f));
    }

    [Fact]
    public void Without_a_3D_world_a_cable_meets_the_bodies_where_their_nodes_are()
    {
        // What the web player runs.
        var scene = new Scene();
        var shelf = scene.Root.Add(new Node("Shelf") { Components = new() { Body = new() { BoxSize = new(4, 1, 4), Offset = new(0, -0.5f, 0) } } });
        var post = scene.Root.Add(new Node("Post") { Components = new() { Body = new() { BoxSize = Vector3.One } } });
        post.Transform.Position = new(0, 2, 0);
        var node = scene.CreateCable("Rope", new(0, 2, 0), new(1.9f, 2, 0), new() { StartNode = post.Id.ToString(), Length = 3, Radius = 0.05f });
        using var stage = new ForceStage();
        scene.Cables.ConnectToNodes(stage.App);
        scene.Cables.Step(1f / 60);
        var cable = node.Runtime.Cable!;
        cable.Detach(CableEnd.End);
        for (var step = 0; step < 240; step++) scene.Cables.Step(1f / 60);
        Assert.Equal(new Vector3(0, 2, 0), cable.Points[0]);
        Assert.InRange(cable.Points[^1].Y, 0.045f, 0.06f);
        shelf.Transform.Position = new(0, 0.5f, 0);
        for (var step = 0; step < 240; step++) scene.Cables.Step(1f / 60);
        Assert.InRange(cable.Points[^1].Y, 0.545f, 0.56f);
    }

    [Fact]
    public void A_static_cable_hangs_in_a_catenary_and_is_drawn_once()
    {
        using var stage = new ForceStage();
        var node = stage.Scene.CreateCable("Wire", new(0, 3, 0), new(4, 2, 0), new() { Mode = CableMode.Static, Length = 5, Segments = 40 });
        var cable = stage.App.GetCable(node)!;
        stage.Run(0.2f);
        Assert.False(cable.IsSimulated);
        Assert.Equal(5, cable.CurrentLength, 0.01f);
        Assert.Equal(new Vector3(0, 3, 0), cable.Points[0]);
        Assert.Equal(new Vector3(4, 2, 0), cable.Points[^1]);
        Assert.True(cable.Points.ToArray().Min(point => point.Y) < 1.4f);

        var mesh = cable.Draw(1)!;
        var version = mesh.VertexVersion;
        stage.Run(0.2f);
        Assert.Same(mesh, cable.Draw(0.5f));
        Assert.Equal(version, mesh.VertexVersion);
        cable.Length = 6;
        cable.Draw(1);
        Assert.NotEqual(version, mesh.VertexVersion);
        Assert.Equal(6, cable.CurrentLength, 0.01f);
    }

    [Fact]
    public void A_simulated_cable_settles_where_the_static_one_hangs()
    {
        using var stage = new ForceStage();
        var settings = new CableSettings { Length = 5, Segments = 32 };
        var wire = stage.App.GetCable(stage.Scene.CreateCable("Wire", new(0, 3, 0), new(4, 2, 0), settings with { Mode = CableMode.Static }))!;
        var rope = stage.App.GetCable(stage.Scene.CreateCable("Rope", new(0, 3, 0), new(4, 2, 0), settings))!;
        stage.Run(6);
        for (var index = 0; index <= 32; index++) Assert.True(Vector3.Distance(wire.Points[index], rope.Points[index]) < 0.03f, $"{index}: {wire.Points[index]} {rope.Points[index]}");
    }

    [Theory]
    [InlineData(0, 0, 3)]
    [InlineData(0, -2, 3)]
    [InlineData(3, 0, 3.0001f)]
    [InlineData(3, 0, 300)]
    [InlineData(3, 2.9f, 4.4f)]
    [InlineData(5, 0, 4)]
    public void The_resting_curve_has_the_length_of_the_cable_or_reaches_its_end(float across, float drop, float length)
    {
        var points = new Vector3[2001];
        CableShape.Hang(Vector3.Zero, new(0, drop, across), length, points);
        var sum = 0f;
        for (var index = 1; index < points.Length; index++) sum += Vector3.Distance(points[index - 1], points[index]);
        Assert.Equal(MathF.Max(length, new Vector2(across, drop).Length()), sum, length * 0.002f);
        Assert.Equal(new Vector3(0, drop, across), points[^1]);
        Assert.All(points, point => Assert.True(float.IsFinite(point.LengthSquared())));
    }

    [Fact]
    public void The_tube_is_closed_faces_out_and_repeats_its_texture_along_the_length()
    {
        var centers = new Vector3[] { new(0, 0, 0), new(1, 0, 0), new(1.5f, 1, 0), new(1.5f, 2, 1) };
        const int sides = 6;
        var vertices = new Vertex[CableShape.VertexCount(centers.Length, sides)];
        var side = Vector3.UnitZ;
        CableShape.Tube(centers, 0.1f, sides, 8, ref side, vertices);
        var indices = CableShape.Indices(centers.Length, sides);
        for (var index = 0; index < indices.Length; index += 3)
        {
            var (a, b, c) = (vertices[indices[index]], vertices[indices[index + 1]], vertices[indices[index + 2]]);
            Assert.True(Vector3.Dot(Vector3.Cross(b.Position - a.Position, c.Position - a.Position), a.Normal + b.Normal + c.Normal) > 0, $"triangle {index / 3} faces in");
        }
        Assert.All(vertices, vertex =>
        {
            Assert.Equal(1, vertex.Normal.Length(), 1e-4f);
            var tangent = new Vector3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z);
            Assert.Equal(1, tangent.Length(), 1e-4f);
            Assert.Equal(0, Vector3.Dot(tangent, vertex.Normal), 1e-4f);
        });
        Assert.Equal(8, vertices[(centers.Length - 1) * (sides + 1)].TexCoord.Y);
        // Every edge is shared by two triangles going opposite ways, once vertices in one place count as one.
        var edges = new Dictionary<(Vector3, Vector3), int>();
        for (var index = 0; index < indices.Length; index += 3)
            for (var corner = 0; corner < 3; corner++)
            {
                var edge = (Place(indices[index + corner]), Place(indices[index + (corner + 1) % 3]));
                edges[edge] = edges.GetValueOrDefault(edge) + 1;
            }
        Assert.All(edges, edge => Assert.Equal(1, edges.GetValueOrDefault((edge.Key.Item2, edge.Key.Item1))));

        Vector3 Place(uint vertex) => new(MathF.Round(vertices[vertex].Position.X, 4), MathF.Round(vertices[vertex].Position.Y, 4), MathF.Round(vertices[vertex].Position.Z, 4));
    }

    [PhysXFact]
    public void A_crate_at_rest_on_a_rope_falls_when_the_anchor_leaves_the_scene()
    {
        using var stage = new ForceStage();
        var hook = stage.Scene.Root.Add(new Node("Hook"));
        hook.Transform.Position = new(0, 5, 0);
        var crate = stage.Crate(new(0, 1.5f, 0), 40);
        var rope = stage.App.GetCable(stage.Scene.CreateCable("Rope", new(0, 5, 0), new(0, 2, 0), new() { Slack = 0, StartNode = hook.Id.ToString(), EndNode = crate.Id.ToString(), EndNodeOffset = new(0, 0.5f, 0) }))!;
        stage.Run(6);
        Assert.True(rope.IsSleeping);

        stage.App.Destroy(hook);
        stage.Run(1);
        Assert.True(crate.WorldMatrix.Translation.Y < 0, $"The crate is at {crate.WorldMatrix.Translation.Y}.");
    }

    [PhysXFact]
    public void The_last_link_breaks_from_its_end_once()
    {
        using var stage = new ForceStage();
        var rope = stage.App.GetCable(stage.Scene.CreateCable("Link", new(0, 3, 0), new(0, 2, 0), new() { Segments = 1, EndFree = true, BreakTension = 2 }))!;
        var broken = 0;
        rope.Broken += _ => broken++;
        stage.Run(2);
        Assert.Equal(1, broken);
        Assert.True(rope.Settings.StartFree);
        Assert.True(rope.Points[0].Y < 0);
    }

    [PhysXFact]
    public void A_script_told_of_a_break_may_remove_the_other_cables()
    {
        using var stage = new ForceStage();
        var nodes = new List<Node>();
        for (var index = 0; index < 2; index++)
        {
            var crate = stage.Crate(new(index * 4, 1.5f, 0), 100);
            var node = stage.Scene.CreateCable("Rope", new(index * 4, 5, 0), new(index * 4, 2, 0), new() { Slack = 0, EndNode = crate.Id.ToString(), EndNodeOffset = new(0, 0.5f, 0), BreakTension = 300 });
            nodes.Add(node);
        }
        var broken = 0;
        foreach (var node in nodes)
            stage.App.GetCable(node)!.Broken += _ =>
            {
                broken++;
                foreach (var other in nodes)
                    if (other != node) other.Components = null;
            };
        stage.Run(1);
        Assert.Equal(1, broken);
    }

    [PhysXFact]
    public void Both_halves_of_a_cut_cable_follow_the_node_that_held_it()
    {
        using var stage = new ForceStage();
        var node = stage.Scene.CreateCable("Rope", new(0, 3, 0), new(2, 3, 0), new() { Slack = 0.2f });
        stage.Run(0.1f);
        var half = stage.App.GetCable(stage.App.GetCable(node)!.Cut()!)!;
        node.Transform.Position += new Vector3(0, 2, 0);
        stage.Run(0.1f);
        Assert.Equal(new(2, 5, 0), half.Points[^1]);
    }

    [Fact]
    public void An_end_whose_node_is_missing_is_searched_again_only_after_a_change()
    {
        var scene = new Scene();
        var hook = new Node("Hook");
        hook.Transform.Position = new(0, 4, 0);
        var node = scene.CreateCable("Wire", new(0, 2, 0), new(1, 2, 0), new() { Mode = CableMode.Static, EndNode = hook.Id.ToString() });
        Assert.Equal(0, node.Runtime.Cable!.Points[^1].X); // It hangs down from its start.
        scene.Root.Add(hook);
        Assert.Equal(new(0, 4, 0), node.Runtime.Cable!.Points[^1]);
    }

    [PhysXFact]
    public void A_cable_at_rest_sleeps_until_what_it_lies_on_moves()
    {
        using var stage = new ForceStage();
        stage.Floor();
        var box = stage.Crate(new(0, 0.5f, 0), 200);
        var cable = stage.App.GetCable(stage.Scene.CreateCable("Loose", new(-0.4f, 1.2f, 0), new(0.4f, 1.2f, 0), new() { Slack = 0 }))!;
        stage.Run(0.1f);
        cable.Detach(CableEnd.Start);
        cable.Detach(CableEnd.End);
        stage.Run(5);
        Assert.True(cable.IsSleeping);
        Assert.True(stage.Body(box).IsSleeping);
        var mesh = cable.Draw(0.2f)!;
        var version = mesh.VertexVersion;
        stage.Run(0.5f);
        cable.Draw(0.7f);
        Assert.Equal(version, mesh.VertexVersion);

        stage.Body(box).SetPose(new(5, 0.5f, 0), Quaternion.Identity);
        stage.Run(1);
        Assert.All(cable.Points.ToArray(), point => Assert.InRange(point.Y, 0.02f, 0.1f));

        cable.Attach(CableEnd.Start, box, new(0, 0.5f, 0));
        Assert.True(cable.IsSimulated);
        stage.Run(0.1f);
        Assert.False(cable.IsSleeping);
    }

    [PhysXFact]
    public void Stepping_and_drawing_a_moving_cable_allocates_nothing()
    {
        using var stage = new ForceStage();
        stage.Floor();
        var crane = Hang(stage, 10);
        var loose = stage.App.GetCable(stage.Scene.CreateCable("Loose", new(3, 2, 0), new(5, 2, 0), new() { StartFree = true, EndFree = true }))!;
        stage.Run(1);
        crane.Rope.Draw(0.1f);
        loose.Draw(0.1f);
        crane.Load.Transform.Position += new Vector3(0.1f, 0, 0);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var step = 0; step < 60; step++)
        {
            stage.Scene.Cables.Step(1f / 60);
            crane.Rope.Draw(step / 60f);
            loose.Draw(step / 60f);
        }
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 60 * 64);
    }

    [Fact]
    public void Settings_are_saved_copied_and_checked()
    {
        var scene = new Scene();
        var post = scene.Root.Add(new Node("Post"));
        var group = post.Add(new Node("Load"));
        var node = scene.CreateCable("Rope", Vector3.Zero, Vector3.UnitX, new() { StartNode = post.Id.ToString(), Length = 2, BreakTension = 50 });
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(node.Components!.Cable, loaded.Root.Find("Rope")!.Components!.Cable);
        Assert.NotNull(group);

        Assert.Throws<ArgumentException>(() => scene.CreateCable("Bad", default, default, new() { Segments = 0 }));
        Assert.Throws<ArgumentException>(() => node.Runtime.Cable!.Settings = new() { Radius = 0 });
        node.Components = node.Components with { Cable = null };
        Assert.Null(node.Runtime.Cable);
    }

    [PhysXFact]
    public void A_cable_copied_with_its_anchors_holds_on_to_the_copies()
    {
        using var stage = new ForceStage();
        var rig = new Node("Rig");
        var hook = rig.Add(new Node("Hook"));
        rig.Add(new Node("Rope") { Components = new() { Cable = new() { StartNode = hook.Id.ToString(), EndFree = true } } });
        stage.App.Spawn(rig);
        var copy = stage.App.Instantiate(rig, new Vector3(5, 0, 0));
        Assert.Equal(copy.Find("Hook")!.Id.ToString(), copy.Find("Rope")!.Components!.Cable!.StartNode);
        stage.Run(0.5f);
        Assert.Equal(5, stage.App.GetCable(copy.Find("Rope")!)!.Points[0].X, 1e-4f);
        stage.App.Destroy(copy);
        stage.Run(0.1f);
        Assert.InRange(stage.Scene.Cables.Tracked, 0, 1);
    }
}
