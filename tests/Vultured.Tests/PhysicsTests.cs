using System.Diagnostics;
using System.Numerics;
using Vultured.Ecs;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Skips the test, with the reason, when libmagicphysx.dll has not been built on this machine.</summary>
public sealed class PhysXFactAttribute : FactAttribute
{
    public PhysXFactAttribute()
    {
        if (!PhysicsWorld.IsNativeAvailable)
            Skip = "libmagicphysx.dll is not built: run tools/build-physx.ps1 (needs Rust and the Visual Studio C++ tools).";
    }
}

public class FixedTimestepTests
{
    [Theory]
    [InlineData(1f / 60f, 1)]
    [InlineData(1f / 30f, 2)]
    [InlineData(1f / 120f, 0)]
    [InlineData(0.05f, 3)]
    [InlineData(0f, 0)]
    [InlineData(-1f, 0)]
    public void Single_frame_runs_the_whole_steps_it_covers(float frame, int expected) =>
        Assert.Equal(expected, new FixedTimestep().Advance(frame));

    [Fact]
    public void Leftover_time_carries_over_and_becomes_alpha()
    {
        var timestep = new FixedTimestep(stepSeconds: 0.01f);
        Assert.Equal(1, timestep.Advance(0.015f));
        Assert.Equal(0.5f, timestep.Alpha, 3);
        Assert.Equal(1, timestep.Advance(0.006f));
        Assert.Equal(0.1f, timestep.Alpha, 3);
    }

    [Fact]
    public void Many_small_frames_add_up_to_the_same_steps_as_the_total_time()
    {
        var timestep = new FixedTimestep();
        var steps = 0;
        for (var i = 0; i < 600; i++) steps += timestep.Advance(1f / 144f);
        // 600 frames at 144 Hz is 4.1667 s, which holds 250 steps of 1/60 s.
        Assert.Equal(250, steps);
    }

    [Fact]
    public void A_long_stall_is_capped_and_its_excess_time_dropped()
    {
        var timestep = new FixedTimestep(maxStepsPerFrame: 5);
        Assert.Equal(5, timestep.Advance(2f));
        Assert.Equal(0f, timestep.Alpha);
    }
}

[Collection("Physics")]
public class PhysicsTests
{
    private const float Frame = 1f / 60f;
    private static readonly ColliderShape Floor = new ColliderShape.Box(new Vector3(20, 1, 20));

    private static PhysicsMaterial Dead(PhysicsWorld world) => world.CreateMaterial(0.8f, 0.8f, 0f);

    private static void Run(PhysicsWorld world, float seconds)
    {
        for (var t = 0f; t < seconds; t += Frame) world.Advance(Frame);
    }

    [PhysXFact]
    public void Sphere_dropped_on_a_box_comes_to_rest_on_top()
    {
        using var world = new PhysicsWorld();
        var material = Dead(world);
        world.CreateStatic(Floor, new Vector3(0, -0.5f, 0), material: material);
        var ball = world.CreateDynamic(new ColliderShape.Sphere(0.5f), new Vector3(0, 3, 0), material: material);

        Run(world, 4f);

        Assert.Equal(0.5f, ball.Position.Y, 0.02f);
        Assert.Equal(0f, ball.Position.X, 0.02f);
        Assert.True(ball.LinearVelocity.Length() < 0.05f);
    }

    [PhysXFact]
    public void Raycast_hits_the_right_body_at_the_right_distance()
    {
        using var world = new PhysicsWorld();
        var near = world.CreateStatic(new ColliderShape.Box(new Vector3(2, 2, 2)), new Vector3(0, 0, 0));
        var far = world.CreateStatic(new ColliderShape.Box(new Vector3(2, 2, 2)), new Vector3(10, 0, 0));

        Assert.True(world.Raycast(new Vector3(10, 5, 0), -Vector3.UnitY, 100, out var hit));
        Assert.Same(far, hit.Body);
        Assert.Equal(4f, hit.Distance, 0.001f);
        Assert.Equal(new Vector3(10, 1, 0), hit.Point);
        Assert.Equal(Vector3.UnitY, hit.Normal);

        Assert.True(world.Raycast(new Vector3(-5, 0.2f, 0), Vector3.UnitX * 3, 100, out hit));
        Assert.Same(near, hit.Body);
        Assert.Equal(4f, hit.Distance, 0.001f);
        Assert.Equal(-Vector3.UnitX, hit.Normal);

        Assert.False(world.Raycast(new Vector3(0, 5, 0), -Vector3.UnitY, 3, out _));
        Assert.False(world.Raycast(new Vector3(0, 5, 5), -Vector3.UnitY, 100, out _));
    }

    [PhysXFact]
    public void Advance_runs_the_expected_number_of_fixed_steps()
    {
        using var world = new PhysicsWorld();
        Assert.Equal(0, world.Advance(0.005f));
        Assert.Equal(1, world.Advance(0.0125f));
        Assert.Equal(2, world.Advance(2 * Frame));
        Assert.Equal(3, world.StepCount);
    }

    [PhysXFact]
    public void Capsule_collider_lies_along_Y_like_the_capsule_mesh()
    {
        const float radius = 0.4f, height = 2f;
        var mesh = MeshData.Capsule(radius, height);
        var top = mesh.Vertices.Max(v => v.Position.Y);
        var side = mesh.Vertices.Max(v => v.Position.X);

        using var world = new PhysicsWorld();
        world.CreateStatic(new ColliderShape.Capsule(radius, height), Vector3.Zero);

        Assert.True(world.Raycast(new Vector3(0, 5, 0), -Vector3.UnitY, 100, out var fromAbove));
        Assert.Equal(5f - top, fromAbove.Distance, 0.001f);
        Assert.True(world.Raycast(new Vector3(5, 0, 0), -Vector3.UnitX, 100, out var fromSide));
        Assert.Equal(5f - side, fromSide.Distance, 0.001f);
    }

    [PhysXFact]
    public void Cylinder_and_cone_colliders_rest_on_their_flat_faces()
    {
        using var world = new PhysicsWorld();
        var material = Dead(world);
        world.CreateStatic(Floor, new Vector3(0, -0.5f, 0), material: material);
        var cylinder = world.CreateDynamic(ColliderShape.Cylinder(0.5f, 1f), new Vector3(-2, 2, 0), material: material);
        var cone = world.CreateDynamic(ColliderShape.Cone(0.5f, 1f), new Vector3(2, 2, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.2f), material);

        Run(world, 4f);

        Assert.Equal(0.5f, cylinder.Position.Y, 0.03f);
        Assert.Equal(0.5f, cone.Position.Y, 0.03f);
        // Upright: the body's Y axis still points up.
        Assert.True(Vector3.Transform(Vector3.UnitY, cone.Rotation).Y > 0.99f);
    }

    [PhysXFact]
    public void Heightfield_follows_the_grid_and_supports_bodies()
    {
        // A ramp rising 0.5 per cell along X and flat along Z, with the origin at the grid corner.
        const int columns = 5, rows = 4;
        var heights = new float[columns * rows];
        for (var z = 0; z < rows; z++)
        for (var x = 0; x < columns; x++)
            heights[z * columns + x] = x * 0.5f;

        using var world = new PhysicsWorld();
        world.CreateHeightfield(heights, columns, rows, spacing: 2f, heightScale: 1f, position: new Vector3(-4, 0, -3));

        // Grid x = 2 cells in is world x = 0 and a height of 1.
        Assert.True(world.Raycast(new Vector3(0, 10, 0), -Vector3.UnitY, 100, out var hit));
        Assert.Equal(1f, hit.Point.Y, 0.01f);
        Assert.True(world.Raycast(new Vector3(-3, 10, 1), -Vector3.UnitY, 100, out hit));
        Assert.Equal(0.25f, hit.Point.Y, 0.01f);

        var ball = world.CreateDynamic(new ColliderShape.Sphere(0.25f), new Vector3(-3, 3, 0), material: Dead(world));
        Run(world, 0.5f);
        Assert.True(ball.Position.Y < 3f);
    }

    [PhysXFact]
    public void Sync_system_writes_dynamic_poses_to_scene_nodes_and_keeps_scale()
    {
        using var physics = new PhysicsWorld();
        var ecs = new World();
        var ground = new Node("Ground");
        var box = new Node("Box");
        box.Transform.Scale = new Vector3(2, 1, 2);

        var body = physics.CreateDynamic(new ColliderShape.Box(new Vector3(2, 1, 2)), new Vector3(0, 5, 0));
        var staticBody = physics.CreateStatic(Floor, new Vector3(0, -0.5f, 0));
        ecs.Add(ecs.CreateWithNode(box), new RigidBody(body));
        ecs.Add(ecs.CreateWithNode(ground), new RigidBody(staticBody));
        ground.Transform.Position = new Vector3(7, 7, 7);

        physics.Advance(0.1f);
        new PhysicsSyncSystem(physics).Update(ecs, 0.1f);

        body.GetInterpolatedPose(physics.Alpha, out var expected, out _);
        Assert.Equal(expected, box.Transform.Position);
        Assert.True(box.Transform.Position.Y < 5f);
        Assert.Equal(new Vector3(2, 1, 2), box.Transform.Scale);
        Assert.Equal(new Vector3(7, 7, 7), ground.Transform.Position);
    }

    [PhysXFact]
    public void Angular_damping_makes_a_rolling_ball_stop_sooner()
    {
        float DistanceRolled(float damping)
        {
            using var world = new PhysicsWorld();
            var material = Dead(world);
            world.CreateStatic(Floor, new Vector3(0, -0.5f, 0), material: material);
            var ball = world.CreateDynamic(new ColliderShape.Sphere(0.5f), new Vector3(0, 0.5f, 0), material: material);
            ball.AngularDamping = damping;
            ball.LinearVelocity = new Vector3(4, 0, 0);
            ball.AngularVelocity = new Vector3(0, 0, -8);
            Run(world, 5f);
            return ball.Position.X;
        }

        Assert.True(DistanceRolled(2f) < DistanceRolled(0.05f) - 1f);
    }

    [PhysXFact]
    public void Destroyed_bodies_leave_the_world_and_reject_use()
    {
        using var world = new PhysicsWorld();
        var body = world.CreateStatic(new ColliderShape.Sphere(1f), Vector3.Zero);
        body.Destroy();

        Assert.True(body.IsDestroyed);
        Assert.Empty(world.Bodies);
        Assert.False(world.Raycast(new Vector3(0, 5, 0), -Vector3.UnitY, 100, out _));
        Assert.Throws<ObjectDisposedException>(() => body.SetPose(Vector3.One, Quaternion.Identity));
    }

    [PhysXFact]
    public void Worlds_can_coexist_and_dispose_in_any_order()
    {
        var first = new PhysicsWorld();
        var second = new PhysicsWorld();
        first.CreateStatic(new ColliderShape.Sphere(1f), Vector3.Zero);
        first.Dispose();
        second.CreateDynamic(new ColliderShape.Sphere(1f), Vector3.Zero);
        second.Advance(0.1f);
        second.Dispose();
        second.Dispose();
        Assert.Equal(0, PhysicsWorld.LiveNativeObjects);
    }
}

/// <summary>
/// Tests that measure the private memory of the whole process run alone: a non-parallel collection starts only after every
/// other collection has finished, and memory other tests allocate meanwhile cannot count as growth.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessMemoryCollection
{
    public const string Name = "Process memory";
}

[Collection(ProcessMemoryCollection.Name)]
public class ProcessMemoryTests
{
    [PhysXFact]
    public void Disposing_releases_everything_across_100_worlds()
    {
        static void CreateAndDispose()
        {
            using var world = new PhysicsWorld();
            world.CreateStatic(new ColliderShape.Box(Vector3.One), Vector3.Zero);
            world.CreateDynamic(ColliderShape.Cylinder(), Vector3.UnitY * 3);
            world.CreateMaterial();
            world.Advance(0.1f);
        }

        // Warm up so one-time native allocations (thread pools, caches) are not counted as growth.
        for (var i = 0; i < 10; i++) CreateAndDispose();
        var process = Process.GetCurrentProcess();
        process.Refresh();
        var memoryBefore = process.PrivateMemorySize64;
        var threadsBefore = process.Threads.Count;

        for (var i = 0; i < 100; i++) CreateAndDispose();

        process.Refresh();
        Assert.Equal(0, PhysicsWorld.LiveNativeObjects);
        Assert.True(process.PrivateMemorySize64 - memoryBefore < 16 * 1024 * 1024,
            $"Private memory grew by {(process.PrivateMemorySize64 - memoryBefore) / 1024} KB over 100 worlds.");
        Assert.True(process.Threads.Count - threadsBefore <= 2, "Worker threads were not released.");
    }
}
