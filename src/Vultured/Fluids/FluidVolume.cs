using System.Numerics;

namespace Vultured;

/// <summary>
/// The runtime half of the Fluid component, from <c>App.GetFluid(node)</c>: the liquid's particles in world space and the
/// calls that pour, splash and drain it. It exists while the node has <see cref="NodeComponents.Fluid"/> settings and
/// reads them again before every step, so replacing the record changes the liquid at once. Until the scene first steps it
/// (in the editor, outside Play) it holds the <see cref="FluidSettings.Fill"/> box at rest and rebuilds it when the box,
/// the particle radius or the node transform changes.
/// </summary>
public sealed class FluidVolume
{
    /// <summary>Most particles one volume can hold.</summary>
    public const int ParticleLimit = 262_144;
    private const float ContactFriction = 0.2f;

    private readonly Node _node;
    private readonly FluidSolver _solver;
    private readonly Random _random;
    private FluidSettings? _checked;
    private bool _invalid;
    private (FluidFill, Vector3, float, int, Matrix4x4)? _seed;
    private double _emissionDebt;
    private Vector3[] _impulses = [];
    // The impulses the last step gave bodies, for Hold.
    private readonly List<(IFluidBody Body, Vector3 Linear, Vector3 Angular)> _held = [];

    internal FluidVolume(Node node)
    {
        _node = node;
        _random = new Random(StableSeed(node.Name));
        Current = node.Components?.Fluid ?? new();
        _solver = new FluidSolver(Math.Clamp(Current.MaxParticles, 1, ParticleLimit));
        Refresh();
    }

    public Node Node => _node;

    /// <summary>The component's settings on the node. Assigning validates and replaces them, as editing the component does.</summary>
    public FluidSettings Settings
    {
        get => _node.Components?.Fluid ?? Current;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            _node.Components = (_node.Components ?? new()) with { Fluid = value };
        }
    }

    /// <summary>Live particles.</summary>
    public int Count => _solver.Count;

    /// <summary>World-space particle centres, <see cref="Count"/> of them. Each step sorts them by grid cell, so their order changes.</summary>
    public ReadOnlySpan<Vector3> Positions => _solver.Positions;

    /// <summary>World-space particle velocities in m/s, in the order of <see cref="Positions"/>.</summary>
    public ReadOnlySpan<Vector3> Velocities => _solver.Velocities;

    /// <summary>Radius in metres of the particles, from the settings the volume last applied.</summary>
    public float ParticleRadius => Current.ParticleRadius;

    /// <summary>Mass in kilograms of one particle of liquid at rest density (1000 kg/m³).</summary>
    public float ParticleMass => _solver.ParticleMass(Current.ParticleRadius);

    /// <summary>Counts every change to the particles, so a renderer uploads them only when it moves.</summary>
    public int Version { get; private set; }

    /// <summary>True once the scene has stepped this liquid; the Fill box is then no longer rebuilt from the settings.</summary>
    public bool Simulated { get; private set; }

    /// <summary>The box around the live particle centres; empty when there are none.</summary>
    public Aabb Bounds => Count == 0 ? Aabb.Empty : Aabb.FromPoints(Positions);

    internal FluidSettings Current { get; private set; }

    /// <summary>Most particles the volume may hold this step: its own cap within what the scene has left.</summary>
    internal int Budget { get; set; } = int.MaxValue;

    private int Cap => Math.Min(Math.Min(Current.MaxParticles, Budget), _solver.Capacity);

    /// <summary>Adds one particle at a world position with a velocity in m/s. False when the volume is full.</summary>
    public bool Emit(Vector3 position, Vector3 velocity)
    {
        if (Count >= Cap || !Finite(position) || !Finite(velocity)) return false;
        _solver.Add(position, velocity);
        Version++;
        return true;
    }

    /// <summary>
    /// Adds up to <paramref name="count"/> particles around <paramref name="position"/>, each moved by up to
    /// <paramref name="jitter"/> metres in every axis. Returns how many fit.
    /// </summary>
    public int Emit(int count, Vector3 position, Vector3 velocity, float jitter)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (!float.IsFinite(jitter) || jitter < 0) throw new ArgumentOutOfRangeException(nameof(jitter));
        var added = 0;
        while (added < count && Emit(position + Jitter(jitter), velocity)) added++;
        return added;
    }

    /// <summary>Fills a world-axis-aligned box with liquid at rest spacing (twice the particle radius). Returns how many particles fit.</summary>
    public int AddBox(Vector3 center, Vector3 size)
    {
        if (!Finite(center) || !Finite(size) || size.X < 0 || size.Y < 0 || size.Z < 0)
            throw new ArgumentOutOfRangeException(nameof(size), "Use a finite centre and a nonnegative size.");
        return Fill(Matrix4x4.CreateTranslation(center), size);
    }

    /// <summary>Removes every particle.</summary>
    public void Clear()
    {
        _solver.Clear();
        Version++;
    }

    /// <summary>
    /// Kicks the particles within <paramref name="radius"/> metres of <paramref name="center"/> by
    /// <paramref name="velocityChange"/> m/s at the centre, fading linearly to nothing at the radius: a splash or a stir.
    /// Returns how many particles it moved.
    /// </summary>
    public int ApplyImpulse(Vector3 center, float radius, Vector3 velocityChange)
    {
        if (!float.IsFinite(radius) || radius <= 0 || !Finite(center) || !Finite(velocityChange))
            throw new ArgumentOutOfRangeException(nameof(radius), "Use a positive radius and a finite centre and velocity.");
        var moved = 0;
        var positions = _solver.Positions;
        var velocities = _solver.MutableVelocities;
        for (var i = 0; i < positions.Length; i++)
        {
            var distance = Vector3.Distance(positions[i], center);
            if (distance >= radius) continue;
            velocities[i] += velocityChange * (1 - distance / radius);
            moved++;
        }
        if (moved > 0) Version++;
        return moved;
    }

    /// <summary>
    /// Takes up the node's settings: validates a new record, resizes for a new cap and, until the first step, rebuilds the
    /// Fill box when it, the radius or the node transform changed. False when the settings are invalid.
    /// </summary>
    internal bool Refresh()
    {
        if (_node.Components?.Fluid is not { } settings) return false;
        if (!ReferenceEquals(settings, _checked))
        {
            _checked = settings;
            try
            {
                settings.Validate();
                _invalid = false;
            }
            catch (ArgumentException error)
            {
                _invalid = true;
                Log.Write(LogLevel.Warning, $"Fluid on '{_node.Name}': {error.Message}", new(LogTopic.Game, _node));
            }
        }
        if (_invalid) return false;
        Current = settings;
        if (settings.MaxParticles != _solver.Capacity)
        {
            _solver.Resize(settings.MaxParticles);
            Version++;
        }
        if (Simulated) return true;
        var seed = (settings.Fill, settings.Size, settings.ParticleRadius, settings.MaxParticles, _node.WorldMatrix);
        if (seed != _seed)
        {
            _seed = seed;
            _solver.Clear();
            if (settings.Fill == FluidFill.Box)
                Fill(_node.WorldMatrix, settings.Size);
            Version++;
        }
        return true;
    }

    /// <summary>
    /// One fixed step: pour, solve, then age and cull. Impulses on bodies go to the colliders' bodies and are added to
    /// <paramref name="bodyImpulses"/>, which holds what the volumes stepped before this one gave them in this step.
    /// </summary>
    internal void Step(float dt, FluidSceneSettings scene, FluidCollider[] colliders, int colliderCount, Span<Vector3> bodyImpulses)
    {
        Simulated = true;
        var settings = Current;
        if (Count > Cap) _solver.Truncate(Cap);
        Pour(settings, dt);
        if (_impulses.Length < colliderCount * 2) _impulses = new Vector3[colliderCount * 2];
        var impulses = _impulses.AsSpan(0, colliderCount * 2);
        var substeps = scene.Substeps;
        var parameters = new FluidStepParameters(settings.ParticleRadius, scene.Gravity * settings.GravityScale, scene.Iterations,
            settings.Viscosity, settings.SurfaceTension, settings.Vorticity, settings.CollisionLayers, ContactFriction, settings.Buoyancy);
        _held.Clear();
        for (var substep = 0; substep < substeps; substep++)
        {
            _solver.Step(dt / substeps, parameters, colliders, colliderCount, impulses, bodyImpulses);
            if (settings.Buoyancy > 0)
                for (var c = 0; c < colliderCount; c++)
                    if (colliders[c].Body is { IsDestroyed: false } body && (impulses[2 * c] != Vector3.Zero || impulses[2 * c + 1] != Vector3.Zero))
                    {
                        var (linear, angular) = (impulses[2 * c] * settings.Buoyancy, impulses[2 * c + 1] * settings.Buoyancy);
                        body.ApplyImpulse(linear);
                        body.ApplyAngularImpulse(angular);
                        bodyImpulses[2 * c] += linear;
                        bodyImpulses[2 * c + 1] += angular;
                        _held.Add((body, linear, angular));
                    }
        }
        Cull(settings);
        Version++;
    }

    /// <summary>A step the scene dropped to keep its frame rate: the liquid stays put and pushes bodies as it last did.</summary>
    internal void Hold()
    {
        foreach (var (body, linear, angular) in _held)
            if (!body.IsDestroyed)
            {
                body.ApplyImpulse(linear);
                body.ApplyAngularImpulse(angular);
            }
    }

    private void Pour(FluidSettings settings, float dt)
    {
        if (settings.EmissionRate <= 0)
        {
            _emissionDebt = 0;
            return;
        }
        _emissionDebt += settings.EmissionRate * dt;
        var world = _node.WorldMatrix;
        var origin = world.Translation;
        var forward = SafeNormalize(Vector3.TransformNormal(-Vector3.UnitZ, world), -Vector3.UnitZ);
        var right = SafeNormalize(Vector3.TransformNormal(Vector3.UnitX, world), Vector3.UnitX);
        var up = Vector3.Cross(right, forward);
        var velocity = forward * settings.EmissionSpeed;
        while (_emissionDebt >= 1)
        {
            _emissionDebt--;
            var angle = _random.NextSingle() * MathF.Tau;
            var distance = settings.EmissionRadius * MathF.Sqrt(_random.NextSingle());
            var position = origin + (right * MathF.Cos(angle) + up * MathF.Sin(angle)) * distance
                + forward * (settings.EmissionSpeed * dt * _random.NextSingle());
            if (!Emit(position, velocity)) _emissionDebt = 0;
        }
    }

    private void Cull(FluidSettings settings)
    {
        var bounds = settings.Bounds;
        var inside = Matrix4x4.Invert(_node.WorldMatrix, out var inverse);
        var positions = _solver.Positions;
        var ages = _solver.Ages;
        for (var i = _solver.Count - 1; i >= 0; i--)
        {
            var expired = settings.Lifetime > 0 && ages[i] > settings.Lifetime;
            var local = inside ? Vector3.Abs(Vector3.Transform(positions[i], inverse)) : Vector3.Zero;
            if (expired || local.X > bounds.X || local.Y > bounds.Y || local.Z > bounds.Z || !Finite(positions[i]))
            {
                _solver.RemoveAt(i);
                positions = _solver.Positions;
                ages = _solver.Ages;
            }
        }
    }

    // Lattice points at rest spacing inside the box of size*scale placed by the transform, centred on its origin.
    private int Fill(Matrix4x4 transform, Vector3 size)
    {
        if (!Matrix4x4.Decompose(transform, out var scale, out var rotation, out var center)) return 0;
        var spacing = 2 * Current.ParticleRadius;
        var extent = size * Vector3.Abs(scale);
        var cells = extent / spacing + new Vector3(1e-3f);
        var counts = new Vector3(MathF.Floor(cells.X), MathF.Floor(cells.Y), MathF.Floor(cells.Z));
        if (counts.X < 1 || counts.Y < 1 || counts.Z < 1) return 0;
        var corner = -(counts - Vector3.One) * (spacing / 2);
        var added = 0;
        for (var y = 0; y < counts.Y; y++)
            for (var z = 0; z < counts.Z; z++)
                for (var x = 0; x < counts.X; x++)
                {
                    var local = corner + new Vector3(x, y, z) * spacing;
                    if (!Emit(center + Vector3.Transform(local, rotation), Vector3.Zero)) return added;
                    added++;
                }
        return added;
    }

    private Vector3 Jitter(float amount) =>
        amount == 0 ? Vector3.Zero : new Vector3(_random.NextSingle() * 2 - 1, _random.NextSingle() * 2 - 1, _random.NextSingle() * 2 - 1) * amount;

    private static Vector3 SafeNormalize(Vector3 value, Vector3 fallback) =>
        value.LengthSquared() > 1e-12f ? Vector3.Normalize(value) : fallback;

    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static int StableSeed(string name)
    {
        var hash = 2166136261u;
        foreach (var c in name) hash = (hash ^ c) * 16777619u;
        return (int)(hash & 0x7fffffff);
    }
}
