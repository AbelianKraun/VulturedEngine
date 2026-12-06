using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

[Collection("Physics")]
public class CharacterControllerTests
{
    private const float Frame = 1f / 60f;
    private static readonly ColliderShape Floor = new ColliderShape.Box(new Vector3(40, 1, 40));

    private static void Walk(PhysicsWorld world, CharacterController character, Vector3 velocity, float seconds)
    {
        for (var t = 0f; t < seconds; t += Frame)
        {
            character.Move(velocity, Frame);
            world.Advance(Frame);
        }
    }

    /// <summary>A slab rising at <paramref name="degrees"/> along +X from the floor at x = 0, 6 m long.</summary>
    private static void AddRamp(PhysicsWorld world, float degrees)
    {
        var angle = float.DegreesToRadians(degrees);
        world.CreateStatic(new ColliderShape.Box(new Vector3(6, 0.2f, 6)),
            new Vector3(3 * MathF.Cos(angle), 3 * MathF.Sin(angle), 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle));
    }

    [PhysXFact]
    public void Stands_on_a_flat_static_box_without_sinking_or_drifting()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(Floor, new Vector3(0, -0.5f, 0));
        var character = world.CreateCharacter(footPosition: new Vector3(1, 0.5f, 2));

        Walk(world, character, Vector3.Zero, 2f);

        Assert.True(character.IsGrounded);
        Assert.Equal(0f, character.FootPosition.Y, 0.03f);
        Assert.Equal(1f, character.FootPosition.X, 0.01f);
        Assert.Equal(2f, character.FootPosition.Z, 0.01f);
    }

    [PhysXFact]
    public void Falls_under_gravity_until_it_lands()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(Floor, new Vector3(0, -0.5f, 0));
        var character = world.CreateCharacter(footPosition: new Vector3(0, 20, 0));

        Walk(world, character, Vector3.Zero, 0.5f);
        // Free fall: 0.5 * 9.81 * 0.5^2 = 1.2 m (the controller steps with a semi-implicit Euler, so a little more).
        var dropped = 20 - character.FootPosition.Y;
        Assert.InRange(dropped, 1.1f, 1.5f);
        Assert.False(character.IsGrounded);
        Assert.True(character.VerticalSpeed < -4f);

        Walk(world, character, Vector3.Zero, 3f);
        Assert.True(character.IsGrounded);
        Assert.Equal(0f, character.FootPosition.Y, 0.03f);
    }

    [PhysXFact]
    public void Walks_at_the_requested_speed_on_flat_ground()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(Floor, new Vector3(0, -0.5f, 0));
        var character = world.CreateCharacter(footPosition: new Vector3(-5, 0, 0));
        Walk(world, character, Vector3.Zero, 0.5f);

        var start = character.FootPosition;
        Walk(world, character, new Vector3(3, 0, 0), 2f);

        Assert.Equal(6f, character.FootPosition.X - start.X, 0.1f);
        Assert.Equal(start.Y, character.FootPosition.Y, 0.03f);
    }

    [PhysXFact]
    public void Jump_leaves_the_ground_peaks_near_the_expected_height_and_lands()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(Floor, new Vector3(0, -0.5f, 0));
        var character = world.CreateCharacter(new CharacterOptions { JumpSpeed = 5f }, new Vector3(0, 0, 0));
        Walk(world, character, Vector3.Zero, 0.5f);

        character.Jump();
        var peak = 0f;
        for (var i = 0; i < 90; i++)
        {
            character.Move(Vector3.Zero, Frame);
            world.Advance(Frame);
            peak = MathF.Max(peak, character.FootPosition.Y);
            if (i == 5) Assert.False(character.IsGrounded);
        }

        // v^2 / 2g = 1.27 m.
        Assert.InRange(peak, 1.1f, 1.4f);
        Assert.True(character.IsGrounded);
        Assert.Equal(0f, character.FootPosition.Y, 0.03f);
    }

    [PhysXFact]
    public void Cannot_jump_in_mid_air()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(Floor, new Vector3(0, -0.5f, 0));
        var character = world.CreateCharacter(footPosition: new Vector3(0, 10, 0));

        character.Jump();
        Walk(world, character, Vector3.Zero, 0.2f);

        Assert.True(character.VerticalSpeed < 0f);
        Assert.True(character.FootPosition.Y < 10f);
    }

    [PhysXFact]
    public void Climbs_a_gentle_ramp()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(Floor, new Vector3(0, -0.5f, 0));
        AddRamp(world, 20f);
        var character = world.CreateCharacter(footPosition: new Vector3(-2, 0, 0));
        Walk(world, character, Vector3.Zero, 0.5f);

        Walk(world, character, new Vector3(3, 0, 0), 2.5f);

        // The slab's top is about 1.3 m high at x = 4 (tan 20 deg * 4 = 1.46, less the slab's own offset).
        Assert.True(character.FootPosition.X > 3.5f, $"stopped at x = {character.FootPosition.X}");
        Assert.True(character.FootPosition.Y > 1f, $"height {character.FootPosition.Y}");
        Assert.True(character.IsGrounded);
    }

    [PhysXFact]
    public void A_steep_ramp_blocks_the_character()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(Floor, new Vector3(0, -0.5f, 0));
        AddRamp(world, 65f);
        var character = world.CreateCharacter(footPosition: new Vector3(-2, 0, 0));
        Walk(world, character, Vector3.Zero, 0.5f);

        Walk(world, character, new Vector3(3, 0, 0), 3f);

        Assert.True(character.FootPosition.X < 0.6f, $"got to x = {character.FootPosition.X}");
        Assert.True(character.FootPosition.Y < 0.4f, $"climbed to {character.FootPosition.Y}");
    }

    [PhysXFact]
    public void Steps_up_a_low_ledge_but_not_a_high_one()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(Floor, new Vector3(0, -0.5f, 0));
        world.CreateStatic(new ColliderShape.Box(new Vector3(10, 0.25f, 6)), new Vector3(5, 0.125f, 0));
        world.CreateStatic(new ColliderShape.Box(new Vector3(10, 1.2f, 6)), new Vector3(5, 0.6f, 10));
        var low = world.CreateCharacter(new CharacterOptions { StepOffset = 0.4f }, new Vector3(-2, 0, 0));
        var high = world.CreateCharacter(new CharacterOptions { StepOffset = 0.4f }, new Vector3(-2, 0, 10));
        // The two characters collide only if they overlap, and they are 10 m apart.
        for (var t = 0f; t < 3f; t += Frame)
        {
            low.Move(new Vector3(2, 0, 0), Frame);
            high.Move(new Vector3(2, 0, 0), Frame);
            world.Advance(Frame);
        }

        Assert.Equal(0.25f, low.FootPosition.Y, 0.05f);
        Assert.True(low.FootPosition.X > 0.5f);
        Assert.True(high.FootPosition.X < 0f, $"high ledge crossed to x = {high.FootPosition.X}");
        Assert.Equal(0f, high.FootPosition.Y, 0.05f);
    }

    [PhysXFact]
    public void Destroyed_character_is_gone_and_the_world_still_disposes()
    {
        var before = PhysicsWorld.LiveNativeObjects;
        using (var world = new PhysicsWorld())
        {
            var first = world.CreateCharacter(footPosition: new Vector3(0, 1, 0));
            world.CreateCharacter(footPosition: new Vector3(3, 1, 0));
            first.Destroy();
            Assert.True(first.IsDestroyed);
            Assert.Throws<ObjectDisposedException>(() => first.Move(Vector3.Zero, Frame));
        }
        Assert.Equal(before, PhysicsWorld.LiveNativeObjects);
    }

    [PhysXFact]
    public void Rides_a_platform_moving_horizontally_and_vertically()
    {
        using var world = new PhysicsWorld();
        var platform = world.CreateKinematic(new ColliderShape.Box(new Vector3(3, 0.5f, 3)), new Vector3(0, -0.25f, 0));
        var character = world.CreateCharacter();
        Walk(world, character, Vector3.Zero, 0.1f);
        var startFoot = character.FootPosition;
        var startPlatform = platform.Position;

        for (var i = 1; i <= 60; i++)
        {
            var y = (i <= 30 ? i : 60 - i) * 0.015f;
            platform.SetKinematicTarget(startPlatform + new Vector3(i * 0.04f, y, 0), Quaternion.Identity);
            world.Advance(Frame);
            character.Move(Vector3.Zero, Frame);
            Assert.True(character.IsGrounded, $"Lost platform on step {i}");
            Assert.Equal(startFoot.Y + y, character.FootPosition.Y, 0.025f);
        }

        Assert.Equal(startFoot.X + 2.4f, character.FootPosition.X, 0.035f);
    }

    [PhysXFact]
    public void Rides_a_rotating_platform_at_a_fixed_local_offset()
    {
        using var world = new PhysicsWorld();
        var center = new Vector3(5, -0.25f, 2);
        var platform = world.CreateKinematic(new ColliderShape.Box(new Vector3(4, 0.5f, 4)), center);
        var character = world.CreateCharacter(footPosition: new Vector3(6, 0, 2));
        Walk(world, character, Vector3.Zero, 0.1f);
        var local = character.FootPosition - center;

        for (var i = 1; i <= 45; i++)
        {
            platform.SetKinematicTarget(center, Quaternion.CreateFromAxisAngle(Vector3.UnitY, i * MathF.PI / 90));
            world.Advance(Frame);
            character.Move(Vector3.Zero, Frame);
        }

        Assert.True(character.IsGrounded);
        Assert.InRange(Vector3.Distance(center + Vector3.Transform(local, platform.Rotation), character.FootPosition), 0, 0.035f);
        platform.Destroy();
        character.Move(Vector3.Zero, Frame);
        Assert.False(character.IsGrounded);
    }

    [PhysXFact]
    public void Pushes_a_light_box_but_leaves_a_heavy_box_in_place()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(Floor, new Vector3(0, -0.5f, 0));
        var shape = new ColliderShape.Box(Vector3.One);
        var light = world.CreateDynamic(shape, new Vector3(2, 0.5f, 0), density: 10);
        var heavy = world.CreateDynamic(shape, new Vector3(2, 0.5f, 5), density: 100);
        var first = world.CreateCharacter();
        var second = world.CreateCharacter(footPosition: new Vector3(0, 0, 5));

        for (var i = 0; i < 90; i++)
        {
            first.Move(Vector3.UnitX * 3, Frame);
            second.Move(Vector3.UnitX * 3, Frame);
            world.Advance(Frame);
        }

        Assert.True(light.Position.X > 3, $"Light box reached {light.Position.X}");
        Assert.Equal(2, heavy.Position.X, 0.025f);
        Assert.True(second.FootPosition.X < 1.5f);
    }

    [PhysXFact]
    public void Cannot_stand_under_a_low_ceiling_and_resizing_keeps_the_feet_in_place()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(Floor, new Vector3(0, -0.5f, 0));
        var ceiling = world.CreateStatic(new ColliderShape.Box(new Vector3(2, 0.2f, 2)), new Vector3(0, 1.55f, 0));
        var character = world.CreateCharacter();
        var foot = character.FootPosition;

        character.Crouch();
        Assert.True(character.IsCrouching);
        Assert.True(character.Height < character.Options.Height);
        Assert.False(character.TryStand());
        Assert.Equal(foot.Y, character.FootPosition.Y, 0.001f);

        ceiling.Destroy();
        Assert.True(character.TryStand());
        Assert.False(character.IsCrouching);
        Assert.Equal(character.Options.Height, character.Height);
        Assert.Equal(foot.Y, character.FootPosition.Y, 0.001f);
    }

    [PhysXFact]
    public void Coyote_jump_works_after_leaving_a_ledge_only_inside_the_window()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(new ColliderShape.Box(new Vector3(2, 0.5f, 5)), new Vector3(0, 3, 0));
        var timely = world.CreateCharacter(footPosition: new Vector3(0, 3.25f, -1));
        var late = world.CreateCharacter(footPosition: new Vector3(0, 3.25f, 1));
        for (var i = 0; i < 60; i++)
        {
            timely.Move(Vector3.Zero, Frame);
            late.Move(Vector3.Zero, Frame);
        }
        Assert.True(timely.IsGrounded);
        for (var i = 0; i < 60 && timely.IsGrounded; i++)
        {
            timely.Move(Vector3.UnitX * 5, Frame);
            late.Move(Vector3.UnitX * 5, Frame);
        }
        Assert.False(timely.IsGrounded);
        Assert.False(late.IsGrounded);

        timely.Move(Vector3.UnitX * 5, Frame);
        timely.Jump();
        timely.Move(Vector3.Zero, Frame);
        Assert.True(timely.VerticalSpeed > 4);

        for (var i = 0; i < 8; i++) late.Move(Vector3.UnitX * 5, Frame);
        late.Jump();
        late.Move(Vector3.Zero, Frame);
        Assert.True(late.VerticalSpeed < 0);
    }

    [PhysXFact]
    public void Landing_consumes_a_buffered_jump_only_inside_the_window()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(Floor, new Vector3(0, -0.5f, 0));
        var timely = world.CreateCharacter(footPosition: new Vector3(0, 0.04f, 0));
        var early = world.CreateCharacter(footPosition: new Vector3(3, 1, 0));
        timely.Jump();
        early.Jump();

        for (var i = 0; i < 8; i++) timely.Move(Vector3.Zero, Frame);
        for (var i = 0; i < 60; i++) early.Move(Vector3.Zero, Frame);

        Assert.True(timely.VerticalSpeed > 3);
        Assert.True(early.IsGrounded);
        Assert.Equal(0, early.VerticalSpeed);
    }

    [PhysXFact]
    public void Air_control_limits_horizontal_acceleration_and_fall_speed()
    {
        using var world = new PhysicsWorld();
        var character = world.CreateCharacter(new CharacterOptions { AirAcceleration = 2, MaxFallSpeed = 3 },
            new Vector3(0, 10, 0));
        for (var i = 0; i < 60; i++) character.Move(new Vector3(10, 0, 0), Frame);

        Assert.Equal(1.02f, character.FootPosition.X, 0.02f);
        Assert.Equal(-3, character.VerticalSpeed);
    }

    [PhysXFact]
    public void Snaps_to_a_short_drop_onto_a_downhill_slope()
    {
        using var world = new PhysicsWorld();
        const float startHeight = 0.5f;
        world.CreateStatic(new ColliderShape.Box(new Vector3(2, 1, 4)), new Vector3(-1, 0, 0));
        var angle = float.DegreesToRadians(-15);
        var rampRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle);
        var rampCenter = new Vector3(0, startHeight - 0.1f, 0)
            + Vector3.Transform(new Vector3(3, -0.1f, 0), rampRotation);
        world.CreateStatic(new ColliderShape.Box(new Vector3(6, 0.2f, 4)), rampCenter, rampRotation);
        var character = world.CreateCharacter(footPosition: new Vector3(-1, startHeight, 0));
        Walk(world, character, Vector3.Zero, 0.1f);

        for (var i = 0; i < 75; i++)
        {
            character.Move(Vector3.UnitX * 2, Frame);
            Assert.True(character.IsGrounded, $"Left the ground at {character.FootPosition}");
        }
        Assert.True(character.FootPosition.Y < 0.25f);
    }
}

[Collection("Physics")]
public class TerrainPhysicsTests
{
    private static Heightfield MakeTerrain(int samples = 129, float size = 128f, float height = 40f) =>
        // Different frequencies along X and Z, so a transposed or mirrored grid cannot match by symmetry.
        Heightfield.FromNormalized(HeightmapGenerator.Fbm(samples, seed: 11, frequency: 3f, octaves: 4, gain: 0.5f, flatten: 1f), samples, size, height);

    [PhysXFact]
    public void Physics_heightfield_matches_the_rendered_one_at_grid_points_and_between()
    {
        var field = MakeTerrain();
        using var world = new PhysicsWorld();
        world.CreateHeightfield(field);
        var quantum = MathF.Max(MathF.Abs(field.MaxHeight), MathF.Abs(field.MinHeight)) / short.MaxValue;
        var worst = 0f;
        var rng = new Random(5);

        // Off-grid, PhysX shades each cell with two triangles and the renderer interpolates bilinearly; the two
        // differ by at most a quarter of the cell's twist, so that is added to the quantization allowance.
        for (var i = 0; i < 400; i++)
        {
            var x = field.Origin.X + 0.5f + (float)rng.NextDouble() * (field.WorldSize - 1f);
            var z = field.Origin.Y + 0.5f + (float)rng.NextDouble() * (field.WorldSize - 1f);
            var onGrid = i < 100;
            if (onGrid)
            {
                x = field.Origin.X + field.CellSize * rng.Next(1, field.Samples - 1);
                z = field.Origin.Y + field.CellSize * rng.Next(1, field.Samples - 1);
            }

            Assert.True(world.Raycast(new Vector3(x, 200, z), -Vector3.UnitY, 400, out var hit), $"no hit at {x}, {z}");
            var expected = field.GetHeight(x, z);
            var gx = (int)MathF.Floor((x - field.Origin.X) / field.CellSize);
            var gz = (int)MathF.Floor((z - field.Origin.Y) / field.CellSize);
            gx = Math.Min(gx, field.Samples - 2);
            gz = Math.Min(gz, field.Samples - 2);
            var twist = MathF.Abs(field[gx, gz] - field[gx + 1, gz] - field[gx, gz + 1] + field[gx + 1, gz + 1]) / 4f;
            var allowed = 2 * quantum + (onGrid ? 0f : twist) + 1e-3f;
            var error = MathF.Abs(hit.Point.Y - expected);
            worst = MathF.Max(worst, error / allowed);
            Assert.True(error <= allowed, $"at ({x:F2}, {z:F2}) PhysX {hit.Point.Y:F4} vs terrain {expected:F4}, allowed {allowed:F4}");
        }
        Assert.True(worst > 0); // the comparison ran
    }

    [PhysXFact]
    public void Sphere_dropped_on_a_slope_rolls_downhill_and_stays_above_the_ground()
    {
        // A plane falling towards +X: 10 percent grade.
        const int samples = 33;
        var heights = new float[samples * samples];
        for (var z = 0; z < samples; z++)
        for (var x = 0; x < samples; x++)
            heights[z * samples + x] = 3.2f - x * 0.1f * 2f;
        var field = new Heightfield(heights, samples, 2f, new Vector2(-32, -32));

        using var world = new PhysicsWorld();
        world.CreateHeightfield(field);
        var ball = world.CreateDynamic(new ColliderShape.Sphere(0.3f), new Vector3(-10, field.GetHeight(-10, 0) + 1f, 0),
            material: world.CreateMaterial(0.6f, 0.5f, 0f));
        for (var i = 0; i < 240; i++) world.Advance(1f / 60f);

        Assert.True(ball.Position.X > -6f, $"ball only reached x = {ball.Position.X}");
        Assert.True(ball.Position.Y > field.GetHeight(ball.Position.X, ball.Position.Z) - 0.05f);
    }

    [PhysXFact]
    public void Character_walks_across_terrain_and_follows_its_height()
    {
        var field = MakeTerrain();
        using var world = new PhysicsWorld();
        world.CreateHeightfield(field);
        var start = new Vector3(-30, 0, 20);
        start.Y = field.GetHeight(start.X, start.Z) + 0.2f;
        var character = world.CreateCharacter(footPosition: start);

        var lowest = float.MaxValue;
        for (var i = 0; i < 600; i++)
        {
            character.Move(new Vector3(2.5f, 0, -1.5f), 1f / 60f);
            world.Advance(1f / 60f);
            var p = character.FootPosition;
            lowest = MathF.Min(lowest, p.Y - field.GetHeight(p.X, p.Z));
        }

        Assert.True(lowest > -0.1f, $"sank {lowest} m below the terrain");
        Assert.True(character.FootPosition.X > -20f, "the character did not travel");
    }
}
