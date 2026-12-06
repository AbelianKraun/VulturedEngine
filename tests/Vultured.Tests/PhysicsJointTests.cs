using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

[Collection("Physics")]
public class PhysicsJointTests
{
    private const float Frame = 1f / 60f;

    private static void Run(PhysicsWorld world, float seconds, Action? each = null)
    {
        for (var t = 0f; t < seconds; t += Frame)
        {
            world.Advance(Frame);
            each?.Invoke();
        }
    }

    private static PhysicsBody Ball(PhysicsWorld world, Vector3 position, float radius = 0.2f) =>
        world.CreateDynamic(new ColliderShape.Sphere(radius), position, density: 1000f);

    [PhysXFact]
    public void Hinge_pendulum_swings_within_its_limits()
    {
        using var world = new PhysicsWorld();
        var anchor = new Vector3(0, 5, 0);
        var bob = Ball(world, anchor + new Vector3(2, 0, 0));
        var hinge = world.CreateRevoluteJoint(null, bob, JointFrames.FromWorld(null, bob, anchor, Vector3.UnitZ));
        hinge.SetLimit(-1.0f, 0.2f);

        float min = float.MaxValue, max = float.MinValue;
        Run(world, 5f, () => { min = MathF.Min(min, hinge.Angle); max = MathF.Max(max, hinge.Angle); });

        // Limits give a little on a hard impact, so allow a tenth of a radian past the stop.
        Assert.InRange(min, -1.12f, -0.9f); // reaches the lower stop
        Assert.True(max < 0.25f); // never beyond the upper stop
        Assert.Equal(2f, (bob.Position - anchor).Length(), 0.05f); // the arm keeps its length
    }

    [PhysXFact]
    public void Hinge_motor_reaches_its_target_velocity()
    {
        using var world = new PhysicsWorld(new PhysicsWorldOptions { Gravity = Vector3.Zero });
        var wheel = world.CreateDynamic(new ColliderShape.Box(new Vector3(2, 0.2f, 2)), new Vector3(0, 3, 0));
        var hinge = world.CreateRevoluteJoint(null, wheel, JointFrames.FromWorld(null, wheel, wheel.Position, Vector3.UnitY));
        hinge.SetMotor(2f, maxTorque: 10_000f);
        Run(world, 2f);

        Assert.Equal(2f, hinge.Velocity, 0.05f);
        Assert.Equal(2f, wheel.AngularVelocity.Y, 0.05f);

        hinge.DisableMotor();
        Assert.False(hinge.MotorEnabled);
    }

    [PhysXFact]
    public void Slider_stays_on_its_axis_and_clamps_at_the_limit()
    {
        using var world = new PhysicsWorld();
        var cart = world.CreateDynamic(new ColliderShape.Box(new Vector3(0.5f, 0.5f, 0.5f)), new Vector3(0, 4, 0));
        var slider = world.CreatePrismaticJoint(null, cart, JointFrames.FromWorld(null, cart, cart.Position, Vector3.UnitX));
        slider.SetLimit(-1f, 1f);

        Run(world, 1f);
        Assert.Equal(4f, cart.Position.Y, 0.02f); // gravity does not pull it off the rail

        cart.LinearVelocity = new Vector3(6, 0, 0);
        float most = 0;
        Run(world, 2f, () => most = MathF.Max(most, slider.Position));

        Assert.InRange(most, 0.95f, 1.05f);
        Assert.Equal(1f, slider.Position, 0.05f);
        Assert.Equal(4f, cart.Position.Y, 0.02f);
        Assert.Equal(0f, cart.Position.Z, 0.02f);
    }

    [PhysXFact]
    public void Distance_joint_keeps_the_maximum_length()
    {
        using var world = new PhysicsWorld();
        var anchor = new Vector3(0, 6, 0);
        var weight = Ball(world, new Vector3(0, 5, 0));
        var rope = world.CreateDistanceJoint(null, weight, new JointFrames(new JointFrame(anchor, Quaternion.Identity), JointFrame.Identity));
        rope.SetRange(0f, 2f);

        float longest = 0;
        Run(world, 4f, () => longest = MathF.Max(longest, rope.Distance));

        Assert.InRange(longest, 1.9f, 2.06f);
        Assert.Equal(2f, (weight.Position - anchor).Length(), 0.06f);
        Assert.Equal(anchor.Y - 2f, weight.Position.Y, 0.06f);
    }

    [PhysXFact]
    public void Spherical_joint_swing_stays_inside_the_cone()
    {
        using var world = new PhysicsWorld();
        var anchor = new Vector3(0, 5, 0);
        var bob = Ball(world, anchor + new Vector3(2, 0, 0));
        var ball = world.CreateSphericalJoint(null, bob, JointFrames.FromWorld(null, bob, anchor, Vector3.UnitX));
        ball.SetConeLimit(0.5f, 0.5f);

        float widest = 0;
        Run(world, 4f, () =>
        {
            var arm = Vector3.Normalize(bob.Position - anchor);
            widest = MathF.Max(widest, MathF.Acos(Math.Clamp(Vector3.Dot(arm, Vector3.UnitX), -1f, 1f)));
        });

        Assert.InRange(widest, 0.42f, 0.62f); // reaches the cone wall, does not pass it
        Assert.Equal(2f, (bob.Position - anchor).Length(), 0.05f);
    }

    [PhysXFact]
    public void D6_locked_axes_hold_and_freed_axes_move()
    {
        using var world = new PhysicsWorld();
        var start = new Vector3(0, 4, 0);
        var block = world.CreateDynamic(new ColliderShape.Box(Vector3.One), start);
        var d6 = world.CreateD6Joint(null, block, JointFrames.FromWorld(null, block, start));
        Assert.Equal(JointMotion.Locked, d6.GetMotion(D6Axis.Y));

        Run(world, 1f);
        Assert.Equal(start.Y, block.Position.Y, 0.02f); // fully locked: gravity cannot move it

        block.ApplyImpulse(new Vector3(5, 0, 0));
        Run(world, 0.5f);
        Assert.Equal(0f, block.Position.X, 0.02f);

        d6.SetMotion(D6Axis.Y, JointMotion.Free);
        Run(world, 1f);
        Assert.True(block.Position.Y < start.Y - 2f, $"Y did not fall: {block.Position.Y}");
        Assert.Equal(0f, block.Position.X, 0.02f);
        Assert.Equal(0f, block.Position.Z, 0.02f);

        d6.SetMotion(D6Axis.Y, JointMotion.Limited);
        d6.SetLinearLimit(D6Axis.Y, -1f, 1f);
        block.SetPose(start, Quaternion.Identity);
        block.LinearVelocity = Vector3.Zero;
        Run(world, 2f);
        Assert.InRange(block.Position.Y, start.Y - 1.1f, start.Y - 0.9f); // rests on the lower limit
    }

    [PhysXFact]
    public void Joint_breaks_above_its_force_and_holds_below_it()
    {
        // A 10 kg weight hangs on a fixed joint and pulls with about 98 N.
        var broke = BreakWith(breakForce: 40f);
        var held = BreakWith(breakForce: 400f);
        Assert.True(broke.Broken);
        Assert.Equal(1, broke.Events);
        Assert.True(broke.BodyFell);
        Assert.False(held.Broken);
        Assert.False(held.BodyFell);

        static (bool Broken, int Events, bool BodyFell) BreakWith(float breakForce)
        {
            using var world = new PhysicsWorld();
            var weight = world.CreateDynamic(new ColliderShape.Box(new Vector3(0.5f, 0.5f, 0.5f)), new Vector3(0, 5, 0));
            weight.Mass = 10f;
            var joint = world.CreateFixedJoint(null, weight, JointFrames.FromWorld(null, weight, weight.Position));
            joint.SetBreakLimits(breakForce, PhysicsJoint.Unbreakable);
            var events = 0;
            world.JointBroken += _ => events++;
            Run(world, 2f);
            return (joint.IsBroken, events, weight.Position.Y < 4f);
        }
    }

    [PhysXFact]
    public void Connected_bodies_collide_only_when_asked()
    {
        Assert.True(Overlap(collide: false) < 0.1f, "Overlapping bodies must not push apart while collision between them is off.");
        Assert.True(Overlap(collide: true) > 0.1f);

        static float Overlap(bool collide)
        {
            using var world = new PhysicsWorld(new PhysicsWorldOptions { Gravity = Vector3.Zero });
            var a = world.CreateDynamic(new ColliderShape.Sphere(0.5f), new Vector3(0, 0, 0));
            var b = world.CreateDynamic(new ColliderShape.Sphere(0.5f), new Vector3(0.4f, 0, 0));
            var joint = world.CreateDistanceJoint(a, b, JointFrames.FromWorld(a, b, new Vector3(0.2f, 0, 0)));
            joint.SetRange(0f, 10f);
            joint.CollideConnected = collide;
            Run(world, 0.5f);
            return (b.Position - a.Position).Length() - 0.4f;
        }
    }

    [PhysXFact]
    public void Destroying_joints_bodies_and_the_world_releases_every_native_object()
    {
        var before = PhysicsWorld.LiveNativeObjects;
        using (var world = new PhysicsWorld())
        {
            var a = Ball(world, new Vector3(0, 5, 0));
            var b = Ball(world, new Vector3(1, 5, 0));
            var c = Ball(world, new Vector3(2, 5, 0));
            var frames = JointFrames.FromWorld(a, b, new Vector3(0.5f, 5, 0));
            var first = world.CreateFixedJoint(a, b, frames);
            world.CreateRevoluteJoint(b, c, JointFrames.FromWorld(b, c, new Vector3(1.5f, 5, 0), Vector3.UnitZ));
            world.CreateSphericalJoint(null, a, JointFrames.FromWorld(null, a, a.Position));
            var withCollider = a.AddCollider(new ColliderShape.Box(Vector3.One), new Vector3(0, 1, 0), isTrigger: true);
            Run(world, 0.2f);

            first.Destroy();
            Assert.True(first.IsDestroyed);
            Assert.Equal(2, world.Joints.Count);
            first.Destroy(); // idempotent

            b.Destroy(); // takes the revolute joint with it
            Assert.Single(world.Joints);
            Assert.True(b.IsDestroyed);
            withCollider.Destroy();
            Run(world, 0.2f);
        }
        Assert.Equal(before, PhysicsWorld.LiveNativeObjects);
    }
}
