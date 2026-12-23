using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Bodies floating on Water components: waterlines, rest, waves, currents, and a boat driven from a script.</summary>
[Collection("Physics")]
public sealed class BuoyancyTests
{
    private static Node Pool(ForceStage stage, WaterSettings? settings = null, float level = 0) =>
        stage.Add("Pool", new() { Water = (settings ?? new()) with { Shape = WaterShape.Rectangle, Size = new(40, 40) } }, new(0, level, 0));

    private static Node Float(ForceStage stage, Vector3 position, Vector3 size, float density) => stage.Add("Crate", new()
    {
        Body = new() { Motion = BodyMotion.Dynamic, BoxSize = size, Mass = density * size.X * size.Y * size.Z },
    }, position);

    [PhysXTheory]
    [InlineData(300)]
    [InlineData(500)]
    [InlineData(800)]
    public void A_dropped_crate_settles_at_its_waterline_and_rests(float density)
    {
        using var stage = new ForceStage();
        Pool(stage, level: 2);
        var body = stage.Body(Float(stage, new(0.3f, 4, -0.2f), new(1.2f, 0.6f, 1.2f), density));
        stage.Run(12);
        // The share of the crate that is under is its density over the water's.
        Assert.Equal(2 + 0.3f - 0.6f * density / 1000, body.Position.Y, 0.01f);
        var low = float.PositiveInfinity;
        var high = float.NegativeInfinity;
        stage.Run(3, () =>
        {
            Assert.InRange(body.LinearVelocity.Length(), 0, 0.01f);
            Assert.InRange(body.AngularVelocity.Length(), 0, 0.01f);
            (low, high) = (MathF.Min(low, body.Position.Y), MathF.Max(high, body.Position.Y));
        });
        Assert.InRange(high - low, 0, 0.002f);
        Assert.True(body.IsSleeping, "A crate at rest sleeps.");
    }

    [PhysXTheory]
    [InlineData(1)]
    [InlineData(20)]
    public void A_nearly_weightless_ball_sits_on_the_water_without_bouncing(float mass)
    {
        using var stage = new ForceStage();
        Pool(stage);
        var ball = stage.Body(stage.Add("Ball", new() { Body = new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Radius = 0.6f, Mass = mass } }, new(0, 1.5f, 0)));
        var top = 0f;
        stage.Run(1);
        stage.Run(9, () => top = MathF.Max(top, ball.Position.Y));
        Assert.InRange(top, 0, 1);
        Assert.InRange(ball.LinearVelocity.Length(), 0, 0.02f);
        Assert.InRange(ball.Position.Y, 0.3f, 0.61f);
    }

    [PhysXTheory]
    [InlineData(1, -1)]
    [InlineData(1, -20)]
    [InlineData(100, -3)]
    public void A_light_body_released_under_water_surfaces_without_being_thrown_out(float mass, float depth)
    {
        using var stage = new ForceStage();
        stage.Add("Sea", new() { Water = new() });
        var body = stage.Body(stage.Add("Crate", new() { Body = new() { Motion = BodyMotion.Dynamic, Mass = mass } }, new(0, depth, 0)));
        var (top, fastest) = (depth, 0f);
        stage.Run(8, () => (top, fastest) = (MathF.Max(top, body.Position.Y), MathF.Max(fastest, body.LinearVelocity.Length())));
        Assert.InRange(top, 0, 3);
        Assert.InRange(fastest, 0.5f, 10);
        stage.Run(10);
        Assert.InRange(body.Position.Y, 0.3f, 0.6f);
        Assert.InRange(body.LinearVelocity.Length(), 0, 0.05f);
    }

    [PhysXFact]
    public void A_crate_deep_in_a_raised_pool_floats_there_and_not_on_the_sea_below()
    {
        using var stage = new ForceStage();
        stage.Floor();
        stage.Add("Sea", new() { Water = new() });
        Pool(stage, level: 3);
        var body = stage.Body(Float(stage, new(0, 1, 0), Vector3.One, 500));
        stage.Run(10);
        Assert.Equal(3, body.Position.Y, 0.05f);
    }

    [PhysXFact]
    public void Heavy_bodies_sink_and_a_script_refloats_them_by_density_or_denser_water()
    {
        using var stage = new ForceStage();
        stage.Floor(-3);
        var pool = Pool(stage);
        var body = stage.Body(Float(stage, Vector3.Zero, Vector3.One, 2000));
        stage.Run(6);
        Assert.Equal(-2.5f, body.Position.Y, 0.02f);
        Assert.True(body.IsSleeping);

        body.BuoyancyDensity = 500;
        stage.Run(12);
        Assert.InRange(body.Position.Y, -0.1f, 0.1f);

        body.BuoyancyDensity = 0;
        stage.Run(6);
        Assert.Equal(-2.5f, body.Position.Y, 0.02f);

        var water = stage.App.GetWater(pool)!;
        water.Settings = water.Settings with { Density = 4000 };
        stage.Run(12);
        Assert.InRange(body.Position.Y, -0.1f, 0.1f);

        water.Settings = water.Settings with { Buoyancy = false };
        stage.Run(3);
        Assert.Equal(-2.5f, body.Position.Y, 0.02f);
    }

    [PhysXFact]
    public void A_floating_crate_follows_the_level_and_falls_when_the_water_goes()
    {
        using var stage = new ForceStage();
        stage.Floor(-2);
        var pool = Pool(stage);
        var body = stage.Body(Float(stage, Vector3.Zero, new(1.5f, 0.5f, 1.5f), 500));
        stage.Run(8);
        Assert.True(body.IsSleeping);
        stage.App.GetWater(pool)!.Level = 1;
        stage.Run(10);
        Assert.Equal(1, body.Position.Y, 0.02f);

        pool.Components = null;
        stage.Run(3);
        Assert.Equal(-1.75f, body.Position.Y, 0.02f);
    }

    [PhysXFact]
    public void A_tilted_plank_rights_itself_and_an_offset_load_leans()
    {
        using var stage = new ForceStage();
        Pool(stage);
        var node = Float(stage, new(0, 0.5f, 0), new(4, 0.3f, 1), 400);
        node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        var body = stage.Body(node);
        stage.Run(10);
        Assert.True(Up(body).Y > 0.9999f, $"{Up(body)}");
        body.CenterOfMassOffset = new(0.3f, 0, 0);
        stage.Run(10);
        Assert.InRange(Up(body).X, 0.02f, 0.3f);

        static Vector3 Up(PhysicsBody body) => Vector3.Transform(Vector3.UnitY, body.Rotation);
    }

    [PhysXFact]
    public void The_current_carries_a_crate_and_a_script_field_bends_it()
    {
        using var stage = new ForceStage();
        var pool = Pool(stage, new() { CurrentSpeed = 1, CurrentDirectionDegrees = 90 });
        pool.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var body = stage.Body(Float(stage, Vector3.Zero, new(1, 0.5f, 1), 500));
        stage.Run(12);
        // Local +Z of the turned node is the world's +X.
        Assert.Equal(1, body.LinearVelocity.X, 0.02f);
        Assert.Equal(0, body.LinearVelocity.Z, 0.02f);

        stage.App.GetWater(pool)!.CurrentField = _ => new(0, 0, -0.5f);
        stage.Run(12);
        Assert.Equal(-0.5f, body.LinearVelocity.Z, 0.02f);
        Assert.Equal(0, body.LinearVelocity.X, 0.02f);
    }

    [PhysXFact]
    public void Bodies_ride_the_waves_and_only_inside_the_outline()
    {
        using var stage = new ForceStage();
        var sea = Pool(stage, new() { Waves = WaterWaves.Ocean, Preset = WaterPreset.Gerstner });
        var body = stage.Body(Float(stage, Vector3.Zero, new(1.5f, 0.4f, 1.5f), 500));
        var outside = stage.Body(Float(stage, new(25, 0, 0), Vector3.One, 500));
        var water = stage.App.GetWater(sea)!;
        var (low, high, gap) = (0f, 0f, 0f);
        stage.Run(4, () => water.AdvanceClock(ForceStage.Frame));
        stage.Run(12, () =>
        {
            water.AdvanceClock(ForceStage.Frame);
            (low, high) = (MathF.Min(low, body.Position.Y), MathF.Max(high, body.Position.Y));
            gap = MathF.Max(gap, MathF.Abs(body.Position.Y - water.GetHeight(body.Position.X, body.Position.Z)));
        });
        Assert.True(high - low > 0.1f, $"The crate rises and falls by {high - low}.");
        Assert.True(gap < 0.35f, $"The crate stays {gap} m from the surface.");
        Assert.True(outside.Position.Y < -50);
    }

    /// <summary>The example script of a boat: a propeller at the stern that a rudder turns, both in the water or nothing happens.</summary>
    private sealed class Tug : Behaviour
    {
        public float Throttle, Rudder;

        public override void FixedUpdate(Time time)
        {
            if (App.GetBody(Node) is not { } hull) return;
            var forward = Vector3.Transform(-Vector3.UnitZ, hull.Rotation);
            var stern = hull.Position - forward * 1.5f - Vector3.UnitY * 0.2f;
            if (App.WaterAt(stern)?.GetHeight(stern.X, stern.Z) is not { } height || !(height > stern.Y)) return;
            var thrust = Vector3.Transform(forward, Quaternion.CreateFromAxisAngle(Vector3.UnitY, Rudder * 0.5f));
            hull.ApplyImpulseAt(thrust * (Throttle * hull.Mass * 2 * time.Delta), stern);
        }
    }

    [PhysXFact]
    public void A_boat_drives_and_steers_from_a_script()
    {
        using var stage = new ForceStage();
        Pool(stage);
        var node = Float(stage, Vector3.Zero, new(1.4f, 0.6f, 3), 400);
        var body = stage.Body(node);
        var tug = stage.App.AddBehaviour<Tug>(node, tug => tug.Throttle = 1);
        stage.Run(4);
        Assert.True(body.Position.Z < -4 && MathF.Abs(body.Position.X) < 0.2f, $"{body.Position}");
        tug.Rudder = 1;
        stage.Run(1.5f);
        var heading = Vector3.Transform(-Vector3.UnitZ, body.Rotation);
        Assert.True(heading.X > 0.2f, $"{heading}");
        Assert.True(Vector3.Transform(Vector3.UnitY, body.Rotation).Y > 0.9f);
    }

    [Fact]
    public void Mesh_water_has_the_height_of_the_triangle_above_the_point()
    {
        // A square ring, ten metres wide with a four metre hole, that climbs along X.
        var mesh = new MeshData();
        for (var z = 0; z <= 10; z++)
        for (var x = 0; x <= 10; x++)
            mesh.Vertices.Add(new Vertex(new(x - 5, x * 0.1f, z - 5), Vector3.UnitY, Vector2.Zero, Vector4.UnitX));
        for (var z = 0; z < 10; z++)
        for (var x = 0; x < 10; x++)
        {
            if (x is >= 3 and < 7 && z is >= 3 and < 7) continue;
            var a = (uint)(z * 11 + x);
            mesh.Indices.AddRange([a, a + 11, a + 1, a + 1, a + 11, a + 12]);
        }
        var node = new Node("River") { Components = new() { Water = new() { Shape = WaterShape.Mesh } } };
        node.AddMeshRenderer(new Mesh(null, mesh, MeshUsage.Static));
        node.Transform.Position = new(100, 2, 0);
        node.Transform.Scale = new(2, 1, 1);
        var water = node.Runtime.Water!;
        for (var z = -5.3f; z < 5.5f; z += 0.29f)
        for (var x = -5.3f; x < 5.5f; x += 0.29f)
        {
            var inside = MathF.Abs(x) < 5 && MathF.Abs(z) < 5 && !(MathF.Abs(x) < 2 && MathF.Abs(z) < 2);
            var height = water.GetHeight(100 + 2 * x, z);
            Assert.True(inside ? MathF.Abs(height - 2 - (x + 5) * 0.1f) < 1e-3f : float.IsNaN(height), $"{height} at {x}, {z}");
        }
    }

    [PhysXFact]
    public void Volume_follows_the_shapes()
    {
        using var world = new PhysicsWorld();
        var body = world.CreateDynamic(new ColliderShape.Box(new(1, 2, 3)), Vector3.Zero);
        Assert.Equal(6, body.Volume, 1e-3f);
        body.Colliders[0].Shape = new ColliderShape.Capsule(0.5f, 2);
        Assert.Equal(MathF.PI * 0.25f + MathF.PI / 6, body.Volume, 1e-3f);
        body.AddCollider(new ColliderShape.Sphere(9), isTrigger: true);
        var (center, half, _) = body.Bulk;
        Assert.Equal(0, center.Length(), 1e-3f);
        Assert.Equal(new Vector3(0.5f, 1, 0.5f), half, (a, b) => Vector3.Distance(a, b) < 1e-3f);
        body.Colliders[0].Shape = new ColliderShape.Convex(MeshData.Cube(2));
        Assert.Equal(8, body.Volume, 1e-2f);
        Assert.Throws<ArgumentOutOfRangeException>(() => body.BuoyancyDensity = -1);
    }
}
