using System.Numerics;
using Vultured.Physics;
using Vultured.Physics2D;

namespace Vultured.Tests;

/// <summary>The 2D solver, its joints and its queries, without a scene.</summary>
public sealed class Physics2DTests
{
    private const float Step = 1 / 60f;

    private static PhysicsWorld2D WithFloor(float width = 60)
    {
        var world = new PhysicsWorld2D();
        world.CreateBody(BodyMotion.Static, new(0, -0.5f)).AddCollider(new Shape2D.Box(new(width, 1)));
        return world;
    }

    private static PhysicsBody2D Add(PhysicsWorld2D world, Shape2D shape, Vector2 position, float angle = 0, PhysicsMaterial2D? material = null)
    {
        var body = world.CreateBody(BodyMotion.Dynamic, position, angle);
        body.AddCollider(shape, material: material);
        return body;
    }

    private static void Run(PhysicsWorld2D world, float seconds, Action? each = null)
    {
        for (var step = 0; step < (int)MathF.Round(seconds / Step); step++)
        {
            world.Step(Step);
            each?.Invoke();
        }
    }

    [Fact]
    public void A_body_falls_as_far_as_gravity_takes_it()
    {
        var world = new PhysicsWorld2D();
        var body = Add(world, new Shape2D.Circle(0.5f), Vector2.Zero);
        var floating = Add(world, new Shape2D.Circle(0.5f), new(5, 0));
        floating.GravityScale = 0;
        Run(world, 1);
        Assert.InRange(body.Position.Y, -4.95f, -4.85f);
        Assert.Equal(-9.81f, body.LinearVelocity.Y, 0.01f);
        Assert.Equal(0, floating.Position.Y);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(20)]
    public void A_stack_of_crates_settles_and_sleeps(int height)
    {
        var world = WithFloor();
        var crates = Enumerable.Range(0, height).Select(i => Add(world, new Shape2D.Box(Vector2.One), new(0, 0.5f + i * 1.02f))).ToArray();
        Run(world, 5);
        for (var i = 0; i < height; i++)
        {
            Assert.InRange(crates[i].Position.X, -0.003f * height, 0.003f * height);
            Assert.InRange(crates[i].Position.Y, 0.5f + i - 0.007f * height, 0.5f + i + 0.02f);
            Assert.InRange(crates[i].Angle, -0.02f, 0.02f);
        }
        Assert.Equal(0, world.AwakeBodies);
    }

    [Fact]
    public void A_pyramid_stands()
    {
        var world = WithFloor();
        var top = Vector2.Zero;
        PhysicsBody2D? last = null;
        for (var row = 0; row < 12; row++)
            for (var i = 0; i < 12 - row; i++)
            {
                top = new((i - (11 - row) / 2f) * 1.05f, 0.5f + row * 1.01f);
                last = Add(world, new Shape2D.Box(Vector2.One), top);
            }
        Run(world, 6);
        Assert.InRange(last!.Position.Y, 11.4f, 11.52f);
        Assert.InRange(last.Position.X, -0.05f, 0.05f);
        Assert.Equal(0, world.AwakeBodies);
    }

    [Fact]
    public void A_push_wakes_the_stack_it_reaches()
    {
        var world = WithFloor();
        var crates = Enumerable.Range(0, 3).Select(i => Add(world, new Shape2D.Box(Vector2.One), new(0, 0.5f + i))).ToArray();
        Run(world, 3);
        Assert.All(crates, crate => Assert.False(crate.IsAwake));
        crates[0].ApplyImpulse(new(12, 0));
        Assert.All(crates, crate => Assert.True(crate.IsAwake));
        crates[0].Destroy();
        Run(world, 3);
        Assert.InRange(crates[1].Position.Y, 0.45f, 0.51f);
    }

    [Fact]
    public void Shapes_rest_on_the_floor_at_their_own_height()
    {
        var world = WithFloor();
        var circle = Add(world, new Shape2D.Circle(0.4f), new(-6, 1));
        var capsule = Add(world, new Shape2D.Capsule(0.25f, 1.5f), new(-3, 1), MathF.PI / 2);
        var triangle = Add(world, new Shape2D.Polygon([new(-0.5f, 0), new(0.5f, 0), new(0, 1)]), new(0, 1));
        // An L, whose two arms are separate convex pieces.
        var angle = Add(world, new Shape2D.Polygon([new(0, 0), new(2, 0), new(2, 0.5f), new(0.5f, 0.5f), new(0.5f, 2), new(0, 2)]), new(3, 0.5f));
        Run(world, 4);
        Assert.Equal(0.4f, circle.Position.Y, 0.02f);
        Assert.Equal(0.25f, capsule.Position.Y, 0.02f);
        Assert.Equal(0, triangle.Position.Y, 0.02f);
        Assert.Equal(0, angle.Position.Y, 0.02f);
        Assert.Equal(0, angle.Angle, 0.02f);
        Assert.Equal(0, world.AwakeBodies);
    }

    [Fact]
    public void Mass_is_the_one_set_and_the_centre_follows_the_shapes()
    {
        var world = new PhysicsWorld2D();
        var body = world.CreateBody(BodyMotion.Dynamic, new(1, 2));
        body.AddCollider(new Shape2D.Box(Vector2.One), new(-1, 0));
        body.AddCollider(new Shape2D.Box(Vector2.One), new(1, 0));
        body.AddCollider(new Shape2D.Box(new(9, 9)), new(5, 5), isTrigger: true);
        body.Mass = 4;
        Assert.Equal(new Vector2(1, 2), body.CenterOfMass);
        body.ApplyImpulse(new(8, 0));
        Assert.Equal(2, body.LinearVelocity.X, 1e-5f);
        // Two unit boxes of 2 kg each, a metre from the middle: 2 * (2/6 + 2).
        body.ApplyAngularImpulse(2 * (2 / 6f + 2));
        Assert.Equal(1, body.AngularVelocity, 1e-4f);
        Assert.Throws<ArgumentOutOfRangeException>(() => body.Mass = 0);
    }

    [Fact]
    public void Friction_holds_on_a_slope_that_ice_slides_down()
    {
        var world = new PhysicsWorld2D();
        var tilt = 0.35f;
        world.CreateBody(BodyMotion.Static, Vector2.Zero, tilt).AddCollider(new Shape2D.Box(new(40, 1)), material: new(1, 0));
        Vector2 On(float along) => new Vector2(MathF.Cos(tilt), MathF.Sin(tilt)) * along + new Vector2(-MathF.Sin(tilt), MathF.Cos(tilt));
        var rough = Add(world, new Shape2D.Box(Vector2.One), On(5), tilt, new(0.6f, 0));
        var ice = Add(world, new Shape2D.Box(Vector2.One), On(0), tilt, new(0, 0));
        Run(world, 1);
        Assert.True(Vector2.Distance(rough.Position, On(5)) < 0.03f);
        Assert.Equal(0.5f * 9.81f * MathF.Sin(tilt), Vector2.Distance(ice.Position, On(0)), 0.1f);
    }

    [Fact]
    public void Bounce_gives_back_its_share_of_the_height()
    {
        var world = WithFloor();
        var ball = Add(world, new Shape2D.Circle(0.25f), new(0, 4.25f), material: new(0, 0.8f));
        var dead = Add(world, new Shape2D.Circle(0.25f), new(3, 4.25f));
        var peak = 0f;
        var hit = false;
        Run(world, 1.9f, () =>
        {
            hit |= ball.LinearVelocity.Y > 0;
            if (hit) peak = MathF.Max(peak, ball.Position.Y - 0.25f);
        });
        Assert.Equal(4 * 0.8f * 0.8f, peak, 0.25f);
        Assert.InRange(dead.Position.Y, 0.24f, 0.27f);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(300)]
    public void Nothing_is_fast_enough_to_pass_a_wall(float speed)
    {
        var world = new PhysicsWorld2D { Gravity = Vector2.Zero };
        world.CreateBody(BodyMotion.Static, new(20, 0)).AddCollider(new Shape2D.Box(new(0.1f, 10)));
        world.CreateBody(BodyMotion.Static, Vector2.Zero).AddCollider(new Shape2D.Edge([new(20, -30), new(20, -10)]));
        var ball = Add(world, new Shape2D.Circle(0.1f), Vector2.Zero);
        var box = Add(world, new Shape2D.Box(new(0.2f, 0.2f)), new(0, -20));
        (ball.LinearVelocity, box.LinearVelocity) = (new(speed, 0), new(speed, 0));
        box.AngularVelocity = 20;
        Run(world, 1);
        Assert.InRange(ball.Position.X, -20, 19.95f);
        Assert.InRange(box.Position.X, -20, 20);
    }

    [Fact]
    public void A_continuous_bullet_hits_a_crate_that_others_fly_through()
    {
        foreach (var continuous in new[] { true, false })
        {
            var world = new PhysicsWorld2D { Gravity = Vector2.Zero };
            var crate = Add(world, new Shape2D.Box(new(0.1f, 1)), new(10.1f, 0));
            var bullet = Add(world, new Shape2D.Circle(0.05f), Vector2.Zero);
            bullet.Continuous = continuous;
            bullet.LinearVelocity = new(200, 0);
            Run(world, 0.5f);
            Assert.True(crate.LinearVelocity.X > 1 || !continuous);
            if (continuous) Assert.True(bullet.Position.X < crate.Position.X);
        }
    }

    [Fact]
    public void Things_slide_over_the_joints_of_a_chain()
    {
        var world = new PhysicsWorld2D();
        var points = Enumerable.Range(0, 60).Select(i => new Vector2(i * 0.5f, 0)).ToArray();
        world.CreateBody(BodyMotion.Static, Vector2.Zero).AddCollider(new Shape2D.Edge(points), material: new(0, 0));
        var box = Add(world, new Shape2D.Box(new(0.6f, 0.6f)), new(2, 0.3f), material: new(0, 0));
        box.LinearVelocity = new(8, 0);
        Run(world, 2.5f, () => Assert.InRange(box.Position.Y, 0.28f, 0.32f));
        Assert.Equal(8, box.LinearVelocity.X, 0.01f);
        Assert.Equal(0, box.Angle, 0.01f);
    }

    [Fact]
    public void A_one_way_platform_lets_up_and_not_down()
    {
        var world = new PhysicsWorld2D();
        world.CreateBody(BodyMotion.Static, new(0, 2)).AddCollider(new Shape2D.Box(new(6, 0.3f)), oneWay: true);
        var ball = Add(world, new Shape2D.Circle(0.3f), Vector2.Zero);
        ball.LinearVelocity = new(0, 9);
        var peak = 0f;
        Run(world, 4, () => peak = MathF.Max(peak, ball.Position.Y));
        Assert.True(peak > 3);
        Assert.Equal(2.15f + 0.3f, ball.Position.Y, 0.02f);

        // Too slow to get over it: it falls back out.
        var slow = Add(world, new Shape2D.Circle(0.3f), new(1.5f, 0));
        slow.LinearVelocity = new(0, 6.5f);
        Run(world, 2);
        Assert.True(slow.Position.Y < 0);
    }

    [Fact]
    public void Layers_and_masks_choose_what_meets()
    {
        var world = WithFloor();
        var first = Add(world, new Shape2D.Box(Vector2.One), new(0, 0.5f));
        var over = Add(world, new Shape2D.Box(Vector2.One), new(0, 3));
        over.Layer = 3;
        first.CollidesWith = ~PhysicsLayers.Mask(3);
        Run(world, 2);
        Assert.Equal(0.5f, over.Position.Y, 0.02f);

        first.CollidesWith = PhysicsLayers.All;
        over.SetPose(new(0, 3), 0);
        Run(world, 2);
        Assert.Equal(1.5f, over.Position.Y, 0.03f);

        world.SetLayerCollision(3, 0, false);
        Run(world, 1);
        Assert.True(over.Position.Y < -1);
    }

    [Fact]
    public void A_kinematic_body_carries_and_a_change_of_motion_takes_effect()
    {
        var world = WithFloor();
        var lift = world.CreateBody(BodyMotion.Kinematic, new(0, 1));
        lift.AddCollider(new Shape2D.Box(new(3, 0.2f)));
        var crate = Add(world, new Shape2D.Box(Vector2.One), new(0, 1.6f));
        for (var step = 1; step <= 120; step++)
        {
            lift.SetKinematicTarget(new(step * 0.02f, 1 + step * 0.01f), 0);
            world.Step(Step);
        }
        Assert.Equal(new Vector2(2.4f, 2.2f), lift.Position, (a, b) => Vector2.Distance(a, b) < 1e-5f);
        Assert.Equal(2.4f, crate.Position.X, 0.2f);
        Assert.Equal(2.8f, crate.Position.Y, 0.03f);
        world.Step(Step);
        Assert.Equal(Vector2.Zero, lift.LinearVelocity);

        lift.Motion = BodyMotion.Dynamic;
        Run(world, 3);
        Assert.Equal(0.1f, lift.Position.Y, 0.02f);
        crate.Motion = BodyMotion.Static;
        Assert.False(crate.IsAwake);
    }

    [Fact]
    public void A_hinge_bridge_hangs_between_its_ends()
    {
        var world = new PhysicsWorld2D();
        var planks = Enumerable.Range(0, 12).Select(i =>
        {
            var plank = Add(world, new Shape2D.Box(new(1, 0.2f)), new(i + 0.5f, 0));
            (plank.Mass, plank.LinearDamping) = (5, 1);
            return plank;
        }).ToArray();
        world.CreateHingeJoint(null, planks[0], Vector2.Zero);
        for (var i = 1; i < planks.Length; i++) world.CreateHingeJoint(planks[i - 1], planks[i], new(i, 0));
        world.CreateHingeJoint(planks[^1], null, new(12, 0));
        var load = Add(world, new Shape2D.Circle(0.5f), new(6, 2));
        load.Mass = 50;
        Run(world, 10);
        Assert.All(world.Joints, joint => Assert.True(Vector2.Distance(joint.AnchorA, joint.AnchorB) < 0.05f, $"{Vector2.Distance(joint.AnchorA, joint.AnchorB)}"));
        Assert.InRange(planks[6].Position.Y, -2.5f, -0.2f);
        Assert.True(load.Position.Y > planks[6].Position.Y);
        Assert.Equal(12 * 5 * 9.81f + 50 * 9.81f, Lift(world.Joints[0], 0) + Lift(world.Joints[^1], 1), 40f);

        static float Lift(Joint2D joint, int end)
        {
            var other = end == 0 ? joint.BodyB! : joint.BodyA!;
            return joint.Force * MathF.Abs(MathF.Sin(other.Angle));
        }
    }

    [Fact]
    public void A_hinge_keeps_its_limits_and_its_motor_turns_it()
    {
        var world = new PhysicsWorld2D { Gravity = Vector2.Zero };
        var arm = Add(world, new Shape2D.Box(new(2, 0.2f)), new(1, 0));
        var hinge = world.CreateHingeJoint(null, arm, Vector2.Zero);
        hinge.SetMotor(2, 100);
        Run(world, 0.5f);
        Assert.Equal(2, arm.AngularVelocity, 0.02f);
        Assert.Equal(1, hinge.Angle, 0.06f);
        hinge.SetLimits(-0.5f, 1.2f);
        Run(world, 1);
        Assert.Equal(1.2f, hinge.Angle, 0.03f);
        Assert.Equal(1, arm.Position.Length(), 0.01f);
        hinge.SetMotor(-2, 100);
        Run(world, 2);
        Assert.Equal(-0.5f, hinge.Angle, 0.03f);
    }

    [Fact]
    public void Distance_joints_are_rods_ropes_and_springs()
    {
        var world = new PhysicsWorld2D();
        var rod = Add(world, new Shape2D.Circle(0.2f), new(2, 0));
        world.CreateDistanceJoint(null, rod, Vector2.Zero, rod.Position);
        var rope = Add(world, new Shape2D.Circle(0.2f), new(10, -0.5f));
        world.CreateDistanceJoint(null, rope, new(10, 0), rope.Position).SetRange(0, 2);
        var bob = Add(world, new Shape2D.Circle(0.2f), new(20, -1));
        var spring = world.CreateDistanceJoint(null, bob, new(20, 0), bob.Position);
        spring.SetSpring(1, 1, 1);
        Run(world, 1.3f, () => Assert.Equal(2, rod.Position.Length(), 0.03f));
        Run(world, 5);
        Assert.Equal(-2, rope.Position.Y, 0.03f);
        // At 1 Hz a weight stretches its spring by g / (2π)².
        Assert.Equal(1 + 9.81f / (MathF.Tau * MathF.Tau), spring.CurrentLength, 0.02f);
    }

    [Fact]
    public void A_slider_moves_only_along_its_axis()
    {
        var world = new PhysicsWorld2D();
        var lift = Add(world, new Shape2D.Box(new(1, 0.2f)), Vector2.Zero);
        var slider = world.CreateSliderJoint(null, lift, Vector2.Zero, Vector2.UnitY);
        slider.SetLimits(-1, 3);
        slider.SetMotor(2, 1000);
        lift.ApplyImpulseAt(new(3, 0), new(0.4f, 0.3f));
        Run(world, 1);
        Assert.Equal(2, slider.Translation, 0.05f);
        Assert.Equal(0, lift.Position.X, 0.01f);
        Assert.Equal(0, lift.Angle, 0.01f);
        Run(world, 1);
        Assert.Equal(3, slider.Translation, 0.03f);
        slider.SetMotor(0, 0);
        Run(world, 2);
        Assert.Equal(-1, slider.Translation, 0.03f);
    }

    [Fact]
    public void Wheels_drive_a_car_on_its_springs()
    {
        var world = WithFloor(200);
        var car = Add(world, new Shape2D.Box(new(3, 0.6f)), new(-20, 1.2f));
        car.Mass = 20;
        var wheels = new[] { -1f, 1f }.Select(side =>
        {
            var wheel = Add(world, new Shape2D.Circle(0.4f), new(-20 + side, 0.6f), material: new(1.5f, 0));
            wheel.Mass = 2;
            var joint = world.CreateWheelJoint(car, wheel, wheel.Position, Vector2.UnitY);
            joint.SetMotor(-15, 40);
            return joint;
        }).ToArray();
        Run(world, 4);
        Assert.True(car.LinearVelocity.X > 5, $"{car.LinearVelocity.X}");
        Assert.Equal(-15, wheels[0].BodyB!.AngularVelocity, 0.5f);
        Assert.InRange(car.Position.Y, 0.7f, 1.3f);
        Assert.All(wheels, wheel => Assert.InRange(wheel.Translation, -0.2f, 0.3f));
    }

    [Fact]
    public void A_fixed_joint_holds_and_breaks_above_its_force()
    {
        var world = new PhysicsWorld2D();
        var shelf = Add(world, new Shape2D.Box(new(1, 0.2f)), new(0.5f, 0));
        var joint = world.CreateFixedJoint(null, shelf, Vector2.Zero);
        joint.BreakForce = 100;
        Joint2D? broken = null;
        world.JointBroken += gone => broken = gone;
        Run(world, 2);
        Assert.Equal(new Vector2(0.5f, 0), shelf.Position, (a, b) => Vector2.Distance(a, b) < 0.02f);
        Assert.Equal(9.81f, joint.Force, 0.5f);
        shelf.Mass = 20;
        Run(world, 1);
        Assert.Same(joint, broken);
        Assert.Empty(world.Joints);
        Assert.True(shelf.Position.Y < -1);
    }

    [Fact]
    public void Joined_bodies_collide_only_when_asked()
    {
        var world = new PhysicsWorld2D { Gravity = Vector2.Zero };
        var a = Add(world, new Shape2D.Box(Vector2.One), Vector2.Zero);
        var b = Add(world, new Shape2D.Box(Vector2.One), new(0.5f, 0));
        var joint = world.CreateDistanceJoint(a, b, a.Position, b.Position);
        joint.SetRange(0, 5);
        Run(world, 1);
        Assert.Equal(0.5f, b.Position.X - a.Position.X, 0.01f);
        joint.CollideConnected = true;
        Run(world, 2);
        Assert.True(b.Position.X - a.Position.X > 0.95f);
    }

    [Fact]
    public void Rays_and_shapes_find_the_nearest_collider()
    {
        var world = new PhysicsWorld2D();
        var box = world.CreateBody(BodyMotion.Static, new(5, 0));
        box.AddCollider(new Shape2D.Box(new(2, 2)));
        var circle = world.CreateBody(BodyMotion.Static, new(10, 0));
        circle.AddCollider(new Shape2D.Circle(1));
        circle.Layer = 4;
        var trigger = world.CreateBody(BodyMotion.Static, new(2, 0));
        trigger.AddCollider(new Shape2D.Circle(0.5f), isTrigger: true);

        Assert.True(world.Raycast(Vector2.Zero, new(3, 0), 50, out var hit));
        Assert.Same(box, hit.Body);
        Assert.Equal((4f, -Vector2.UnitX), (hit.Distance, hit.Normal));
        Assert.Equal(new Vector2(4, 0), hit.Point);
        Assert.False(world.Raycast(Vector2.Zero, Vector2.UnitX, 3.9f, out _));
        Assert.True(world.Raycast(Vector2.Zero, Vector2.UnitX, 50, out hit, new() { IncludeTriggers = true }));
        Assert.Same(trigger, hit.Body);
        Assert.True(world.Raycast(Vector2.Zero, Vector2.UnitX, 50, out hit, new() { LayerMask = PhysicsLayers.Mask(4) }));
        Assert.Equal(9, hit.Distance, 1e-3f);

        var all = new List<RaycastHit2D>();
        Assert.Equal(2, world.RaycastAll(Vector2.Zero, Vector2.UnitX, 50, all));
        Assert.Equal([box, circle], all.Select(found => found.Body));
        Assert.True(world.CircleCast(new(0, 1.2f), 0.5f, Vector2.UnitX, 50, out hit));
        Assert.Same(box, hit.Body);
        // The corner (4, 1) against a circle whose middle passes 0.2 above it.
        Assert.Equal(4 - MathF.Sqrt(0.25f - 0.04f), hit.Distance, 5e-3f);
        Assert.True(world.BoxCast(new(5, 5), Vector2.One, 0, -Vector2.UnitY, 50, out hit));
        Assert.Equal((3.5f, Vector2.UnitY), (MathF.Round(hit.Distance, 2), hit.Normal));

        var found = new List<Collider2D>();
        Assert.Equal(1, world.OverlapPoint(new(5.9f, 0.9f), found));
        Assert.Equal(0, world.OverlapPoint(new(10.9f, 0.9f), found));
        Assert.Equal(2, world.OverlapCircle(new(7.5f, 0), 1.6f, found));
        Assert.Equal(1, world.OverlapBox(new(5, 2), new(1, 2.1f), 0, found, new() { Ignore = circle }));
        Assert.Equal(0, world.OverlapShape(new Shape2D.Capsule(0.5f, 2), new(5, 3), 0, found));
    }

    [Fact]
    public void A_moved_body_is_found_where_it_is()
    {
        var world = WithFloor();
        var body = Add(world, new Shape2D.Circle(0.5f), new(0, 10));
        Run(world, 1);
        Assert.True(world.Raycast(new(-5, body.Position.Y), Vector2.UnitX, 10, out var hit));
        Assert.Same(body, hit.Body);
        body.SetPose(new(20, 20), 0);
        Assert.True(world.Raycast(new(15, 20), Vector2.UnitX, 10, out hit));
        Assert.Same(body, hit.Body);
        body.Destroy();
        Assert.False(world.Raycast(new(15, 20), Vector2.UnitX, 10, out _));
        Assert.Throws<ObjectDisposedException>(() => body.ApplyForce(Vector2.One));
        Assert.Throws<ObjectDisposedException>(() => body.SetPose(default, 0));
    }

    [Fact]
    public void Two_runs_are_the_same()
    {
        Assert.Equal(Play(), Play());

        static Vector2[] Play()
        {
            var world = WithFloor();
            var bodies = Enumerable.Range(0, 60).Select(i =>
                Add(world, i % 2 == 0 ? new Shape2D.Box(new(0.6f, 0.6f)) : new Shape2D.Circle(0.3f), new(i % 6 * 0.7f, 1 + i / 6 * 0.8f))).ToArray();
            Run(world, 3);
            return [.. bodies.Select(body => body.Position)];
        }
    }

    [Theory]
    [InlineData(0f, 0f)]
    [InlineData(1f, 0f)]
    public void Shapes_that_make_no_sense_are_refused(float width, float height)
    {
        var body = new PhysicsWorld2D().CreateBody(BodyMotion.Dynamic, Vector2.Zero);
        Assert.Throws<ArgumentException>(() => body.AddCollider(new Shape2D.Box(new(width, height))));
        Assert.Throws<ArgumentException>(() => body.AddCollider(new Shape2D.Polygon([Vector2.Zero, new(1, 1), new(1, 0), new(0, 1)])));
        Assert.Throws<ArgumentException>(() => body.AddCollider(new Shape2D.Capsule(1, 1)));
        Assert.Empty(body.Colliders);
    }

    /// <summary>Sides that face each other tie in every direction the distance search looks, on tiles most of all.</summary>
    [Fact]
    public void The_distance_between_hulls_matches_a_search_over_every_side()
    {
        var box = new Hull2D([new(0, 0), new(1, 0), new(1, 0.5f), new(0, 0.5f)]);
        var segment = new Hull2D([new(0, 0.3f), new(0, 0.7f)]);
        var triangle = new Hull2D([new(0, 0), new(1, 0), new(1, 1)]);
        foreach (var other in new[] { box, segment, triangle })
            for (var x = -3f; x <= 3; x += 0.1f)
                for (var y = -2f; y <= 2; y += 0.1f)
                    foreach (var angle in new[] { 0, 0.4f, MathF.PI / 2 })
                    {
                        var pose = new Pose2(new(x, y), Rot2.From(angle));
                        var points = other.Points.Select(point => pose.Apply(point)).ToArray();
                        var expected = Between(box.Points, points);
                        var distance = Distance2D.Closest(box, other, pose, out var a, out var b, out var normal);
                        Assert.Equal(expected, distance, 1e-4f);
                        if (distance > 1e-3f) Assert.Equal(distance, Vector2.Dot(b - a, normal), 1e-4f);
                    }

        static float Between(Vector2[] a, Vector2[] b)
        {
            // The shortest way ends at a corner of one of them, unless two sides cross or one holds the other.
            if (Inside(a, b[0]) || b.Length > 2 && Inside(b, a[0])) return 0;
            var least = float.PositiveInfinity;
            for (var i = 0; i < a.Length; i++)
                for (var j = 0; j < b.Length; j++)
                {
                    var (p, q, r, s) = (a[i], a[(i + 1) % a.Length], b[j], b[(j + 1) % b.Length]);
                    if (Side(p, q, r) * Side(p, q, s) < 0 && Side(r, s, p) * Side(r, s, q) < 0) return 0;
                    least = MathF.Min(least, MathF.Min(MathF.Min(To(p, r, s), To(q, r, s)), MathF.Min(To(r, p, q), To(s, p, q))));
                }
            return least;
        }

        static float Side(Vector2 a, Vector2 b, Vector2 point) => (b.X - a.X) * (point.Y - a.Y) - (b.Y - a.Y) * (point.X - a.X);
        static bool Inside(Vector2[] hull, Vector2 point) => Enumerable.Range(0, hull.Length).All(i => Side(hull[i], hull[(i + 1) % hull.Length], point) >= 0);
        static float To(Vector2 point, Vector2 a, Vector2 b)
        {
            var along = Math.Clamp(Vector2.Dot(point - a, b - a) / (b - a).LengthSquared(), 0, 1);
            return Vector2.Distance(point, a + (b - a) * along);
        }
    }

    [Fact]
    public void A_wall_moved_into_a_sleeping_crate_pushes_it_out()
    {
        var world = new PhysicsWorld2D();
        world.CreateBody(BodyMotion.Static, new(0, -0.5f)).AddCollider(new Shape2D.Box(new(40, 1)));
        var wall = world.CreateBody(BodyMotion.Static, new(-1.05f, 1));
        wall.AddCollider(new Shape2D.Box(new(1, 2)));
        var crate = world.CreateBody(BodyMotion.Dynamic, new(0, 0.5f));
        crate.AddCollider(new Shape2D.Box(Vector2.One));
        for (var step = 0; step < 180; step++) world.Step(1 / 60f);
        Assert.False(crate.IsAwake);
        wall.SetPose(new(-0.7f, 1), 0);
        for (var step = 0; step < 120; step++) world.Step(1 / 60f);
        Assert.InRange(crate.Position.X, 0.28f, 1);
    }

    [Fact]
    public void A_ray_past_many_colliders_makes_no_garbage()
    {
        var world = new PhysicsWorld2D();
        for (var index = 0; index < 20; index++) world.CreateBody(BodyMotion.Static, new(index * 2, 0)).AddCollider(new Shape2D.Box(Vector2.One));
        world.Raycast(new(-5, 0), Vector2.UnitX, 100, out _);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var ray = 0; ray < 50; ray++) world.Raycast(new(-5, 0), Vector2.UnitX, 100, out _);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
