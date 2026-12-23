using System.Numerics;
using ImGuiNET;
using Vultured.Editor;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Skips the theory, with the reason, when the PhysX library has not been built on this machine.</summary>
public sealed class PhysXTheoryAttribute : TheoryAttribute
{
    public PhysXTheoryAttribute() => Skip = new PhysXFactAttribute().Skip;
}

/// <summary>Collision detection, axis locks, damping, gravity scale, limits, sleep and mass overrides of a body.</summary>
[Collection("Physics")]
public class PhysicsBodySettingsTests
{
    private const float Frame = 1f / 60f;
    private const float WallX = 3.3f;

    private static void Run(PhysicsWorld world, int steps)
    {
        for (var i = 0; i < steps; i++) world.Advance(Frame);
    }

    /// <summary>A 5 cm ball at 120 m/s (2 m a step) flies along X at a 4 cm wall between two of its steps.</summary>
    private static (PhysicsWorld World, PhysicsBody Ball, PhysicsBody Wall) Shot()
    {
        var world = new PhysicsWorld(new() { Gravity = Vector3.Zero });
        var wall = world.CreateStatic(new ColliderShape.Box(new(0.04f, 4, 4)), new(WallX, 0, 0));
        var ball = world.CreateDynamic(new ColliderShape.Sphere(0.05f), Vector3.Zero);
        ball.LinearVelocity = new(120, 0, 0);
        return (world, ball, wall);
    }

    [PhysXTheory]
    [InlineData(CollisionDetection.Discrete, true)]
    [InlineData(CollisionDetection.Continuous, false)]
    [InlineData(CollisionDetection.Speculative, false)]
    public void A_fast_ball_passes_a_thin_wall_only_with_discrete_detection(CollisionDetection detection, bool passes)
    {
        var (world, ball, _) = Shot();
        using var _ = world;
        ball.CollisionDetection = detection;
        Run(world, 10);
        Assert.Equal(passes, ball.Position.X > WallX);
    }

    [PhysXFact]
    public void Swept_detection_survives_a_kinematic_spell_and_a_new_shape()
    {
        var (world, ball, _) = Shot();
        using var _ = world;
        ball.CollisionDetection = CollisionDetection.Continuous;
        ball.IsKinematic = true;
        Assert.Equal(CollisionDetection.Continuous, ball.CollisionDetection);
        ball.IsKinematic = false;
        ball.Colliders[0].Shape = new ColliderShape.Box(new(0.1f));
        ball.LinearVelocity = new(120, 0, 0);
        Run(world, 10);
        Assert.True(ball.Position.X < WallX);
    }

    [PhysXFact]
    public void A_swept_hit_reports_its_contact_impulse()
    {
        var (world, ball, wall) = Shot();
        using var _ = world;
        ball.CollisionDetection = CollisionDetection.Continuous;
        ball.ReportContactImpulses = true;
        var total = Vector3.Zero;
        world.ContactImpulse += hit =>
        {
            Assert.Contains(wall, new[] { hit.A, hit.B });
            total += hit.A == ball ? hit.ImpulseOnA : -hit.ImpulseOnA;
        };
        Run(world, 10);
        Assert.InRange(-total.X, ball.Mass * 120 * 0.9f, ball.Mass * 120 * 1.3f);
    }

    [PhysXTheory]
    [InlineData(CollisionDetection.Discrete)]
    [InlineData(CollisionDetection.Continuous)]
    public void Locked_axes_stay_constant_under_impulses_and_collisions(CollisionDetection detection)
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(new ColliderShape.Box(new(20, 1, 20)), new(0, -0.5f, 0));
        // A slanted wall pushes the body towards the locked axis.
        world.CreateStatic(new ColliderShape.Box(new(0.2f, 4, 6)), new(3, 2, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.6f));
        var body = world.CreateDynamic(new ColliderShape.Box(Vector3.One), new(0, 2, 0.25f));
        body.CollisionDetection = detection;
        body.LockedAxes = BodyAxes.PositionZ | BodyAxes.RotationX | BodyAxes.RotationY;
        for (var i = 0; i < 120; i++)
        {
            body.ApplyImpulseAt(new Vector3(0.4f, 0, 0.7f) * body.Mass, body.Position + new Vector3(0.2f, 0.5f, 0.3f));
            Run(world, 1);
            Assert.Equal(0.25f, body.Position.Z, 1e-4f);
            Assert.InRange(MathF.Abs(body.Rotation.X) + MathF.Abs(body.Rotation.Y), 0, 1e-4f);
        }
        Assert.True(body.Position.X > 0.5f, "The free axis moves.");

        body.LockedAxes = BodyAxes.None;
        body.ApplyImpulse(new Vector3(0, 0, 5) * body.Mass);
        Run(world, 10);
        Assert.True(body.Position.Z > 0.3f, "An unlocked axis moves again.");
    }

    [PhysXFact]
    public void A_swept_hit_on_a_slanted_wall_respects_the_locked_axis()
    {
        using var world = new PhysicsWorld(new() { Gravity = Vector3.Zero });
        world.CreateStatic(new ColliderShape.Box(new(0.04f, 4, 8)), new(WallX, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.6f));
        var ball = world.CreateDynamic(new ColliderShape.Sphere(0.05f), Vector3.Zero, material: world.CreateMaterial(restitution: 0.8f));
        ball.CollisionDetection = CollisionDetection.Continuous;
        ball.LockedAxes = BodyAxes.PositionZ;
        ball.LinearVelocity = new(120, 0, 0);
        for (var i = 0; i < 10; i++)
        {
            Run(world, 1);
            Assert.Equal(0, ball.Position.Z, 1e-3f);
        }
        Assert.True(ball.Position.X < WallX);
        Assert.True(ball.LinearVelocity.X < 60, "The wall stopped the ball.");
    }

    [PhysXFact]
    public void Gravity_scale_scales_the_fall_and_lets_the_body_sleep()
    {
        using var world = new PhysicsWorld();
        PhysicsBody Drop(float x, float scale)
        {
            var body = world.CreateDynamic(new ColliderShape.Box(Vector3.One), new(x, 10, 0));
            body.GravityScale = scale;
            return body;
        }
        var bodies = new[] { Drop(0, 1), Drop(3, 0.5f), Drop(6, 0), Drop(9, -1) };
        Run(world, 30);
        var falls = bodies.Select(body => 10 - body.Position.Y).ToArray();
        Assert.InRange(falls[0], 1.1f, 1.4f);
        Assert.Equal(falls[0] / 2, falls[1], 0.01f);
        Assert.Equal(0, falls[2], 1e-5f);
        Assert.Equal(-falls[0], falls[3], 0.01f);

        world.CreateStatic(new ColliderShape.Box(new(40, 1, 40)), new(0, 6, 0));
        Run(world, 240);
        Assert.True(bodies[1].IsSleeping);
        var rest = bodies[1].Position.Y;
        bodies[1].GravityScale = -1;
        Run(world, 30);
        Assert.True(bodies[1].Position.Y > rest + 0.5f, "Changing the scale wakes the body.");
    }

    [PhysXFact]
    public void Damping_and_speed_limits_slow_a_body()
    {
        using var world = new PhysicsWorld(new() { Gravity = Vector3.Zero });
        PhysicsBody Launch(float z)
        {
            var body = world.CreateDynamic(new ColliderShape.Sphere(0.5f), new(0, 0, z));
            body.LinearVelocity = new(20, 0, 0);
            body.AngularVelocity = new(0, 50, 0);
            return body;
        }
        var free = Launch(0);
        var damped = Launch(3);
        damped.LinearDamping = 2;
        var limited = Launch(6);
        limited.MaxLinearVelocity = 5;
        limited.MaxAngularVelocity = 7;
        Run(world, 30);
        Assert.Equal(20, free.LinearVelocity.X, 0.01f);
        Assert.InRange(damped.LinearVelocity.X, 5, 9);
        Assert.Equal(5, limited.LinearVelocity.X, 0.05f);
        Assert.InRange(limited.AngularVelocity.Y, 6, 7.05f);
        limited.MaxLinearVelocity = 0;
        limited.LinearVelocity = new(300, 0, 0);
        Run(world, 1);
        Assert.Equal(300, limited.LinearVelocity.X, 0.1f);
    }

    [PhysXFact]
    public void Sleep_and_wake_follow_the_script_and_the_threshold()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(new ColliderShape.Box(new(20, 1, 20)), new(0, -0.5f, 0));
        var hanging = world.CreateDynamic(new ColliderShape.Box(Vector3.One), new(0, 5, 0));
        hanging.Sleep();
        var restless = world.CreateDynamic(new ColliderShape.Box(Vector3.One), new(4, 0.5f, 0));
        restless.SleepThreshold = 0;
        var resting = world.CreateDynamic(new ColliderShape.Box(Vector3.One), new(8, 0.5f, 0));
        Run(world, 240);
        Assert.True(hanging.IsSleeping);
        Assert.Equal(5, hanging.Position.Y);
        Assert.False(restless.IsSleeping);
        Assert.True(resting.IsSleeping);
        hanging.WakeUp();
        Run(world, 30);
        Assert.True(hanging.Position.Y < 4.5f);
    }

    [PhysXFact]
    public void Defaults_match_the_engine_and_bad_values_are_refused()
    {
        using var world = new PhysicsWorld();
        var body = world.CreateDynamic(new ColliderShape.Sphere(1), Vector3.Zero);
        var authored = new BodySettings();
        Assert.Equal((authored.LinearDamping, authored.AngularDamping), (body.LinearDamping, body.AngularDamping));
        Assert.Equal((authored.MaxLinearVelocity, authored.MaxAngularVelocity), (body.MaxLinearVelocity, body.MaxAngularVelocity));
        Assert.Equal(authored.SleepThreshold, body.SleepThreshold, 1e-6f);
        Assert.Equal((authored.SolverPositionIterations, authored.SolverVelocityIterations), (body.SolverPositionIterations, body.SolverVelocityIterations));
        Assert.Equal((authored.CollisionDetection, authored.LockedAxes, authored.GravityScale), (body.CollisionDetection, body.LockedAxes, body.GravityScale));

        Assert.Throws<ArgumentOutOfRangeException>(() => body.LinearDamping = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => body.MaxAngularVelocity = float.NaN);
        Assert.Throws<ArgumentOutOfRangeException>(() => body.GravityScale = float.PositiveInfinity);
        Assert.Throws<ArgumentOutOfRangeException>(() => body.LockedAxes = (BodyAxes)64);
        Assert.Throws<ArgumentOutOfRangeException>(() => body.CollisionDetection = (CollisionDetection)9);
        Assert.Throws<ArgumentOutOfRangeException>(() => body.SetSolverIterations(256, 1));
        var wall = world.CreateStatic(new ColliderShape.Sphere(1), new(5, 0, 0));
        Assert.Throws<InvalidOperationException>(() => wall.LockedAxes = BodyAxes.All);
    }

    [PhysXFact]
    public void A_joint_raises_solver_passes_but_keeps_higher_ones()
    {
        using var world = new PhysicsWorld();
        var low = world.CreateDynamic(new ColliderShape.Sphere(0.5f), Vector3.Zero);
        var high = world.CreateDynamic(new ColliderShape.Sphere(0.5f), new(2, 0, 0));
        high.SetSolverIterations(40, 8);
        world.CreateFixedJoint(low, high, JointFrames.FromWorld(low, high, Vector3.UnitX));
        Assert.Equal((16, 4), (low.SolverPositionIterations, low.SolverVelocityIterations));
        Assert.Equal((40, 8), (high.SolverPositionIterations, high.SolverVelocityIterations));
    }

    private static readonly BodySettings Authored = new()
    {
        Motion = BodyMotion.Dynamic, Mass = 3, LinearDamping = 0.4f, AngularDamping = 0.6f, CollisionDetection = CollisionDetection.Continuous,
        LockedAxes = BodyAxes.PositionZ | BodyAxes.RotationX, GravityScale = 0.25f, MaxLinearVelocity = 40, MaxAngularVelocity = 12,
        StartAsleep = true, SleepThreshold = 0.02f, SolverPositionIterations = 9, SolverVelocityIterations = 3,
        CenterOfMassOffset = new(0, -0.25f, 0), InertiaTensor = new(1, 2, 3),
    };

    [PhysXFact]
    public void An_authored_body_starts_with_its_settings()
    {
        using var world = new PhysicsWorld();
        var node = new Node("Body") { Components = new() { Body = Authored } };
        node.Transform.Position = new(0, 5, 0);
        node.Transform.Scale = new(1, 2, 1);
        var body = PhysicsAuthoring.CreateBody(world, node, Authored, _ => null);
        Assert.True(body.IsSleeping);
        Assert.Equal((3f, 0.4f, 0.6f, 0.25f), (body.Mass, body.LinearDamping, body.AngularDamping, body.GravityScale));
        Assert.Equal((Authored.CollisionDetection, Authored.LockedAxes), (body.CollisionDetection, body.LockedAxes));
        Assert.Equal((40f, 12f, 0.02f), (body.MaxLinearVelocity, body.MaxAngularVelocity, body.SleepThreshold));
        Assert.Equal((9, 3), (body.SolverPositionIterations, body.SolverVelocityIterations));
        Assert.Equal(new Vector3(0, -0.5f, 0), body.CenterOfMassOffset);
        Assert.Equal(new Vector3(0, 4.5f, 0), body.CenterOfMass);
        Assert.Equal(new Vector3(1, 2, 3), body.InertiaTensor);
        Run(world, 30);
        Assert.Equal(5, body.Position.Y);
    }

    [PhysXTheory]
    [InlineData(0.5f, 0)]
    [InlineData(0, 0.7f)]
    [InlineData(0.5f, 0.7f)]
    public void An_inertia_override_acts_about_the_body_axes(float center, float colliderAngle)
    {
        using var world = new PhysicsWorld(new() { Gravity = Vector3.Zero });
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
        {
            var body = world.CreateDynamic(new ColliderShape.Box(new(1, 2, 0.5f)), Vector3.Zero);
            body.Colliders[0].OffsetRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, colliderAngle);
            body.Mass = 1;
            body.AngularDamping = 0;
            if (center != 0) body.CenterOfMassOffset = new(center, center, 0);
            body.InertiaTensor = new(1, 10, 100);
            var centerOfMass = body.CenterOfMass;
            body.ApplyAngularImpulse(axis);
            Run(world, 1);
            Assert.True(Vector3.Distance(axis / new Vector3(1, 10, 100), body.AngularVelocity) < 1e-3f, $"{axis}: {body.AngularVelocity}");
            Assert.Equal(new Vector3(center, center, 0), centerOfMass);
            body.Destroy();
        }
    }

    [PhysXFact]
    public void Numbers_typed_into_the_runtime_inspector_stay_in_their_range()
    {
        using var world = new PhysicsWorld();
        var body = world.CreateDynamic(new ColliderShape.Box(Vector3.One), Vector3.Zero);
        (body.LinearDamping, body.AngularDamping, body.MaxLinearVelocity, body.MaxAngularVelocity, body.SleepThreshold) = (1, 1, 1, 1, 1);
        var joint = world.CreateRevoluteJoint(null, body, JointFrames.FromWorld(null, body, Vector3.Zero));
        joint.SetBreakLimits(1, 1);
        joint.SetMotor(1, 1);

        TypeIntoEveryField("-1", () => PhysicsInspector.DrawBody(body));
        Assert.Equal(-1, body.GravityScale);
        Assert.Equal((0, 0, 0, 0, 0), (body.LinearDamping, body.AngularDamping, body.MaxLinearVelocity, body.MaxAngularVelocity, body.SleepThreshold));
        Assert.True(body.Mass > 0);
        TypeIntoEveryField("1e99", () => PhysicsInspector.DrawBody(body));
        Assert.Equal((10, 100), (body.GravityScale, body.LinearDamping));

        TypeIntoEveryField("-1", () => PhysicsInspector.DrawJoint(joint));
        Assert.Equal((0, 0, -1, 0), (joint.BreakForce, joint.BreakTorque, joint.MotorVelocity, joint.MotorMaxTorque));
    }

    /// <summary>Focuses the widgets one after the other as Tab does, and types <paramref name="text"/> and Enter into each.</summary>
    private static void TypeIntoEveryField(string text, Action draw)
    {
        var previous = ImGui.GetCurrentContext();
        var context = ImGui.CreateContext();
        ImGui.SetCurrentContext(context);
        try
        {
            var io = ImGui.GetIO();
            io.DisplaySize = new(1000, 2000);
            io.Fonts.GetTexDataAsRGBA32(out IntPtr _, out _, out _);
            for (var field = 0; field < 40; field++)
            {
                Frame(field);
                Frame();
                io.AddInputCharactersUTF8(text);
                Frame();
                io.AddKeyEvent(ImGuiKey.Enter, true);
                Frame();
                io.AddKeyEvent(ImGuiKey.Enter, false);
                Frame();
            }
        }
        finally
        {
            ImGui.DestroyContext(context);
            ImGui.SetCurrentContext(previous);
        }

        void Frame(int? focus = null)
        {
            ImGui.NewFrame();
            ImGui.SetNextWindowPos(Vector2.Zero);
            ImGui.SetNextWindowSize(new(1000, 2000));
            ImGui.Begin("Inspector");
            if (focus is { } field) ImGui.SetKeyboardFocusHere(field);
            draw();
            ImGui.End();
            ImGui.EndFrame();
        }
    }

    [Fact]
    public void Settings_round_trip_and_older_files_keep_the_defaults()
    {
        static BodySettings Reload(string json) =>
            SceneSerializer.Load(json, _ => null, _ => null).Root.Children[0].Components!.Body!;
        var scene = new Scene();
        scene.Root.Add(new Node("Body") { Components = new() { Body = Authored } });
        var json = SceneSerializer.Save(scene);
        Assert.Equal(Authored, Reload(json));

        var legacy = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        var body = legacy["root"]!["children"]![0]!["components"]!["body"]!.AsObject();
        foreach (var name in new[] { "linearDamping", "collisionDetection", "lockedAxes", "gravityScale", "maxLinearVelocity", "maxAngularVelocity",
            "startAsleep", "sleepThreshold", "solverPositionIterations", "solverVelocityIterations", "centerOfMassOffset", "inertiaTensor" })
            Assert.True(body.Remove(name), name);
        Assert.Equal(new BodySettings { Motion = BodyMotion.Dynamic, Mass = 3, AngularDamping = 0.6f }, Reload(legacy.ToJsonString()));
    }

    [Fact]
    public void The_editor_edits_and_validates_the_settings()
    {
        var type = ComponentEditing.Find("body");
        var assets = new ProjectAssets(".");
        var node = new Node("Body");
        BodySettings Set(string patch) => (BodySettings)type.Set(node, System.Text.Json.Nodes.JsonNode.Parse(patch)!.AsObject(), assets);

        var body = Set("""{"motion":"Dynamic","lockedAxes":"PositionZ, RotationX","collisionDetection":"Continuous","centerOfMassOffset":{"x":0,"y":-1,"z":0}}""");
        Assert.Equal((BodyAxes.PositionZ | BodyAxes.RotationX, CollisionDetection.Continuous), (body.LockedAxes, body.CollisionDetection));
        Assert.Equal(new Vector3(0, -1, 0), body.CenterOfMassOffset);
        Assert.Null(Set("""{"centerOfMassOffset":null}""").CenterOfMassOffset);
        foreach (var bad in new[] { """{"lockedAxes":64}""", """{"linearDamping":-1}""", """{"maxAngularVelocity":-1}""", """{"sleepThreshold":-1}""",
            """{"solverPositionIterations":0}""", """{"solverVelocityIterations":256}""", """{"inertiaTensor":{"x":0,"y":1,"z":1}}""" })
            Assert.Throws<ArgumentException>(() => Set(bad));
    }
}
