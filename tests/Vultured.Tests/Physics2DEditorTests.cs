using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;
using Vultured.Physics2D;

namespace Vultured.Tests;

/// <summary>The inspector's side of the 2D physics components, and the handles that shape colliders in the scene view.</summary>
public class Physics2DEditorTests
{
    private static readonly ProjectAssets Assets = new(".");

    private static string[] Shown(Node node, string name)
    {
        var type = ComponentEditing.Find(name);
        var settings = type.Serialize(type.Get(node)!);
        return [.. type.Fields.Select(field => field.Name).Where(field => EditorApp.ShowsField(node, type, field, settings))];
    }

    [Fact]
    public void The_body_and_the_joint_show_what_their_kind_uses()
    {
        var node = new Node("Crate");
        var (body, joint) = (ComponentEditing.Find("rigidBody2D"), ComponentEditing.Find("joint2D"));
        ComponentEditing.AddDefault(node, body, Assets);
        ComponentEditing.AddDefault(node, joint, Assets);
        Assert.Contains("mass", Shown(node, "rigidBody2D"));
        body.Set(node, new JsonObject { ["motion"] = "Static" }, Assets);
        Assert.Equal(["motion", "layer", "collidesWith", "colliders"], Shown(node, "rigidBody2D"));

        Assert.Equal(["kind", "bodyA", "bodyB", "anchor", "collideConnected", "limit", "motor", "breakForce"], Shown(node, "joint2D"));
        joint.Set(node, new JsonObject { ["kind"] = "Wheel", ["motor"] = true, ["limit"] = true }, Assets);
        Assert.Equal(["kind", "bodyA", "bodyB", "anchor", "axis", "collideConnected", "limit", "lower", "upper", "motor", "motorSpeed", "maxMotorForce",
            "frequency", "dampingRatio", "breakForce"], Shown(node, "joint2D"));
        joint.Set(node, new JsonObject { ["kind"] = "Spring" }, Assets);
        Assert.Contains("connectedAnchor", Shown(node, "joint2D"));
        Assert.DoesNotContain("motor", Shown(node, "joint2D"));
    }

    [Fact]
    public void Broken_settings_and_a_second_mover_are_refused()
    {
        var node = new Node("Crate");
        var (body, character) = (ComponentEditing.Find("rigidBody2D"), ComponentEditing.Find("character2D"));
        ComponentEditing.AddDefault(node, body, Assets);
        Assert.Throws<ArgumentException>(() => body.Set(node, new JsonObject { ["mass"] = 0 }, Assets));
        Assert.Throws<ArgumentException>(() => body.Set(node, new JsonObject { ["colliders"] = new JsonArray() }, Assets));
        Assert.Equal(1, node.Components!.RigidBody2D!.Mass);
        Assert.NotNull(ComponentEditing.Unavailable(node, character, Assets));
        Assert.NotNull(ComponentEditing.Unavailable(node, ComponentEditing.Find("body"), Assets));
        Assert.NotNull(ComponentEditing.Unavailable(new Node("Car") { Components = new() { Body = new() } }, body, Assets));

        body.Set(node, new JsonObject
        {
            ["colliders"] = new JsonArray(new JsonObject { ["shape"] = "Circle", ["radius"] = 0.25f }, new JsonObject { ["shape"] = "Capsule", ["isTrigger"] = true }),
        }, Assets);
        Assert.Equal([new() { Shape = Collider2DShape.Circle, Radius = 0.25f }, new() { Shape = Collider2DShape.Capsule, IsTrigger = true }],
            node.Components.RigidBody2D.Colliders);
    }

    [Fact]
    public void A_box_side_moves_alone_on_a_turned_scaled_and_mirrored_node()
    {
        foreach (var scale in new Vector2[] { new(1, 1), new(2, 0.5f), new(-2, 3) })
        {
            var box = new Collider2DSettings { Size = new(2, 1), Offset = new(0.5f, -1), Angle = 30 };
            var handles = Collider2DEditing.Handles(box, scale);
            var right = handles.Single(handle => handle is { Kind: Collider2DHandleKind.Side, Index: 0 });
            var left = handles.Single(handle => handle is { Kind: Collider2DHandleKind.Side, Index: 4 });
            var target = right.Position + (right.Position - left.Position) * 0.25f;
            var wider = Collider2DEditing.Drag(box, right, target, scale);
            Assert.Equal(2.5f, wider.Size.X, 1e-4f);
            Assert.Equal(1, wider.Size.Y);
            var next = Collider2DEditing.Handles(wider, scale);
            Assert.True(Vector2.Distance(target, next.Single(handle => handle is { Kind: Collider2DHandleKind.Side, Index: 0 }).Position) < 1e-4f);
            Assert.True(Vector2.Distance(left.Position, next.Single(handle => handle is { Kind: Collider2DHandleKind.Side, Index: 4 }).Position) < 1e-4f);
            Assert.Null(Collider2DEditing.Drag(box, right, left.Position * 2 - right.Position, scale).Problem);
        }
    }

    [Fact]
    public void Every_handle_ends_up_where_it_is_dragged()
    {
        var scale = new Vector2(1.5f, 2);
        foreach (var collider in new Collider2DSettings[]
        {
            new() { Shape = Collider2DShape.Circle, Offset = new(1, 0) }, new() { Shape = Collider2DShape.Capsule, Angle = 20 },
            new() { Shape = Collider2DShape.Polygon, Angle = 45, Offset = new(0, 2) }, new() { Shape = Collider2DShape.Edge },
        })
            foreach (var handle in Collider2DEditing.Handles(collider, scale))
            {
                // Outwards, along the way a radius or a height can go.
                var centre = Collider2DEditing.Handles(collider, scale).Single(item => item.Kind == Collider2DHandleKind.Move).Position;
                var target = handle.Position + (handle.Kind == Collider2DHandleKind.Move ? new Vector2(1, 2) : (handle.Position - centre) * 0.2f);
                var moved = Collider2DEditing.Drag(collider, handle, target, scale);
                Assert.Null(moved.Problem);
                var kind = handle.Kind == Collider2DHandleKind.Insert ? Collider2DHandleKind.Point : handle.Kind;
                var after = Collider2DEditing.Handles(moved, scale).Single(item => item.Kind == kind && item.Index == handle.Index).Position;
                Assert.True(Vector2.Distance(target, after) < 1e-3f, $"{collider.Shape} {handle}: {after} instead of {target}");
            }
    }

    [Fact]
    public void Points_are_added_and_removed_while_the_shape_allows_it()
    {
        var edge = new Collider2DSettings { Shape = Collider2DShape.Edge };
        var insert = Collider2DEditing.Handles(edge, Vector2.One).Single(handle => handle.Kind == Collider2DHandleKind.Insert);
        var bent = Collider2DEditing.Drag(edge, insert, new(0, 1), Vector2.One);
        Assert.Equal([new(-1, 0), new(0, 1), new(1, 0)], bent.Points!);
        Assert.Equal([new(0, 1), new(1, 0)], Collider2DEditing.Remove(bent, 0)!.Points!);
        Assert.Null(Collider2DEditing.Remove(edge, 0));
        Assert.Null(Collider2DEditing.Remove(new() { Shape = Collider2DShape.Polygon }, 1));
    }

    [Fact]
    public void The_debug_outline_follows_the_running_bodies()
    {
        var world = new PhysicsWorld2D();
        var body = world.CreateBody(BodyMotion.Static, new(3, 4), MathF.PI / 2);
        body.AddCollider(new Shape2D.Edge([new(0, 0), new(2, 0)]));
        List<DebugLine2D> lines = [];
        PhysicsDebugDraw2D.AddWorld(world, lines);
        var line = Assert.Single(lines);
        Assert.True(Vector2.Distance(line.From, new(3, 4)) + Vector2.Distance(line.To, new(3, 6)) < 1e-4f);
    }
}
