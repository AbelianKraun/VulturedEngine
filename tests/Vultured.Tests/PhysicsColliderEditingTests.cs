using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

[Collection("Physics")]
public class PhysicsColliderEditingTests
{
    private const float Frame = 1f / 60f;

    private static void Run(PhysicsWorld world, float seconds)
    {
        for (var t = 0f; t < seconds; t += Frame) world.Advance(Frame);
    }

    private static PhysicsMaterial Dead(PhysicsWorld world) => world.CreateMaterial(0.8f, 0.8f, 0f);

    [PhysXFact]
    public void Resizing_a_box_changes_the_raycast_hit_and_the_resting_height()
    {
        using var world = new PhysicsWorld();
        var material = Dead(world);
        world.CreateStatic(new ColliderShape.Box(new Vector3(20, 1, 20)), new Vector3(0, -0.5f, 0), material: material);
        var crate = world.CreateDynamic(new ColliderShape.Box(new Vector3(1, 1, 1)), new Vector3(0, 3, 0), material: material);
        var collider = crate.Colliders[0];

        Run(world, 3f);
        Assert.Equal(0.5f, crate.Position.Y, 0.03f);
        Assert.True(world.Raycast(new Vector3(0, 10, 0), -Vector3.UnitY, 50, out var before));
        Assert.Same(crate, before.Body);
        Assert.Equal(1f, before.Point.Y, 0.02f);
        var massBefore = crate.Mass;

        collider.Shape = new ColliderShape.Box(new Vector3(1, 3, 1));
        Run(world, 2f);

        Assert.True(world.Raycast(new Vector3(0, 10, 0), -Vector3.UnitY, 50, out var after));
        Assert.Equal(3f, after.Point.Y, 0.05f);
        Assert.Equal(1.5f, crate.Position.Y, 0.05f); // rests on its taller shape
        Assert.Equal(massBefore * 3f, crate.Mass, massBefore * 0.01f); // density kept, volume tripled
    }

    [PhysXFact]
    public void Replacing_the_shape_kind_keeps_the_body_and_its_motion()
    {
        using var world = new PhysicsWorld(new PhysicsWorldOptions { Gravity = Vector3.Zero });
        var body = world.CreateDynamic(new ColliderShape.Box(Vector3.One), Vector3.Zero);
        body.LinearVelocity = new Vector3(2, 0, 0);
        var collider = body.Colliders[0];

        collider.Shape = new ColliderShape.Sphere(0.5f);
        collider.Shape = new ColliderShape.Capsule(0.25f, 1.5f);
        Run(world, 0.5f);

        Assert.Single(body.Colliders);
        Assert.Same(collider, body.Colliders[0]);
        Assert.Equal(1f, body.Position.X, 0.05f);
        Assert.True(world.Raycast(new Vector3(body.Position.X, 5, 0), -Vector3.UnitY, 20, out var hit));
        Assert.Equal(0.75f, hit.Point.Y - body.Position.Y, 0.03f); // capsule half height, axis along Y
    }

    [PhysXFact]
    public void Live_edits_keep_pose_velocities_mass_and_joint_through_capsule_recreation()
    {
        using var world = new PhysicsWorld(new PhysicsWorldOptions { Gravity = Vector3.Zero });
        var body = world.CreateDynamic(new ColliderShape.Capsule(0.5f, 2), new(1, 2, 3));
        body.Mass = 7;
        var joint = world.CreateRevoluteJoint(null, body, JointFrames.FromWorld(null, body, body.Position, Vector3.UnitY));
        var linear = new Vector3(1, 2, 3);
        var angular = new Vector3(0, 2, 1);
        body.LinearVelocity = linear;
        body.AngularVelocity = angular;
        var collider = body.Colliders[0];
        var material = collider.Material;

        collider.Shape = new ColliderShape.Capsule(0.5f, 3);
        collider.Offset = new(0, 0, 1);
        collider.OffsetRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        collider.Shape = new ColliderShape.Capsule(0.6f, 1.2f);
        collider.Shape = new ColliderShape.Capsule(0.6f, 2.2f);

        Assert.Equal(linear, body.LinearVelocity);
        Assert.Equal(angular, body.AngularVelocity);
        Assert.Equal(new Vector3(1, 2, 3), body.Position);
        Assert.Equal(Quaternion.Identity, body.Rotation);
        Assert.Equal(7, body.Mass, 3);
        Assert.Same(material, collider.Material);
        Assert.Same(joint, Assert.Single(world.Joints));
        Assert.Same(collider, Assert.Single(body.Colliders));
        Assert.True(world.Raycast(new Vector3(8, 2, 4), -Vector3.UnitX, 10, out var hit));
        Assert.Same(collider, hit.Collider);
        Assert.Equal(2.1f, hit.Point.X, 3);
    }

    [PhysXFact]
    public void Offsetting_and_adding_colliders_move_the_hit_and_the_mass()
    {
        using var world = new PhysicsWorld(new PhysicsWorldOptions { Gravity = Vector3.Zero });
        var body = world.CreateDynamic(new ColliderShape.Sphere(0.5f), new Vector3(0, 0, 0), density: 1000f);
        var single = body.Mass;

        body.Colliders[0].Offset = new Vector3(3, 0, 0);
        Assert.True(world.Raycast(new Vector3(3, 5, 0), -Vector3.UnitY, 20, out var hit));
        Assert.Equal(0.5f, hit.Point.Y, 0.02f);
        Assert.False(world.Raycast(new Vector3(0, 5, 0), -Vector3.UnitY, 20, out _));

        var extra = body.AddCollider(new ColliderShape.Sphere(0.5f), new Vector3(-3, 0, 0));
        Assert.Equal(2 * single, body.Mass, single * 0.01f);
        extra.Destroy();
        Assert.Equal(single, body.Mass, single * 0.01f);
        Assert.Single(body.Colliders);
    }

    [PhysXFact]
    public void Material_edits_change_how_far_a_ball_bounces()
    {
        Assert.True(Bounce(restitution: 0.9f) > 1.5f * Bounce(restitution: 0.1f));

        static float Bounce(float restitution)
        {
            using var world = new PhysicsWorld();
            var floor = world.CreateStatic(new ColliderShape.Box(new Vector3(20, 1, 20)), new Vector3(0, -0.5f, 0));
            var ball = world.CreateDynamic(new ColliderShape.Sphere(0.25f), new Vector3(0, 3, 0));
            var bouncy = world.CreateMaterial(0.5f, 0.5f, 0f);
            floor.Colliders[0].Material = bouncy;
            ball.Colliders[0].Material = bouncy;
            bouncy.Restitution = restitution;
            var peak = 0f;
            var landed = false;
            for (var i = 0; i < 300; i++)
            {
                world.Advance(Frame);
                if (ball.LinearVelocity.Y > 0) landed = true;
                if (landed) peak = MathF.Max(peak, ball.Position.Y);
            }
            return peak;
        }
    }

    [PhysXFact]
    public void Switching_dynamic_to_kinematic_stops_gravity_and_back_restores_it()
    {
        using var world = new PhysicsWorld();
        var body = world.CreateDynamic(new ColliderShape.Box(Vector3.One), new Vector3(0, 10, 0));
        var mass = body.Mass;
        Run(world, 0.5f);
        Assert.True(body.Position.Y < 9.5f);

        body.IsKinematic = true;
        var frozenAt = body.Position.Y;
        Run(world, 1f);
        Assert.True(body.IsKinematic);
        Assert.Equal(frozenAt, body.Position.Y, 1e-3f);

        body.SetKinematicTarget(new Vector3(0, 20, 0), Quaternion.Identity);
        Run(world, 0.1f);
        Assert.Equal(20f, body.Position.Y, 1e-3f);

        body.IsKinematic = false;
        Assert.Equal(mass, body.Mass, mass * 0.001f);
        Run(world, 0.5f);
        Assert.True(body.Position.Y < 19.5f);
    }

    [PhysXFact]
    public void Assigned_mass_survives_a_resize_until_density_is_set_again()
    {
        using var world = new PhysicsWorld();
        var body = world.CreateDynamic(new ColliderShape.Box(Vector3.One), Vector3.Zero, density: 100f);
        Assert.Equal(100f, body.Mass, 0.1f);

        body.Mass = 7f;
        body.Colliders[0].Shape = new ColliderShape.Box(new Vector3(2, 2, 2));
        Assert.Equal(7f, body.Mass, 0.01f);

        body.Density = 100f;
        Assert.Equal(800f, body.Mass, 0.5f);
    }

    [PhysXFact]
    public void Trigger_reports_begin_and_end_and_does_not_block()
    {
        using var world = new PhysicsWorld(new PhysicsWorldOptions { Gravity = Vector3.Zero });
        var zone = world.CreateStatic(new ColliderShape.Box(new Vector3(4, 4, 4)), Vector3.Zero);
        var trigger = zone.Colliders[0];
        trigger.IsTrigger = true;
        var ball = world.CreateDynamic(new ColliderShape.Sphere(0.25f), new Vector3(-6, 0, 0));
        ball.LinearVelocity = new Vector3(4, 0, 0);

        var log = new List<string>();
        world.TriggerEntered += e => log.Add($"in:{e.Trigger == trigger}:{e.OtherBody == ball}");
        world.TriggerExited += e => log.Add($"out:{e.Trigger == trigger}:{e.OtherBody == ball}");
        Run(world, 4f);

        Assert.Equal(["in:True:True", "out:True:True"], log);
        Assert.True(ball.Position.X > 6f); // passed straight through

        trigger.IsTrigger = false;
        Assert.False(trigger.IsTrigger);
        ball.SetPose(new Vector3(-6, 0, 0), Quaternion.Identity);
        ball.LinearVelocity = new Vector3(4, 0, 0);
        Run(world, 4f);
        Assert.True(ball.Position.X < 0f); // now a wall
    }

    [PhysXFact]
    public void Debug_lines_outline_each_shape_in_world_space()
    {
        using var world = new PhysicsWorld(new PhysicsWorldOptions { Gravity = Vector3.Zero });
        var body = world.CreateStatic(new ColliderShape.Box(new Vector3(2, 4, 6)), new Vector3(10, 0, 0));
        var lines = new List<DebugLine>();
        PhysicsDebugDraw.AddBody(body, lines);

        Assert.Equal(12, lines.Count);
        Assert.All(lines, l =>
        {
            Assert.InRange(l.From.X, 9f, 11f);
            Assert.InRange(l.From.Y, -2f, 2f);
            Assert.InRange(l.From.Z, -3f, 3f);
        });

        lines.Clear();
        PhysicsDebugDraw.AddBody(world.CreateStatic(new ColliderShape.Sphere(1f), Vector3.Zero), lines);
        Assert.All(lines, l => Assert.Equal(1f, l.From.Length(), 0.001f));
    }

    [PhysXFact]
    public void Authored_convex_collider_uses_local_pose_and_draws_the_cooked_hull_edges()
    {
        using var world = new PhysicsWorld();
        var node = new Node("Hull");
        node.Transform.Scale = new(2, 1, 1);
        var settings = new BodySettings
        {
            Shape = BodyShape.ConvexMesh,
            Offset = new(1, 0, 0),
            OffsetRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2),
        };
        var body = PhysicsAuthoring.CreateBody(world, node, settings, _ => MeshData.Cube());
        var collider = Assert.Single(body.Colliders);
        Assert.True(world.Raycast(new Vector3(2, 4, 0), -Vector3.UnitY, 8, out var hit));
        Assert.Same(collider, hit.Collider);
        Assert.Equal(1, hit.Point.Y, 3);

        var lines = new List<DebugLine>();
        PhysicsDebugDraw.AddCollider(collider, lines);
        Assert.Equal(12, lines.Count);
        Assert.All(lines, line => Assert.InRange(line.From.X, 1.499f, 2.501f));
    }
}
