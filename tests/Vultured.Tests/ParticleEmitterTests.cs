using System.Numerics;

namespace Vultured.Tests;

public class ParticleEmitterTests
{
    private static ParticleEmitter Still(int max = 1000, int seed = 7) => new(max, seed)
    {
        Rate = 0,
        LifetimeMin = 10,
        LifetimeMax = 10,
        SpeedMin = 0,
        SpeedMax = 0,
        Gravity = Vector3.Zero,
    };

    [Fact]
    public void Spawns_at_the_configured_rate()
    {
        var emitter = Still();
        emitter.Rate = 100;
        for (var i = 0; i < 4; i++) emitter.Update(0.25f);
        Assert.Equal(100, emitter.Count);
    }

    [Fact]
    public void Low_rates_accumulate_instead_of_rounding_to_zero()
    {
        var emitter = Still();
        emitter.Rate = 2;
        for (var i = 0; i < 8; i++) emitter.Update(0.25f);
        Assert.Equal(4, emitter.Count);
    }

    [Fact]
    public void Disabled_emitter_stops_spawning_but_keeps_simulating()
    {
        var emitter = Still();
        emitter.Burst(5);
        emitter.Rate = 100;
        emitter.Enabled = false;
        emitter.Update(1);
        Assert.Equal(5, emitter.Count);
        Assert.All(emitter.Particles.ToArray(), p => Assert.Equal(1f, p.Age, 4));
    }

    [Fact]
    public void Burst_spawns_immediately()
    {
        var emitter = Still();
        emitter.Burst(12);
        Assert.Equal(12, emitter.Count);
    }

    [Fact]
    public void Particles_expire_after_their_lifetime()
    {
        var emitter = Still();
        emitter.LifetimeMin = emitter.LifetimeMax = 1;
        emitter.Burst(10);
        emitter.Update(0.5f);
        Assert.Equal(10, emitter.Count);
        emitter.Update(0.75f);
        Assert.Equal(0, emitter.Count);
    }

    [Fact]
    public void Capacity_caps_the_live_count_and_spawning_resumes_when_room_frees_up()
    {
        var emitter = Still(max: 20);
        emitter.LifetimeMin = emitter.LifetimeMax = 1;
        emitter.Rate = 1000;
        emitter.Update(0.5f);
        Assert.Equal(20, emitter.Count);
        emitter.Burst(5);
        Assert.Equal(20, emitter.Count);

        emitter.Rate = 0;
        emitter.Update(2);
        Assert.Equal(0, emitter.Count);
    }

    [Fact]
    public void Gravity_changes_velocity_linearly_and_position_quadratically()
    {
        var emitter = Still();
        emitter.Gravity = new Vector3(0, -10, 0);
        emitter.Burst(1);
        const int steps = 1000;
        for (var i = 0; i < steps; i++) emitter.Update(1f / steps);

        var particle = emitter.Particles[0];
        Assert.Equal(-10f, particle.Velocity.Y, 2);
        Assert.Equal(-5f, particle.Position.Y, 1); // 0.5 * g * t^2, up to the integrator's O(dt) error
    }

    [Fact]
    public void Drag_decays_velocity_exponentially()
    {
        var emitter = Still();
        emitter.Direction = Vector3.UnitX;
        emitter.ConeAngle = 0;
        emitter.SpeedMin = emitter.SpeedMax = 8;
        emitter.Drag = MathF.Log(2);
        emitter.Burst(1);
        emitter.Update(1);
        Assert.Equal(4f, emitter.Particles[0].Velocity.X, 3);
    }

    [Fact]
    public void Initial_velocity_stays_within_the_cone()
    {
        var emitter = Still();
        emitter.Direction = new Vector3(0, 2, 0);
        emitter.ConeAngle = 0.3f;
        emitter.SpeedMin = emitter.SpeedMax = 3;
        emitter.Burst(200);
        foreach (var particle in emitter.Particles)
        {
            Assert.Equal(3f, particle.Velocity.Length(), 3);
            var angle = MathF.Acos(Vector3.Normalize(particle.Velocity).Y);
            Assert.InRange(angle, 0f, 0.3f + 1e-3f);
        }
    }

    [Fact]
    public void A_fan_spreads_directions_across_its_axis_and_stays_thin_out_of_its_plane()
    {
        var emitter = Still();
        emitter.Direction = -Vector3.UnitZ;
        emitter.Shape = EmitterShape.Fan;
        emitter.FanAngle = 0.4f;
        emitter.FanThickness = 0.02f;
        emitter.FanAxis = new Vector3(2, 0, 0.5f); // Only its part square to Direction counts.
        emitter.SpeedMin = emitter.SpeedMax = 3;
        emitter.Burst(1000);

        var across = new List<float>();
        foreach (var particle in emitter.Particles)
        {
            Assert.Equal(3f, particle.Velocity.Length(), 3);
            var direction = Vector3.Normalize(particle.Velocity);
            across.Add(MathF.Atan2(direction.X, -direction.Z));
            Assert.InRange(MathF.Abs(MathF.Asin(direction.Y)), 0f, 0.02f + 1e-4f);
        }
        // Uniform over ±FanAngle: both edges are reached and each half holds about half the particles.
        Assert.InRange(across.Min(), -0.4f - 1e-3f, -0.38f);
        Assert.InRange(across.Max(), 0.38f, 0.4f + 1e-3f);
        Assert.InRange(across.Count(angle => angle > 0), 430, 570);
        Assert.InRange(across.Count(angle => MathF.Abs(angle) > 0.3f), 180, 320);
    }

    [Fact]
    public void A_fan_turns_with_its_axis_and_the_cone_stays_the_default()
    {
        Assert.Equal(EmitterShape.Cone, new ParticleEmitter(1).Shape);
        var emitter = Still();
        emitter.Direction = Vector3.UnitY;
        emitter.Shape = EmitterShape.Fan;
        emitter.FanAngle = 1;
        emitter.FanThickness = 0;
        emitter.FanAxis = Vector3.UnitZ;
        emitter.Burst(200);
        // The sheet lies in the YZ plane, so nothing moves along X.
        foreach (var particle in emitter.Particles) Assert.Equal(0f, particle.Velocity.X, 4);
    }

    [Fact]
    public void Size_and_colour_interpolate_over_the_lifetime()
    {
        var emitter = Still();
        emitter.LifetimeMin = emitter.LifetimeMax = 2;
        emitter.StartSize = 1;
        emitter.EndSize = 3;
        emitter.StartColor = new Vector4(10, 0, 0, 1);
        emitter.EndColor = new Vector4(0, 10, 0, 0);
        emitter.Burst(1);

        Assert.Equal(1f, emitter.Particles[0].Size, 4);
        Assert.Equal(new Vector4(10, 0, 0, 1), emitter.Particles[0].Color);

        emitter.Update(1);
        Assert.Equal(2f, emitter.Particles[0].Size, 4);
        Assert.Equal(5f, emitter.Particles[0].Color.X, 4);
        Assert.Equal(5f, emitter.Particles[0].Color.Y, 4);
        Assert.Equal(0.5f, emitter.Particles[0].Color.W, 4);
    }

    [Fact]
    public void Same_seed_gives_identical_particles()
    {
        static Particle[] Run(int seed)
        {
            var emitter = new ParticleEmitter(500, seed) { Rate = 60, ConeAngle = 0.5f, SpinMax = 2 };
            for (var i = 0; i < 90; i++) emitter.Update(1f / 60);
            return emitter.Particles.ToArray();
        }

        Assert.Equal(Run(3), Run(3));
        Assert.NotEqual(Run(3), Run(4));
    }
}
