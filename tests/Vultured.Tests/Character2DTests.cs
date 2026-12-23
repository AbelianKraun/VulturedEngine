using System.Numerics;
using Vultured.Physics;
using Vultured.Physics2D;

namespace Vultured.Tests;

public sealed class Character2DTests
{
    private const float Step = 1 / 60f;

    private static PhysicsWorld2D WithFloor(float left = -30, float right = 30)
    {
        var world = new PhysicsWorld2D();
        Box(world, new((left + right) / 2, -0.5f), new(right - left, 1));
        return world;
    }

    private static PhysicsBody2D Box(PhysicsWorld2D world, Vector2 middle, Vector2 size, float angle = 0, bool oneWay = false)
    {
        var body = world.CreateBody(BodyMotion.Static, middle, angle);
        body.AddCollider(new Shape2D.Box(size), oneWay: oneWay);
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
    public void It_lands_walks_and_stops_at_a_wall()
    {
        var world = WithFloor();
        Box(world, new(5.5f, 2), new(1, 4));
        var hero = world.CreateCharacter(new(), new(0, 1));
        Assert.False(hero.IsGrounded);
        Run(world, 1);
        Assert.True(hero.IsGrounded);
        Assert.InRange(hero.Position.Y, 0, 0.02f);
        hero.Move(5);
        Run(world, 0.5f);
        Assert.Equal(5, hero.Velocity.X, 0.01f);
        Assert.InRange(hero.Position.X, 2.1f, 2.6f);
        Run(world, 1);
        Assert.Equal(5 - 0.3f, hero.Position.X, 0.02f);
        Assert.True(hero.IsGrounded);
    }

    [Fact]
    public void It_jumps_as_high_as_its_speed_says()
    {
        var world = WithFloor();
        var hero = world.CreateCharacter(new() { JumpSpeed = 9, GravityScale = 2 }, Vector2.Zero);
        Run(world, 0.2f);
        hero.Jump();
        var peak = 0f;
        Run(world, 1.2f, () => peak = MathF.Max(peak, hero.Position.Y));
        Assert.Equal(81 / (2 * 2 * 9.81f), peak, 0.12f);
        Assert.True(hero.IsGrounded);
    }

    [Fact]
    public void Coyote_time_allows_a_late_jump_and_none_without_it()
    {
        foreach (var (coyote, jumps) in new[] { (0.15f, true), (0f, false) })
        {
            var world = WithFloor(-10, 0);
            var hero = world.CreateCharacter(new() { CoyoteTime = coyote, JumpBuffer = 0 }, new(-1, 0));
            Run(world, 0.2f);
            hero.Move(5);
            for (var step = 0; step < 120 && (hero.IsGrounded || step == 0); step++) world.Step(Step);
            Assert.False(hero.IsGrounded);
            Run(world, 0.05f);
            hero.Jump();
            world.Step(Step);
            Assert.Equal(jumps, hero.Velocity.Y > 5);
            hero.Jump();
            Run(world, 0.05f);
            Assert.True(hero.Velocity.Y < 9);
        }
    }

    [Fact]
    public void A_buffered_jump_waits_for_the_ground()
    {
        foreach (var (buffer, jumps) in new[] { (0.2f, true), (0f, false) })
        {
            var world = WithFloor();
            var hero = world.CreateCharacter(new() { JumpBuffer = buffer }, new(0, 1));
            while (hero.Position.Y > 0.5f) world.Step(Step);
            hero.Jump();
            Assert.False(hero.IsGrounded);
            var up = false;
            Run(world, 0.3f, () => up |= hero.Velocity.Y > 5);
            Assert.Equal(jumps, up);
        }
    }

    [Theory]
    [InlineData(30, true)]
    [InlineData(45, true)]
    [InlineData(60, false)]
    public void It_climbs_slopes_up_to_its_limit(float degrees, bool climbs)
    {
        var world = WithFloor();
        var angle = float.DegreesToRadians(degrees);
        var up = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        world.CreateBody(BodyMotion.Static, new(2, 0)).AddCollider(new Shape2D.Polygon([Vector2.Zero, new(up.X * 10, 0), up * 10]));
        var hero = world.CreateCharacter(new() { SlopeLimit = 50 }, Vector2.Zero);
        Run(world, 0.1f);
        hero.Move(5);
        var grounded = true;
        Run(world, 1.4f, () => grounded &= hero.IsGrounded);
        Assert.True(grounded);
        if (!climbs)
        {
            Assert.InRange(hero.Position.Y, 0, 0.05f);
            return;
        }
        // It walks along the slope at full speed, and stands still on it afterwards.
        Assert.Equal(5, hero.Velocity.X, 0.01f);
        Assert.True(hero.Position.Y > 1.5f);
        Assert.Equal(MathF.Cos(angle), hero.GroundNormal.Y, 0.01f);
        hero.Move(0);
        Run(world, 0.3f);
        var stood = hero.Position;
        Run(world, 1);
        Assert.Equal(stood, hero.Position, (a, b) => Vector2.Distance(a, b) < 1e-3f);
        hero.Move(-5);
        Run(world, 0.5f, () => grounded &= hero.IsGrounded);
        Assert.True(grounded);
    }

    [Fact]
    public void It_slides_off_what_is_too_steep()
    {
        var world = WithFloor();
        world.CreateBody(BodyMotion.Static, Vector2.Zero).AddCollider(new Shape2D.Polygon([Vector2.Zero, new(3, 0), new(3, 6)]));
        var hero = world.CreateCharacter(new(), new(2, 5.5f));
        Run(world, 3);
        Assert.True(hero.IsGrounded);
        Assert.True(hero.Position.X < 0);
        Assert.InRange(hero.Position.Y, 0, 0.02f);
    }

    [Fact]
    public void Steps_are_climbed_up_to_the_offset()
    {
        var world = WithFloor();
        Box(world, new(4, 0.1f), new(4, 0.2f));
        Box(world, new(5.5f, 0.35f), new(1, 0.7f));
        foreach (var speed in new[] { 5f, 0.5f })
        {
            var hero = world.CreateCharacter(new() { StepOffset = 0.25f }, new(1.5f, 0));
            Run(world, 0.1f);
            hero.Move(speed);
            Run(world, 2);
            Assert.InRange(hero.Position.Y, 0.2f, 0.22f);
            Assert.True(hero.Position.X < 5);
            hero.Destroy();
        }
        Assert.Empty(world.Characters);
        Assert.Equal(3, world.Bodies.Count);
    }

    [Fact]
    public void It_jumps_through_a_one_way_platform_and_drops_again()
    {
        var world = WithFloor();
        Box(world, new(0, 1.5f), new(4, 0.2f), oneWay: true);
        var hero = world.CreateCharacter(new(), Vector2.Zero);
        Run(world, 0.1f);
        Assert.False(hero.DropThrough());
        hero.Jump();
        Run(world, 1.5f);
        Assert.InRange(hero.Position.Y, 1.6f, 1.62f);
        Assert.True(hero.DropThrough());
        Run(world, 1);
        Assert.InRange(hero.Position.Y, 0, 0.02f);
        hero.Jump();
        Run(world, 1.5f);
        Assert.InRange(hero.Position.Y, 1.6f, 1.62f);
    }

    [Fact]
    public void It_rides_on_moving_ground()
    {
        var world = new PhysicsWorld2D();
        var lift = world.CreateBody(BodyMotion.Kinematic, Vector2.Zero);
        lift.AddCollider(new Shape2D.Box(new(3, 0.2f)));
        var hero = world.CreateCharacter(new(), new(0, 0.11f));
        Run(world, 0.1f);
        for (var step = 1; step <= 120; step++)
        {
            lift.SetKinematicTarget(new(step * 0.03f, MathF.Sin(step * 0.1f)), 0);
            world.Step(Step);
            Assert.True(hero.IsGrounded);
        }
        Assert.Equal(lift.Position.X, hero.Position.X, 0.02f);
        Assert.Equal(lift.Position.Y + 0.11f, hero.Position.Y, 0.02f);
    }

    [Fact]
    public void It_pushes_a_crate_and_presses_on_what_it_stands_on()
    {
        var world = WithFloor();
        var crate = world.CreateBody(BodyMotion.Dynamic, new(2, 0.4f));
        crate.AddCollider(new Shape2D.Box(new(0.8f, 0.8f)));
        var hero = world.CreateCharacter(new() { Mass = 60 }, Vector2.Zero);
        hero.Move(3);
        Run(world, 2);
        Assert.True(crate.Position.X > 4, $"{crate.Position.X}");
        Assert.True(hero.Position.X < crate.Position.X - 0.65f);

        var seesaw = world.CreateBody(BodyMotion.Dynamic, new(-10, 1));
        seesaw.AddCollider(new Shape2D.Box(new(6, 0.2f)));
        world.CreateHingeJoint(null, seesaw, new(-10, 1));
        hero.Move(0);
        hero.Position = new(-8, 1.2f);
        Run(world, 1);
        Assert.True(seesaw.Angle < -0.1f, $"{seesaw.Angle}");
    }

    [Fact]
    public void Its_settings_change_while_it_runs()
    {
        var world = WithFloor();
        Box(world, new(0, 1.55f), new(2, 0.5f));
        var hero = world.CreateCharacter(new() { Height = 1 }, new(0, 0));
        Run(world, 0.1f);
        hero.Configure(hero.Settings with { Height = 0.7f, Radius = 0.2f });
        hero.Move(1);
        Run(world, 0.5f);
        Assert.True(hero.IsGrounded);
        Assert.Equal(new Shape2D.Capsule(0.2f, 0.7f), hero.Body.Colliders[0].Shape);
        Assert.Throws<ArgumentException>(() => hero.Configure(new() { Radius = 0 }));
    }

    [Fact]
    public void Destroying_the_body_a_query_found_removes_the_character()
    {
        var world = WithFloor();
        var hero = world.CreateCharacter(new(), new(0, 1));
        var other = world.CreateCharacter(new(), new(8, 1));
        Run(world, 0.5f);
        var hits = new List<Collider2D>();
        world.OverlapCircle(hero.Position + Vector2.UnitY * 0.5f, 1, hits);
        foreach (var body in hits.Select(hit => hit.Body).Where(body => body.Motion != BodyMotion.Static).Distinct()) body.Destroy();
        Run(world, 0.5f);
        Assert.Equal([other], world.Characters);
        hero.Destroy();
        Assert.Equal([other], world.Characters);
    }
}
