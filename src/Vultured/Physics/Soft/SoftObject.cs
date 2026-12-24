using System.Numerics;

namespace Vultured.Physics.Soft;

/// <summary>
/// Particles joined by XPBD constraints: the state <see cref="Cloth"/> and <see cref="SoftBody"/> share. Arrays are
/// structure-of-arrays and sized once at creation, so a step allocates nothing. Positions are world space.
/// </summary>
public abstract class SoftObject
{
    private readonly List<PinSlot> _pins = [];
    private readonly float[] _freeInverseMass;
    private readonly Vector3[] _rest;
    // Long-range attachments: each free particle's nearest pinned particle (-1 for none) and their rest distance.
    private readonly int[] _tetherTo;
    private readonly float[] _tetherLength;
    private bool _tethersDirty;

    internal readonly Vector3[] X;
    internal readonly Vector3[] Prev;
    internal readonly Vector3[] V;
    /// <summary>Positions after the previous step: the start point for render interpolation.</summary>
    internal readonly Vector3[] StepStart;
    /// <summary>Inverse mass; zero for pinned particles.</summary>
    internal readonly float[] W;
    /// <summary>Pairs of particle indices.</summary>
    internal readonly int[] Edges;
    internal readonly float[] EdgeRest;

    private protected SoftObject(Vector3[] positions, float[] masses, int[] edges)
    {
        var count = positions.Length;
        X = positions;
        Prev = (Vector3[])positions.Clone();
        StepStart = (Vector3[])positions.Clone();
        V = new Vector3[count];
        W = new float[count];
        for (var i = 0; i < count; i++) W[i] = masses[i] > 0 ? 1f / masses[i] : 0f;
        _freeInverseMass = (float[])W.Clone();
        _rest = (Vector3[])positions.Clone();
        _tetherTo = new int[count];
        Array.Fill(_tetherTo, -1);
        _tetherLength = new float[count];
        Edges = ConstraintOrder.Apply(edges, 2, ConstraintOrder.ByColor(edges, 2, count));
        EdgeRest = new float[edges.Length / 2];
        for (var i = 0; i < EdgeRest.Length; i++)
            EdgeRest[i] = Vector3.Distance(positions[Edges[2 * i]], positions[Edges[2 * i + 1]]);
        foreach (var m in masses) TotalMass += m;
    }

    public SoftWorld? World { get; internal set; }

    public int ParticleCount => X.Length;
    public int EdgeCount => EdgeRest.Length;
    public float TotalMass { get; }

    public ReadOnlySpan<Vector3> Positions => X;
    public ReadOnlySpan<Vector3> Velocities => V;

    /// <summary>Inverse of each particle's mass; zero while pinned.</summary>
    public ReadOnlySpan<float> InverseMasses => W;

    /// <summary>Rest length of each edge, in the order of <see cref="EdgeParticles"/>.</summary>
    public ReadOnlySpan<float> EdgeRestLengths => EdgeRest;

    /// <summary>Particle pairs of the distance constraints, two indices per edge.</summary>
    public ReadOnlySpan<int> EdgeParticles => Edges;

    /// <summary>XPBD compliance of the edges (metres per newton); 0 is as stiff as the substeps allow.</summary>
    public float EdgeCompliance { get; set; }

    /// <summary>Velocity decay per second applied to every particle; 0 keeps all energy the solver keeps.</summary>
    public float Damping { get; set; } = 0.1f;

    /// <summary>Distance particles keep from colliders, in metres: the thickness of the material.</summary>
    public float CollisionRadius { get; set; } = 0.02f;

    /// <summary>Coulomb friction coefficient against colliders, used for both sticking and sliding.</summary>
    public float Friction { get; set; } = 0.5f;

    /// <summary>Whether contacts push dynamic PhysX bodies back (two-way coupling).</summary>
    public bool PushesBodies { get; set; } = true;

    /// <summary>
    /// Keeps every free particle within its rest distance of the nearest pinned particle (long-range attachments,
    /// Kim, Chentanez and Müller 2012), so cloth hung from a few pins does not stretch near them.
    /// </summary>
    public bool Tethers { get; set; } = true;

    /// <summary>Reads the wind once per step, before the substeps.</summary>
    internal virtual void SampleAir(IWind? air) { }

    /// <summary>Holds a particle at a fixed world position (its current one by default).</summary>
    public void Pin(int particle, Vector3? position = null)
    {
        ValidateParticle(particle);
        Unpin(particle);
        var target = position ?? X[particle];
        _pins.Add(new PinSlot(particle, null, target));
        _tethersDirty = true;
        X[particle] = Prev[particle] = StepStart[particle] = target;
        V[particle] = Vector3.Zero;
        W[particle] = 0;
    }

    /// <summary>
    /// Makes a particle ride on <paramref name="body"/> at its current offset from the body, following the body's
    /// interpolated pose through the substeps. One-way: the body does not feel the pull.
    /// </summary>
    public void PinToBody(int particle, PhysicsBody body)
    {
        ValidateParticle(particle);
        ArgumentNullException.ThrowIfNull(body);
        Unpin(particle);
        var local = Vector3.Transform(X[particle] - body.Position, Quaternion.Inverse(body.Rotation));
        _pins.Add(new PinSlot(particle, body, local));
        _tethersDirty = true;
        V[particle] = Vector3.Zero;
        W[particle] = 0;
    }

    /// <summary>Releases a pinned particle; does nothing if it is free.</summary>
    public void Unpin(int particle)
    {
        ValidateParticle(particle);
        var index = _pins.FindIndex(p => p.Particle == particle);
        if (index < 0) return;
        _pins.RemoveAt(index);
        W[particle] = _freeInverseMass[particle];
        _tethersDirty = true;
    }

    public bool IsPinned(int particle) => _pins.Exists(p => p.Particle == particle);

    /// <summary>Moves every particle by <paramref name="offset"/>, without changing velocities.</summary>
    public void Translate(Vector3 offset)
    {
        for (var i = 0; i < X.Length; i++)
        {
            X[i] += offset;
            Prev[i] += offset;
            StepStart[i] += offset;
        }
        for (var i = 0; i < _pins.Count; i++)
            if (_pins[i].Body is null) _pins[i] = _pins[i] with { Local = _pins[i].Local + offset };
    }

    /// <summary>Adds <paramref name="velocity"/> to every free particle.</summary>
    public void AddVelocity(Vector3 velocity)
    {
        for (var i = 0; i < V.Length; i++)
            if (W[i] > 0) V[i] += velocity;
    }

    /// <summary>Kinetic energy plus gravitational potential energy relative to y = 0, in joules; pinned particles count no mass.</summary>
    public float Energy(Vector3 gravity)
    {
        var energy = 0f;
        for (var i = 0; i < X.Length; i++)
        {
            if (W[i] == 0) continue;
            var m = 1f / W[i];
            energy += 0.5f * m * V[i].LengthSquared() - m * Vector3.Dot(gravity, X[i]);
        }
        return energy;
    }

    /// <summary>Axis-aligned bounds of the particles.</summary>
    public (Vector3 Min, Vector3 Max) Bounds()
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var p in X)
        {
            min = Vector3.Min(min, p);
            max = Vector3.Max(max, p);
        }
        return (min, max);
    }

    /// <summary>
    /// Render geometry with its fixed parts (indices, texture coordinates). Its vertex count is what
    /// <see cref="WriteVertices"/> fills.
    /// </summary>
    public abstract MeshData CreateMeshData();

    /// <summary>
    /// Writes world-space positions, normals and tangents for <see cref="CreateMeshData"/>'s layout, blending the
    /// last two steps by <paramref name="alpha"/> (pass <see cref="SoftWorld.Alpha"/>).
    /// </summary>
    public abstract void WriteVertices(Span<Vertex> vertices, float alpha);

    // ---- Stepping, driven by SoftWorld ----

    internal void BeginStep()
    {
        X.CopyTo(StepStart, 0);
        if (_tethersDirty) BuildTethers();
    }

    /// <summary>Pulls free particles back inside their tether to the nearest pin; only the free end moves.</summary>
    internal void SolveTethers()
    {
        if (!Tethers || _pins.Count == 0) return;
        var x = X;
        for (var i = 0; i < x.Length; i++)
        {
            var anchor = _tetherTo[i];
            if (anchor < 0 || W[i] == 0) continue;
            var d = x[i] - x[anchor];
            var lengthSquared = d.LengthSquared();
            var limit = _tetherLength[i];
            if (lengthSquared <= limit * limit) continue;
            x[i] = x[anchor] + d * (limit / MathF.Sqrt(lengthSquared));
        }
    }

    // Straight-line rest distance stands in for the geodesic one. They agree on flat cloth and in solids, whose material fills the straight path.
    private void BuildTethers()
    {
        _tethersDirty = false;
        Array.Fill(_tetherTo, -1);
        for (var i = 0; i < _rest.Length; i++)
        {
            var best = float.MaxValue;
            foreach (var pin in _pins)
            {
                var distance = Vector3.Distance(_rest[i], _rest[pin.Particle]);
                if (distance >= best) continue;
                best = distance;
                _tetherTo[i] = pin.Particle;
                _tetherLength[i] = distance;
            }
        }
    }

    /// <summary>External accelerations other than gravity, applied to velocities.</summary>
    internal virtual void ApplyForces(float h, SoftWorld world) { }

    internal void Integrate(float h, Vector3 gravity)
    {
        var dv = gravity * h;
        for (var i = 0; i < X.Length; i++)
        {
            Prev[i] = X[i];
            if (W[i] == 0) continue;
            V[i] += dv;
            X[i] += V[i] * h;
        }
    }

    /// <summary>Places pinned particles; body pins follow the body's pose blended by <paramref name="alpha"/> across the step.</summary>
    internal void ApplyPins(float alpha)
    {
        foreach (var pin in _pins)
        {
            if (pin.Body is null)
            {
                X[pin.Particle] = pin.Local;
                continue;
            }
            if (pin.Body.IsDestroyed) continue;
            pin.Body.GetInterpolatedPose(alpha, out var position, out var rotation);
            X[pin.Particle] = position + Vector3.Transform(pin.Local, rotation);
        }
    }

    internal abstract void SolveConstraints(float h);

    internal void SolveEdges(float h)
    {
        var alphaTilde = EdgeCompliance / (h * h);
        var x = X;
        var w = W;
        var edges = Edges;
        var rest = EdgeRest;
        for (var i = 0; i < rest.Length; i++)
        {
            int a = edges[2 * i], b = edges[2 * i + 1];
            float wa = w[a], wb = w[b];
            var wSum = wa + wb;
            if (wSum == 0) continue;
            var d = x[a] - x[b];
            var length = d.Length();
            if (length < 1e-9f) continue;
            var lambda = -(length - rest[i]) / (wSum + alphaTilde);
            var correction = d * (lambda / length);
            x[a] += correction * wa;
            x[b] -= correction * wb;
        }
    }

    internal void UpdateVelocities(float h)
    {
        var keep = 1f / (1f + Damping * h);
        var inverseH = 1f / h;
        for (var i = 0; i < X.Length; i++)
            V[i] = (X[i] - Prev[i]) * (inverseH * (W[i] == 0 ? 1f : keep));
    }

    /// <summary>The particle positions blended between the last two steps.</summary>
    private protected Vector3 Interpolated(int particle, float alpha) => Vector3.Lerp(StepStart[particle], X[particle], alpha);

    private void ValidateParticle(int particle) => ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)particle, (uint)X.Length, nameof(particle));

    /// <param name="Local">World position for a world pin; offset in the body's frame for a body pin.</param>
    private readonly record struct PinSlot(int Particle, PhysicsBody? Body, Vector3 Local);
}
