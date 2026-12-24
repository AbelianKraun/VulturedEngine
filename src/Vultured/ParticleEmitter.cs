using System.Numerics;

namespace Vultured;

public enum ParticleBlend
{
    /// <summary>Colour is added to the scene, so values above 1 glow and feed bloom. Needs no sorting.</summary>
    Additive,
    /// <summary>Source over destination. Drawn back to front.</summary>
    Alpha,
}

/// <summary>How an emitter spreads the directions of its new particles around <see cref="ParticleEmitter.Direction"/>.</summary>
public enum EmitterShape
{
    /// <summary>A round cone of half-angle <see cref="ParticleEmitter.ConeAngle"/>.</summary>
    Cone,
    /// <summary>
    /// A flat fan, like the jet of a pressure-washer nozzle: <see cref="ParticleEmitter.FanAngle"/> to either side across
    /// <see cref="ParticleEmitter.FanAxis"/> and <see cref="ParticleEmitter.FanThickness"/> out of that plane.
    /// </summary>
    Fan,
}

/// <summary>One live particle. Size and colour are already interpolated for the current age.</summary>
public struct Particle
{
    public Vector3 Position;
    public Vector3 Velocity;
    public float Age;
    public float Lifetime;
    public float Rotation;
    public float AngularVelocity;
    public float Size;
    public Vector4 Color;
}

/// <summary>
/// Spawns and simulates particles on the CPU. It knows nothing about Vulkan, and for a given seed
/// and sequence of <see cref="Update"/> calls it always produces the same particles.
/// Colours are linear HDR, so an additive emitter can exceed 1 to make its sparks bloom.
/// </summary>
public sealed class ParticleEmitter
{
    private readonly Particle[] _particles;
    private readonly Random _random;
    private double _spawnDebt; // Fractional particles owed from earlier steps, so low rates don't round to zero.
    private int _count;

    public ParticleEmitter(int maxParticles, int seed = 0)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxParticles, 1);
        _particles = new Particle[maxParticles];
        _random = new Random(seed);
    }

    public Vector3 Position { get; set; }

    /// <summary>Continuous spawn rate in particles per second. Use <see cref="Burst"/> for one-off puffs.</summary>
    public float Rate { get; set; } = 50;

    /// <summary>Whether <see cref="Rate"/> spawns anything. Live particles keep simulating when false.</summary>
    public bool Enabled { get; set; } = true;

    public float LifetimeMin { get; set; } = 1;
    public float LifetimeMax { get; set; } = 2;

    /// <summary>Axis of the velocity cone. Need not be normalised.</summary>
    public Vector3 Direction { get; set; } = Vector3.UnitY;

    /// <summary>Half-angle of the velocity cone in radians. 0 shoots straight along <see cref="Direction"/>.</summary>
    public float ConeAngle { get; set; } = 0.3f;

    /// <summary>The shape new directions fill: the round cone (the default) or a flat fan.</summary>
    public EmitterShape Shape { get; set; } = EmitterShape.Cone;

    /// <summary>Half-angle of the fan across <see cref="FanAxis"/> in radians, for <see cref="EmitterShape.Fan"/>.</summary>
    public float FanAngle { get; set; } = 0.5f;

    /// <summary>Half-angle of the fan out of its plane in radians, for <see cref="EmitterShape.Fan"/>. 0 is a perfectly flat sheet.</summary>
    public float FanThickness { get; set; } = 0.02f;

    /// <summary>
    /// The direction the fan spreads towards, across <see cref="Direction"/>; only its part square to Direction counts,
    /// and it need not be normalised. When it lies along Direction the fan spreads as a cone's first tangent would.
    /// </summary>
    public Vector3 FanAxis { get; set; } = Vector3.UnitX;

    public float SpeedMin { get; set; } = 1;
    public float SpeedMax { get; set; } = 2;

    /// <summary>Acceleration in world units per second squared.</summary>
    public Vector3 Gravity { get; set; } = new(0, -9.81f, 0);

    /// <summary>Fraction of velocity lost per second. 0 is none.</summary>
    public float Drag { get; set; }

    /// <summary>Each particle spins by a random rate within ±this, in radians per second.</summary>
    public float SpinMax { get; set; }

    public float StartSize { get; set; } = 0.1f;
    public float EndSize { get; set; } = 0.1f;
    public Vector4 StartColor { get; set; } = Vector4.One;
    public Vector4 EndColor { get; set; } = new(1, 1, 1, 0);

    public ParticleBlend Blend { get; set; } = ParticleBlend.Alpha;

    /// <summary>
    /// Seconds of travel each particle is drawn stretched over: a moving particle becomes a streak along its velocity,
    /// <c>speed × VelocityStretch</c> longer than its size (at most <see cref="MaxStretch"/>, and never longer than the way it
    /// has come since it was born), still turned to face the camera around that line. The head stays at the particle and the
    /// streak trails behind it. 0, the default, draws round quads.
    /// </summary>
    public float VelocityStretch { get; set; }

    /// <summary>Longest a streak grows beyond the particle's size, in world units.</summary>
    public float MaxStretch { get; set; } = 1;

    /// <summary>View-space distance over which particles fade near opaque surfaces. Zero disables the fade.</summary>
    public float SoftnessDistance { get; set; } = 0.1f;

    /// <summary>
    /// Sprite drawn on each particle, such as one from <c>App.LoadTexture</c> or a <see cref="DynamicTexture"/>, on desktop
    /// and in the browser. Null, or a disposed texture, uses the renderer's soft round default.
    /// </summary>
    public Texture? Texture { get; set; }

    /// <summary>The sprite the desktop and web particle passes draw: <see cref="Texture"/>, or null for the default once it is disposed.</summary>
    internal Texture? DrawnTexture => Texture is { IsDisposed: false } texture ? texture : null;

    /// <summary>The force zones of the scene, which also push the particles.</summary>
    internal IReadOnlyList<ForceZone> Zones { get; set; } = [];

    /// <summary>
    /// How readily the wind carries the particles: at 1 they reach its speed in about a second, as smoke does. Less suits
    /// heavier things, and 0 ignores the wind.
    /// </summary>
    public float WindInfluence { get; set; } = 1;

    /// <summary>Whether the scene's global wind carries the particles too, or only its Wind zones.</summary>
    public bool GlobalWind { get; set; }

    /// <summary>Layers the particles are on for Wind zones. A Particle emitter component takes its node's.</summary>
    public uint LayerMask { get; set; } = 1;

    /// <summary>The wind of the scene.</summary>
    internal IWind? Wind { get; set; }

    public int MaxParticles => _particles.Length;
    public int Count => _count;
    public ReadOnlySpan<Particle> Particles => _particles.AsSpan(0, _count);

    /// <summary>Spawns <paramref name="count"/> particles now, up to the capacity.</summary>
    public void Burst(int count)
    {
        for (var i = 0; i < count && _count < _particles.Length; i++) Spawn(0);
    }

    public void Update(float deltaSeconds)
    {
        if (deltaSeconds <= 0) return;

        for (var i = 0; i < _count;)
        {
            ref var particle = ref _particles[i];
            if (Advance(ref particle, deltaSeconds))
            {
                i++;
                continue;
            }
            _particles[i] = _particles[--_count]; // Order doesn't matter, so fill the gap from the end.
        }

        if (!Enabled || Rate <= 0) return;
        _spawnDebt += (double)Rate * deltaSeconds;
        var spawn = (int)_spawnDebt;
        _spawnDebt -= spawn;
        for (var i = 0; i < spawn && _count < _particles.Length; i++)
        {
            // Spread the step's newcomers over it, as if each had been born at its own moment.
            var head = deltaSeconds * (spawn - i - 0.5f) / spawn;
            Spawn(head);
        }
    }

    private void Spawn(float headStart)
    {
        var lifetime = Lerp(LifetimeMin, LifetimeMax, _random.NextSingle());
        var particle = new Particle
        {
            Position = Position,
            Velocity = RandomDirection() * Lerp(SpeedMin, SpeedMax, _random.NextSingle()),
            Lifetime = MathF.Max(lifetime, 1e-4f),
            Rotation = _random.NextSingle() * MathF.Tau,
            AngularVelocity = Lerp(-SpinMax, SpinMax, _random.NextSingle()),
        };
        Apply(ref particle);
        if (headStart > 0 && !Advance(ref particle, headStart)) return;
        _particles[_count++] = particle;
    }

    /// <summary>Moves a particle forward in time. Returns false once it has outlived its lifetime.</summary>
    private bool Advance(ref Particle particle, float dt)
    {
        particle.Age += dt;
        if (particle.Age >= particle.Lifetime) return false;

        // Semi-implicit Euler: velocity first, so gravity acts within the step it was applied in.
        if (Zones.Count > 0)
            particle.Velocity += ForceZones.Push(Zones, ZoneTarget.Particle, particle.Position, particle.Velocity, Gravity, dt, windLayers: LayerMask).Change;
        particle.Velocity += Gravity * dt;
        particle.Velocity *= MathF.Exp(-Drag * dt);
        if (Wind is not null && WindInfluence > 0)
            particle.Velocity += WindMath.Carry(particle.Velocity, Wind.At(particle.Position, LayerMask, GlobalWind), WindInfluence * WindMath.CarryRate, dt);
        particle.Position += particle.Velocity * dt;
        particle.Rotation += particle.AngularVelocity * dt;
        Apply(ref particle);
        return true;
    }

    private void Apply(ref Particle particle)
    {
        var t = Math.Clamp(particle.Age / particle.Lifetime, 0f, 1f);
        particle.Size = Lerp(StartSize, EndSize, t);
        particle.Color = Vector4.Lerp(StartColor, EndColor, t);
    }

    /// <summary>A direction spread uniformly over the cone's cap, or over the fan's angles.</summary>
    private Vector3 RandomDirection()
    {
        var axis = Direction.LengthSquared() > 1e-8f ? Vector3.Normalize(Direction) : Vector3.UnitY;
        var tangent = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX));
        if (Shape == EmitterShape.Fan)
        {
            var across = FanAxis - axis * Vector3.Dot(FanAxis, axis);
            across = across.LengthSquared() > 1e-8f ? Vector3.Normalize(across) : tangent;
            var spread = Lerp(-1, 1, _random.NextSingle()) * Math.Clamp(FanAngle, 0, MathF.PI);
            var lift = Lerp(-1, 1, _random.NextSingle()) * Math.Clamp(FanThickness, 0, MathF.PI / 2);
            return (axis * MathF.Cos(spread) + across * MathF.Sin(spread)) * MathF.Cos(lift)
                + Vector3.Cross(axis, across) * MathF.Sin(lift);
        }
        var cosTheta = Lerp(MathF.Cos(Math.Clamp(ConeAngle, 0, MathF.PI)), 1, _random.NextSingle());
        var sinTheta = MathF.Sqrt(MathF.Max(0, 1 - cosTheta * cosTheta));
        var phi = _random.NextSingle() * MathF.Tau;

        var bitangent = Vector3.Cross(axis, tangent);
        return axis * cosTheta + (tangent * MathF.Cos(phi) + bitangent * MathF.Sin(phi)) * sinTheta;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
