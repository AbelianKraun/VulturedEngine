using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

public sealed class FluidTests
{
    private const float Step = 1f / 60;

    internal static AppServices Services(Scene scene) =>
        new(null!, scene, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!);

    internal static Node Solid(Scene scene, string name, Vector3 position, BodySettings body, Quaternion? rotation = null)
    {
        var node = scene.Root.Add(new Node(name) { Components = new() { Body = body } });
        node.Transform.Position = position;
        node.Transform.Rotation = rotation ?? Quaternion.Identity;
        return node;
    }

    /// <summary>An open box of static walls 0.2 m thick whose inside spans <paramref name="inner"/> with its floor at y = 0.</summary>
    internal static void Container(Scene scene, Vector2 inner, float height)
    {
        const float wall = 0.2f;
        Solid(scene, "Floor", new(0, -wall / 2, 0), new() { BoxSize = new(inner.X + 2 * wall, wall, inner.Y + 2 * wall) });
        Solid(scene, "Left", new(-(inner.X + wall) / 2, height / 2, 0), new() { BoxSize = new(wall, height, inner.Y + 2 * wall) });
        Solid(scene, "Right", new((inner.X + wall) / 2, height / 2, 0), new() { BoxSize = new(wall, height, inner.Y + 2 * wall) });
        Solid(scene, "Back", new(0, height / 2, -(inner.Y + wall) / 2), new() { BoxSize = new(inner.X, height, wall) });
        Solid(scene, "Front", new(0, height / 2, (inner.Y + wall) / 2), new() { BoxSize = new(inner.X, height, wall) });
    }

    internal static FluidVolume Liquid(Scene scene, Vector3 position, FluidSettings settings, string name = "Liquid")
    {
        var node = scene.Root.Add(new Node(name) { Components = new() { Fluid = settings } });
        node.Transform.Position = position;
        scene.UpdateFluids(0);
        return node.Runtime.Fluid!;
    }

    internal static void Run(Scene scene, float seconds, float frame = Step)
    {
        for (var t = 0f; t < seconds - frame / 2; t += frame) scene.UpdateFluids(frame);
    }

    private static float KineticEnergy(FluidVolume volume)
    {
        var sum = 0f;
        foreach (var v in volume.Velocities) sum += 0.5f * volume.ParticleMass * v.LengthSquared();
        return sum;
    }

    [Fact]
    public void A_box_of_liquid_dropped_into_a_container_settles_inside_at_rest_density()
    {
        var scene = new Scene();
        Container(scene, new(1, 1), 3);
        var liquid = Liquid(scene, new(0, 1.5f, 0), new() { Size = new(0.8f, 0.8f, 0.8f) });
        var count = liquid.Count;
        Assert.Equal(512, count);

        Run(scene, 1);
        var moving = KineticEnergy(liquid);
        Run(scene, 3);
        var settled = KineticEnergy(liquid);

        Assert.Equal(count, liquid.Count);
        Assert.True(settled < moving * 0.25f, $"kinetic energy {moving} J after 1 s, {settled} J after 4 s");
        var r = liquid.ParticleRadius;
        Assert.All(liquid.Positions.ToArray(), p =>
        {
            Assert.InRange(p.X, -0.5f + r * 0.5f, 0.5f - r * 0.5f);
            Assert.InRange(p.Z, -0.5f + r * 0.5f, 0.5f - r * 0.5f);
            Assert.InRange(p.Y, r * 0.5f, 3);
        });
        // Packed at rest spacing the liquid fills count × (2r)³ = 0.512 m³, a column 0.512 m deep over the 1 m² floor.
        // Particle centres spread evenly through a column average half its depth.
        var meanHeight = liquid.Positions.ToArray().Average(p => p.Y);
        var density = 1000 * 0.512f / (2 * meanHeight);
        Assert.InRange(density, 950, 1050);
    }

    [Theory]
    [InlineData(BodyShape.Sphere)]
    [InlineData(BodyShape.Box)]
    [InlineData(BodyShape.Capsule)]
    public void Poured_liquid_flows_around_a_solid_and_never_ends_inside_it(BodyShape shape)
    {
        var scene = new Scene();
        Solid(scene, "Ground", new(0, -0.5f, 0), new() { BoxSize = new(8, 1, 8) });
        var rotation = Quaternion.CreateFromYawPitchRoll(0.4f, 0.3f, 0.2f);
        var solid = Solid(scene, "Solid", new(0, 0.6f, 0), new() { Shape = shape, Radius = 0.3f, Height = 1, BoxSize = new(0.6f, 0.5f, 0.7f) }, rotation);
        var liquid = Liquid(scene, new(0.05f, 1.6f, 0), new() { Size = new(0.6f, 0.4f, 0.6f) });
        var collider = new FluidCollider
        {
            Shape = shape switch { BodyShape.Sphere => FluidColliderShape.Sphere, BodyShape.Box => FluidColliderShape.Box, _ => FluidColliderShape.Capsule },
            Position = solid.Transform.Position, Rotation = rotation,
            Size = shape switch { BodyShape.Box => new(0.3f, 0.25f, 0.35f), BodyShape.Capsule => new(0.3f, 0.2f, 0), _ => new(0.3f, 0, 0) },
        };

        for (var frame = 0; frame < 150; frame++)
        {
            scene.UpdateFluids(Step);
            foreach (var p in liquid.Positions)
            {
                Assert.True(collider.SignedDistance(p, out _) > 0.5f * liquid.ParticleRadius, $"particle {p} inside the {shape}");
                Assert.True(p.Y > 0.5f * liquid.ParticleRadius, $"particle {p} under the ground");
            }
        }
        Assert.True(liquid.Positions.ToArray().Count(p => p.Y < 0.2f) > liquid.Count / 2, "most of the liquid reached the ground");
    }

    [Fact]
    public void Liquid_rests_on_terrain()
    {
        var scene = new Scene();
        var heights = new float[17 * 17];
        for (var z = 0; z < 17; z++)
            for (var x = 0; x < 17; x++) heights[z * 17 + x] = 0.1f * x;
        var terrain = new Heightfield(heights, 17, 0.5f, new Vector2(-4));
        var liquid = Liquid(scene, new(0, 2, 0), new() { Size = new(0.4f, 0.4f, 0.4f) });
        for (var frame = 0; frame < 120; frame++)
        {
            scene.UpdateFluids(Step, terrain);
            foreach (var p in liquid.Positions)
                Assert.True(p.Y > terrain.GetHeight(p.X, p.Z), $"particle {p} under the terrain");
        }
        // The slope rises towards +X, so the liquid runs downhill.
        Assert.True(liquid.Positions.ToArray().Average(p => p.X) < -0.2f);
    }

    [Fact]
    public void Frame_rate_does_not_change_the_result_and_runs_repeat_exactly()
    {
        Vector3[] Simulate(float frame, int frames)
        {
            var scene = new Scene();
            Container(scene, new(1, 1), 2);
            var liquid = Liquid(scene, new(0, 1, 0), new() { Size = new(0.6f, 0.6f, 0.6f), EmissionRate = 60, Vorticity = 1 });
            for (var i = 0; i < frames; i++) scene.UpdateFluids(frame);
            return liquid.Positions.ToArray();
        }

        var thirty = Simulate(1f / 30, 30);
        var sixty = Simulate(1f / 60, 60);
        Assert.Equal(thirty, sixty);
        Assert.Equal(sixty, Simulate(1f / 60, 60));
    }

    [Fact]
    public void Emission_pours_at_the_rate_along_local_minus_z_until_a_cap()
    {
        var scene = new Scene();
        var liquid = Liquid(scene, new(0, 5, 0), new() { Fill = FluidFill.None, EmissionRate = 120, EmissionSpeed = 3, MaxParticles = 1000, GravityScale = 0, Bounds = new(100) });
        liquid.Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        Assert.Equal(0, liquid.Count);

        Run(scene, 0.5f);
        Assert.Equal(60, liquid.Count);
        // A quarter turn about Y points local −Z along world −X.
        Assert.All(liquid.Velocities.ToArray(), v => Assert.True(v.X < -2, $"velocity {v}"));

        Run(scene, 10);
        Assert.Equal(1000, liquid.Count);

        scene.Fluids = scene.Fluids with { MaxParticles = 400 };
        Run(scene, Step);
        Assert.Equal(400, liquid.Count);
    }

    [Fact]
    public void The_scene_cap_serves_volumes_in_hierarchy_order()
    {
        var scene = new Scene { Fluids = new() { MaxParticles = 700 } };
        var first = Liquid(scene, new(-3, 0, 0), new() { Size = new(0.5f, 0.5f, 0.5f), GravityScale = 0 }, "First");
        var second = Liquid(scene, new(3, 0, 0), new() { Size = new(0.5f, 0.5f, 0.5f), GravityScale = 0 }, "Second");
        Run(scene, Step);
        Assert.Equal(125, first.Count);
        Assert.Equal(125, second.Count);

        Assert.Equal(575, first.AddBox(new(-3, 2, 0), new(1, 1, 1)));
        Run(scene, Step);
        Assert.Equal(700, first.Count);
        Assert.Equal(0, second.Count);
        Assert.Equal(0, second.AddBox(new(3, 2, 0), new(1, 1, 1)));
    }

    [Fact]
    public void Lifetime_and_kill_bounds_remove_particles()
    {
        var scene = new Scene();
        var aging = Liquid(scene, new(0, 0, 0), new() { Fill = FluidFill.None, GravityScale = 0, Lifetime = 0.5f }, "Aging");
        aging.Emit(new(0, 0, 0), Vector3.Zero);
        Run(scene, 0.4f);
        Assert.Equal(1, aging.Count);
        Run(scene, 0.2f);
        Assert.Equal(0, aging.Count);

        var bounded = Liquid(scene, new(10, 0, 0), new() { Fill = FluidFill.None, Bounds = new(1, 1, 1) }, "Bounded");
        bounded.Emit(new(10, 0.5f, 0), Vector3.Zero);
        bounded.Emit(new(10.5f, 0, 0), new(5, 0, 0));
        Run(scene, 0.4f);
        Assert.Equal(1, bounded.Count);
        Run(scene, 0.4f);
        Assert.Equal(0, bounded.Count);
    }

    [Fact]
    public void Editing_the_fill_before_play_rebuilds_it_and_stepping_keeps_the_liquid()
    {
        var scene = new Scene();
        var liquid = Liquid(scene, new(0, 1, 0), new() { Size = new(0.4f, 0.4f, 0.4f) });
        Assert.Equal(64, liquid.Count);
        Assert.False(liquid.Simulated);

        liquid.Settings = liquid.Settings with { Size = new(0.6f, 0.6f, 0.6f) };
        scene.UpdateFluids(0);
        Assert.Equal(216, liquid.Count);
        liquid.Node.Transform.Position = new(2, 1, 0);
        scene.UpdateFluids(0);
        Assert.Equal(2, liquid.Bounds.Center.X, 3);

        scene.UpdateFluids(Step);
        Assert.True(liquid.Simulated);
        liquid.Settings = liquid.Settings with { Size = new(0.2f, 0.2f, 0.2f), MaxParticles = 100 };
        scene.UpdateFluids(Step);
        Assert.Equal(100, liquid.Count);
    }

    [Fact]
    public void Invalid_settings_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new FluidSettings { ParticleRadius = 0 }.Validate());
        Assert.Throws<ArgumentException>(() => new FluidSettings { MaxParticles = 0 }.Validate());
        Assert.Throws<ArgumentException>(() => new FluidSettings { RefractionIndex = 0.5f }.Validate());
        Assert.Throws<ArgumentException>(() => new FluidSceneSettings { Substeps = 0 }.Validate());
        Assert.Throws<ArgumentException>(() => new FluidSceneSettings { SmoothingRadius = 9 }.Validate());
        Assert.Throws<ArgumentException>(() => new FluidSceneSettings { SmoothingIterations = 0 }.Validate());
        new FluidSceneSettings { SmoothingRadius = 0, SmoothingIterations = 4 }.Validate();
        new FluidSettings().Validate();
        new FluidSceneSettings().Validate();
    }

    [Fact]
    public void A_behaviour_adds_liquid_pours_splashes_tunes_and_removes_it()
    {
        var scene = new Scene();
        Container(scene, new(2, 2), 2);
        var node = scene.Root.Add(new Node("Tank"));
        node.Transform.Position = new(0, 1, 0);
        var services = Services(scene);
        using var scripts = new ScriptSession(scene, null!, services, null);
        var script = scripts.Add(node, new FluidTank());

        var liquid = services.GetFluid(node);
        Assert.Same(script.Liquid, liquid);
        Assert.Equal(125 + 20, liquid!.Count);

        scripts.Update(new Time());
        Assert.True(script.Splashed > 0);
        Assert.All(liquid.Velocities.ToArray()[..1], v => Assert.True(v.Y > 1));
        Assert.Equal(0, node.Components!.Fluid!.GravityScale);

        // Without gravity the liquid does not fall; with it, a sixth of a second would drop it 0.14 m.
        var height = liquid.Positions.ToArray().Average(p => p.Y);
        for (var i = 0; i < 10; i++) scene.UpdateFluids(Step);
        Assert.InRange(liquid.Positions.ToArray().Average(p => p.Y), height - 0.03f, height + 0.3f);

        node.Components = node.Components with { Fluid = null };
        Assert.Null(services.GetFluid(node));
    }

    [Fact]
    public void Clearing_the_scene_restores_the_default_fluid_settings()
    {
        var scene = new Scene { Fluids = new() { Substeps = 2 } };
        scene.Clear();
        Assert.Equal(new FluidSceneSettings(), scene.Fluids);
    }

    /// <summary>Example script: fills its node with a small tank, pours a jet, splashes it and turns gravity off.</summary>
    private sealed class FluidTank : Behaviour
    {
        public FluidVolume Liquid { get; private set; } = null!;
        public int Splashed { get; private set; }

        public override void Start()
        {
            Node.Components = (Node.Components ?? new()) with { Fluid = new FluidSettings { Size = new(0.5f, 0.5f, 0.5f), Viscosity = 0.05f } };
            Liquid = App.GetFluid(Node)!;
            Liquid.Emit(20, Node.WorldMatrix.Translation + new Vector3(0, 0.6f, 0), Vector3.Zero, 0.15f);
        }

        public override void Update(Time time)
        {
            Splashed = Liquid.ApplyImpulse(Liquid.Positions[0], 0.3f, new Vector3(0, 3, 0));
            Liquid.Settings = Liquid.Settings with { GravityScale = 0 };
        }
    }
}

[Collection("Physics")]
public sealed class FluidCouplingTests
{
    private const float Step = 1f / 60;

    // Steps physics and liquid as the engine does in a frame: bodies first, then the liquid pushes them.
    private static void Run(Scene scene, PhysicsWorld world, Dictionary<Node, PhysicsBody> bodies, float seconds)
    {
        for (var t = 0f; t < seconds; t += Step)
        {
            world.Advance(Step);
            foreach (var (node, body) in bodies)
                if (body.IsDynamic)
                {
                    node.Transform.Position = body.Position;
                    node.Transform.Rotation = body.Rotation;
                }
            scene.UpdateFluids(Step);
        }
    }

    private static Dictionary<Node, PhysicsBody> Bodies(Scene scene, PhysicsWorld world)
    {
        var bodies = new Dictionary<Node, PhysicsBody>();
        foreach (var node in scene.Root.Children)
            if (node.Components?.Body is { } settings) bodies[node] = PhysicsAuthoring.CreateBody(world, node, settings, _ => null);
        scene.FluidBodies = node => bodies.GetValueOrDefault(node);
        return bodies;
    }

    [PhysXFact]
    public void A_box_floating_on_still_liquid_comes_to_rest()
    {
        using var world = new PhysicsWorld();
        var scene = new Scene();
        FluidTests.Container(scene, new(1.2f, 1), 1.4f);
        FluidTests.Liquid(scene, new(0, 0.255f, 0), new() { ParticleRadius = 0.03f, Size = new(1.2f, 0.45f, 1), MaxParticles = 8000 });
        var crate = FluidTests.Solid(scene, "Crate", new(0.1f, 0.5f, 0), new() { Motion = BodyMotion.Dynamic, BoxSize = new(0.22f), Mass = 8 });
        var bodies = Bodies(scene, world);
        Run(scene, world, bodies, 8);
        var linear = new List<float>();
        var angular = new List<float>();
        for (var i = 0; i < 4 * 60; i++)
        {
            Run(scene, world, bodies, Step / 2);
            linear.Add(bodies[crate].LinearVelocity.Length());
            angular.Add(bodies[crate].AngularVelocity.Length());
        }
        angular.Sort();

        // 8 kg in a 0.22 m cube floats in the 0.4 m deep liquid, its centre about 0.38 m up.
        Assert.InRange(bodies[crate].Position.Y, 0.35f, 0.45f);
        Assert.InRange(linear.Max(), 0, 0.01f);
        Assert.InRange(angular[angular.Count / 2], 0, 0.05f);
        Assert.InRange(angular[angular.Count * 95 / 100], 0, 0.15f);
    }

    [PhysXFact]
    public void A_light_box_near_the_bottom_floats_up_to_the_surface()
    {
        float Height(bool liquid)
        {
            using var world = new PhysicsWorld();
            var scene = new Scene();
            FluidTests.Container(scene, new(1.2f, 1.2f), 2);
            // A particle diameter above the floor, so liquid is under it: a box lying flat on the floor has none to lift it.
            var crate = FluidTests.Solid(scene, "Crate", new(0, 0.3f, 0), new() { Motion = BodyMotion.Dynamic, BoxSize = new(0.4f), Mass = 20 });
            if (liquid) FluidTests.Liquid(scene, new(0, 0.5f, 0), new() { Size = new(1.2f, 1, 1.2f) });
            var bodies = Bodies(scene, world);
            Run(scene, world, bodies, 10);
            return bodies[crate].Position.Y;
        }

        // 20 kg in 0.064 m³ is a third as dense as water: it floats a third submerged in the metre-deep liquid, its
        // centre about 1.05 m up. Without liquid it lies on the floor, its centre 0.2 m up.
        Assert.InRange(Height(liquid: false), 0.18f, 0.22f);
        Assert.InRange(Height(liquid: true), 0.9f, 1.2f);
    }

    [PhysXFact]
    public void A_stream_pushes_a_ball_along()
    {
        using var world = new PhysicsWorld();
        var scene = new Scene();
        FluidTests.Solid(scene, "Ground", new(0, -0.5f, 0), new() { BoxSize = new(10, 1, 10) });
        var ball = FluidTests.Solid(scene, "Ball", new(0, 0.25f, 0), new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Radius = 0.25f, Mass = 2 });
        var hose = FluidTests.Liquid(scene, new(-1, 0.25f, 0), new()
        {
            Fill = FluidFill.None, EmissionRate = 600, EmissionRadius = 0.1f, EmissionSpeed = 6, Lifetime = 2,
        });
        hose.Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2);
        var bodies = Bodies(scene, world);
        Run(scene, world, bodies, 2);
        Assert.True(bodies[ball].Position.X > 0.3f, $"ball at {bodies[ball].Position}");
    }
}
