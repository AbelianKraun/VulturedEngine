using System.Numerics;

namespace Vultured;

/// <summary>
/// Position Based Fluids (Macklin and Müller 2013) on structure-of-arrays particle state: predict, find neighbours on
/// a hashed uniform grid, solve the density constraint, collide, then derive velocity with vorticity confinement and
/// XSPH viscosity. Work is split into fixed chunks of particles, so results do not depend on the thread count.
/// </summary>
internal sealed class FluidSolver
{
    private const int MaxNeighbours = 64;
    private const int ChunkSize = 128;
    private const float RestDensity = 1000;
    private const float MaxSpeed = 60;
    // Artificial pressure (Macklin and Müller, eq. 13): k, n and Δq as a fraction of the kernel radius.
    private const float CorrectionStrength = 0.1f;
    private const float CorrectionDistance = 0.2f;
    // Constraint softness as a fraction of the gradient sum of a particle at rest.
    private const float Relaxation = 0.1f;

    private Vector3[] _positions = [];
    private Vector3[] _velocities = [];
    private Vector3[] _predicted = [];
    private Vector3[] _scratch = [];
    private Vector3[] _vorticity = [];
    private Vector3[] _wallGradient = [];
    private float[] _lambda = [];
    private float[] _age = [];
    // Neighbour lists, MaxNeighbours slots per particle, grown with the particle count rather than the capacity: they
    // take more memory than all the other arrays together, and a volume rarely holds as many particles as it may.
    private int[] _neighbours = [];
    private int[] _neighbourCount = [];
    private int[] _cell = [];
    private long[] _keys = [];
    private long[] _spareKeys = [];
    private int[] _sorted = [];
    private int[] _cellStart = [];
    private int[] _cursor = [];
    private Vector3[] _impulses = [];
    // Density a solid adds to a particle at distance s from its surface, sampled over [0, h].
    private readonly float[] _wallTable = new float[WallSamples + 1];
    private const int WallSamples = 64;

    private readonly Action<int> _findNeighbours, _solveLambda, _solveDelta, _computeVorticity, _confineVorticity, _applyViscosity;

    private float _radius = -1, _h, _h2, _poly6, _spiky, _volume, _epsilon, _correctionScale, _correctionReference;
    private float _dt, _viscosity, _vorticityStrength, _cohesion, _mass, _friction;
    private Vector3 _gravity;
    // The colliders as given, and as posed for the current iteration: dynamic bodies moved by what this step does to them.
    private FluidCollider[] _given = [], _colliders = [];
    // Collider bounds grown by the kernel radius and by the particle radius; empty for colliders on other layers.
    private Aabb[] _reach = [], _touch = [];
    // Per collider with a body: its centre of mass as given and as posed, and the gravity it falls with.
    private Vector3[] _givenCenters = [], _centers = [], _bodyGravity = [];
    private int _colliderCount;
    private uint _collisionLayers;
    private bool _lastIteration;

    public FluidSolver(int capacity)
    {
        _findNeighbours = Chunked(FindNeighbours);
        _solveLambda = SolveLambda;
        _solveDelta = SolveDelta;
        _computeVorticity = Chunked(ComputeVorticity);
        _confineVorticity = Chunked(ConfineVorticity);
        _applyViscosity = Chunked(ApplyViscosity);
        Resize(capacity);
    }

    public int Count { get; private set; }
    public int Capacity => _positions.Length;
    public ReadOnlySpan<Vector3> Positions => _positions.AsSpan(0, Count);
    public ReadOnlySpan<Vector3> Velocities => _velocities.AsSpan(0, Count);
    public Span<Vector3> MutableVelocities => _velocities.AsSpan(0, Count);
    public ReadOnlySpan<float> Ages => _age.AsSpan(0, Count);

    /// <summary>Mass in kilograms of one particle of radius <paramref name="radius"/> in liquid at rest.</summary>
    public float ParticleMass(float radius)
    {
        Configure(radius);
        return _mass;
    }

    /// <summary>Grows or shrinks the arrays; particles past a smaller capacity are dropped.</summary>
    public void Resize(int capacity)
    {
        Array.Resize(ref _positions, capacity);
        Array.Resize(ref _velocities, capacity);
        Array.Resize(ref _predicted, capacity);
        Array.Resize(ref _scratch, capacity);
        Array.Resize(ref _vorticity, capacity);
        Array.Resize(ref _lambda, capacity);
        Array.Resize(ref _wallGradient, capacity);
        Array.Resize(ref _age, capacity);
        Array.Resize(ref _cell, capacity);
        Array.Resize(ref _keys, capacity);
        Array.Resize(ref _spareKeys, capacity);
        Array.Resize(ref _sorted, capacity);
        Array.Resize(ref _neighbourCount, capacity);
        if (_neighbours.Length > capacity * MaxNeighbours) _neighbours = [];
        var buckets = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(capacity, 1) * 2);
        _cellStart = new int[buckets + 1];
        _cursor = new int[buckets];
        Count = Math.Min(Count, capacity);
    }

    public bool Add(Vector3 position, Vector3 velocity)
    {
        if (Count == Capacity) return false;
        _positions[Count] = position;
        _velocities[Count] = velocity;
        _age[Count] = 0;
        Count++;
        return true;
    }

    /// <summary>Removes particle <paramref name="index"/>; the last particle takes its place.</summary>
    public void RemoveAt(int index)
    {
        Count--;
        _positions[index] = _positions[Count];
        _velocities[index] = _velocities[Count];
        _age[index] = _age[Count];
    }

    public void Clear() => Count = 0;

    public void Truncate(int count) => Count = Math.Clamp(count, 0, Count);

    /// <summary>
    /// Advances the particles by <paramref name="dt"/> seconds. <paramref name="impulses"/> receives, per collider, the
    /// linear impulse (index 2c) and the angular impulse about its body's centre of mass (2c + 1) the liquid gave it;
    /// <paramref name="earlierImpulses"/> holds, in the same layout, what other liquids gave the bodies in this step.
    /// </summary>
    public void Step(float dt, in FluidStepParameters parameters, FluidCollider[] colliders, int colliderCount, Span<Vector3> impulses,
        ReadOnlySpan<Vector3> earlierImpulses)
    {
        impulses.Clear();
        for (var i = 0; i < Count; i++) _age[i] += dt;
        if (Count == 0) return;
        Configure(parameters.Radius);
        _dt = dt;
        _gravity = parameters.Gravity;
        _viscosity = parameters.Viscosity;
        _vorticityStrength = parameters.Vorticity;
        _cohesion = parameters.SurfaceTension;
        _given = colliders;
        _colliderCount = colliderCount;
        _collisionLayers = parameters.CollisionLayers;
        _friction = parameters.Friction;
        if (_reach.Length < colliderCount)
        {
            var length = colliders.Length;
            (_reach, _touch, _colliders) = (new Aabb[length], new Aabb[length], new FluidCollider[length]);
            (_givenCenters, _centers, _bodyGravity) = (new Vector3[length], new Vector3[length], new Vector3[length]);
        }
        for (var c = 0; c < colliderCount; c++)
        {
            Pose(c, colliders[c]);
            if (colliders[c].Body is not { } body) continue;
            _givenCenters[c] = _centers[c] = body.CenterOfMass;
            _bodyGravity[c] = body.Gravity;
        }
        var chunks = (Count + ChunkSize - 1) / ChunkSize;
        var impulseSlots = chunks * colliderCount * 2;
        if (_impulses.Length < impulseSlots) _impulses = new Vector3[impulseSlots];
        _impulses.AsSpan(0, impulseSlots).Clear();

        BuildGrid();
        if (_neighbours.Length < Count * MaxNeighbours)
            _neighbours = new int[Math.Min((int)BitOperations.RoundUpToPowerOf2((uint)Count), Capacity) * MaxNeighbours];
        Run(_findNeighbours);
        for (var iteration = 0; iteration < parameters.Iterations; iteration++)
        {
            _lastIteration = iteration == parameters.Iterations - 1;
            PoseBodies(chunks, parameters.Buoyancy, earlierImpulses);
            Run(_solveLambda);
            PoseBodies(chunks, parameters.Buoyancy, earlierImpulses);
            Run(_solveDelta);
            (_predicted, _scratch) = (_scratch, _predicted);
        }
        if (_vorticityStrength > 0)
        {
            Run(_computeVorticity);
            Run(_confineVorticity);
            (_velocities, _scratch) = (_scratch, _velocities);
        }
        if (_viscosity > 0)
        {
            Run(_applyViscosity);
            (_velocities, _scratch) = (_scratch, _velocities);
        }
        (_positions, _predicted) = (_predicted, _positions);

        for (var chunk = 0; chunk < chunks; chunk++)
            for (var slot = 0; slot < colliderCount * 2; slot++)
                impulses[slot] += _impulses[chunk * colliderCount * 2 + slot];
    }

    private void Pose(int c, in FluidCollider collider)
    {
        _colliders[c] = collider;
        var collides = (collider.LayerBit & _collisionLayers) != 0;
        _reach[c] = collides ? collider.Bounds.Expand(_h) : Aabb.Empty;
        _touch[c] = collides ? collider.Bounds.Expand(_radius) : Aabb.Empty;
    }

    // A body the liquid pushes moves under that push and its gravity during the step. Colliding with it where it will be,
    // rather than holding it still and handing it the whole reaction afterwards, shares momentum between a light body and
    // the particles it meets instead of bouncing it back and forth between them.
    private void PoseBodies(int chunks, float buoyancy, ReadOnlySpan<Vector3> earlierImpulses)
    {
        var stride = _colliderCount * 2;
        for (var c = 0; c < _colliderCount; c++)
        {
            ref readonly var given = ref _given[c];
            if (given.Body is not { } body) continue;
            var impulse = Vector3.Zero;
            var angularImpulse = Vector3.Zero;
            for (var chunk = 0; chunk < chunks; chunk++)
            {
                impulse += _impulses[chunk * stride + 2 * c];
                angularImpulse += _impulses[chunk * stride + 2 * c + 1];
            }
            var (linear, angular) = body.VelocityChange(earlierImpulses[2 * c] + impulse * buoyancy, earlierImpulses[2 * c + 1] + angularImpulse * buoyancy);
            var offset = (linear + _bodyGravity[c] * _dt) * _dt;
            _centers[c] = _givenCenters[c] + offset;
            Pose(c, given.Moved(_givenCenters[c], offset, angular * _dt, _dt));
        }
    }

    private void Configure(float radius)
    {
        if (radius == _radius) return;
        _radius = radius;
        _h = 4 * radius;
        _h2 = _h * _h;
        _poly6 = 315 / (64 * MathF.PI * MathF.Pow(_h, 9));
        _spiky = -45 / (MathF.PI * MathF.Pow(_h, 6));
        // Normalise the particle volume so liquid packed at rest spacing sits exactly at rest density.
        var spacing = 2 * radius;
        var reach = (int)MathF.Ceiling(_h / spacing);
        var sum = 0f;
        var gradient = Vector3.Zero;
        var gradientSquares = 0f;
        for (var x = -reach; x <= reach; x++)
            for (var y = -reach; y <= reach; y++)
                for (var z = -reach; z <= reach; z++)
                {
                    var offset = new Vector3(x, y, z) * spacing;
                    var r2 = offset.LengthSquared();
                    if (r2 >= _h2) continue;
                    sum += Poly6(r2);
                    if (r2 == 0) continue;
                    var g = Spiky(offset, MathF.Sqrt(r2));
                    gradient += g;
                    gradientSquares += g.LengthSquared();
                }
        _volume = 1 / sum;
        _mass = RestDensity * _volume;
        var restDenominator = _volume * _volume * (gradientSquares + gradient.LengthSquared());
        _epsilon = Relaxation * restDenominator;
        _correctionReference = 1 / Poly6(CorrectionDistance * CorrectionDistance * _h2);
        _correctionScale = CorrectionStrength / restDenominator;

        // Solids count as liquid packed at rest spacing behind their surface, its first layer a particle radius deep,
        // so particles against a wall are not under-dense and do not crowd it.
        for (var sample = 0; sample <= WallSamples; sample++)
        {
            var s = _h * sample / WallSamples;
            var wall = 0f;
            for (var layer = 0; s + radius + layer * spacing < _h; layer++)
                for (var x = -reach; x <= reach; x++)
                    for (var z = -reach; z <= reach; z++)
                        wall += Poly6(MathF.Pow(s + radius + layer * spacing, 2) + (x * x + z * z) * spacing * spacing);
            _wallTable[sample] = wall * _volume;
        }
    }

    /// <summary>The density ratio solids add at distance <paramref name="s"/> from their surface, and its derivative.</summary>
    private (float Density, float Slope) Wall(float s)
    {
        var position = Math.Clamp(s, 0, _h) / _h * WallSamples;
        var index = Math.Min((int)position, WallSamples - 1);
        var slope = (_wallTable[index + 1] - _wallTable[index]) * (WallSamples / _h);
        return (_wallTable[index] + slope * (position - index) * (_h / WallSamples), slope);
    }

    private float Poly6(float r2)
    {
        var d = _h2 - r2;
        return d > 0 ? _poly6 * d * d * d : 0;
    }

    /// <summary>Gradient with respect to particle i of the spiky kernel for <paramref name="offset"/> = p_i − p_j.</summary>
    private Vector3 Spiky(Vector3 offset, float r)
    {
        if (r <= 1e-9f || r >= _h) return Vector3.Zero;
        var d = _h - r;
        return offset * (_spiky * d * d / r);
    }

    private static long Key((int X, int Y, int Z) cell) =>
        ((long)(cell.X & 0x1FFFFF) << 42) | ((long)(cell.Y & 0x1FFFFF) << 21) | (long)(cell.Z & 0x1FFFFF);

    private (int X, int Y, int Z) Cell(Vector3 position) =>
        ((int)MathF.Floor(position.X / _h), (int)MathF.Floor(position.Y / _h), (int)MathF.Floor(position.Z / _h));

    private int Hash((int X, int Y, int Z) cell) =>
        (int)(((uint)cell.X * 73856093u ^ (uint)cell.Y * 19349663u ^ (uint)cell.Z * 83492791u) & (uint)(_cellStart.Length - 2));

    // Predicts each particle under gravity, then counting-sorts the particle indices by cell hash; the table has a
    // power-of-two number of buckets plus one end slot.
    private void BuildGrid()
    {
        var buckets = _cellStart.Length - 1;
        Array.Clear(_cellStart);
        for (var i = 0; i < Count; i++)
        {
            var v = _velocities[i] + _gravity * _dt;
            var speed = v.Length();
            if (speed > MaxSpeed) v *= MaxSpeed / speed;
            _velocities[i] = v;
            var predicted = _predicted[i] = _positions[i] + v * _dt;
            var cell = Cell(predicted);
            var hash = Hash(cell);
            _keys[i] = Key(cell);
            _cell[i] = hash;
            _cellStart[hash + 1]++;
        }
        for (var b = 0; b < buckets; b++) _cellStart[b + 1] += _cellStart[b];
        _cellStart.AsSpan(0, buckets).CopyTo(_cursor);
        for (var i = 0; i < Count; i++) _sorted[_cursor[_cell[i]]++] = i;
        // Store the particles in bucket order, so a bucket is a run of indices and neighbours sit close in memory.
        Reorder(ref _positions, ref _scratch);
        Reorder(ref _velocities, ref _scratch);
        Reorder(ref _predicted, ref _scratch);
        Reorder(ref _age, ref _lambda);
        Reorder(ref _keys, ref _spareKeys);
    }

    private void Reorder<T>(ref T[] values, ref T[] spare)
    {
        for (var s = 0; s < Count; s++) spare[s] = values[_sorted[s]];
        (values, spare) = (spare, values);
    }

    // The hot loops below work on spans and scalars rather than Vector3 operators: the same arithmetic, without the calls
    // a Debug build does not inline.
    private void FindNeighbours(int start, int end)
    {
        ReadOnlySpan<Vector3> predicted = _predicted.AsSpan(0, Count);
        ReadOnlySpan<long> keys = _keys.AsSpan(0, Count);
        ReadOnlySpan<int> cellStart = _cellStart;
        var h2 = _h2;
        for (var i = start; i < end; i++)
        {
            var p = predicted[i];
            var (cx, cy, cz) = Cell(p);
            var count = 0;
            var neighbours = _neighbours.AsSpan(i * MaxNeighbours, MaxNeighbours);
            for (var dz = -1; dz <= 1; dz++)
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        // Buckets are shared by cells whose hashes collide: the key keeps only this cell's particles.
                        var cell = (cx + dx, cy + dy, cz + dz);
                        var key = Key(cell);
                        var bucket = Hash(cell);
                        for (int j = cellStart[bucket], last = cellStart[bucket + 1]; j < last && count < MaxNeighbours; j++)
                        {
                            if (keys[j] != key || j == i) continue;
                            var q = predicted[j];
                            float x = p.X - q.X, y = p.Y - q.Y, z = p.Z - q.Z;
                            if (x * x + y * y + z * z < h2) neighbours[count++] = j;
                        }
                    }
            _neighbourCount[i] = count;
        }
    }

    private void SolveLambda(int chunk)
    {
        var start = chunk * ChunkSize;
        var end = Math.Min(start + ChunkSize, Count);
        var slots = _impulses.AsSpan(chunk * _colliderCount * 2, _colliderCount * 2);
        ReadOnlySpan<Vector3> predicted = _predicted.AsSpan(0, Count);
        float h = _h, h2 = _h2, poly6 = _poly6, spiky = _spiky, volume = _volume;
        for (var i = start; i < end; i++)
        {
            var p = predicted[i];
            var density = Poly6(0);
            float gx = 0, gy = 0, gz = 0, gradientSquares = 0;
            foreach (var j in _neighbours.AsSpan(i * MaxNeighbours, _neighbourCount[i]))
            {
                var q = predicted[j];
                float x = p.X - q.X, y = p.Y - q.Y, z = p.Z - q.Z;
                var r2 = x * x + y * y + z * z;
                var d = h2 - r2;
                if (d > 0) density += poly6 * d * d * d;
                var r = MathF.Sqrt(r2);
                if (r <= 1e-9f || r >= h) continue;
                var e = h - r;
                var scale = spiky * e * e / r;
                float ux = x * scale * volume, uy = y * scale * volume, uz = z * scale * volume;
                gx += ux;
                gy += uy;
                gz += uz;
                gradientSquares += ux * ux + uy * uy + uz * uz;
            }
            var gradientI = new Vector3(gx, gy, gz);
            var wallDensity = 0f;
            var wallGradient = Vector3.Zero;
            for (var c = 0; c < _colliderCount; c++)
            {
                ref readonly var collider = ref _colliders[c];
                if (!_reach[c].Contains(p)) continue;
                var distance = collider.SignedDistance(p, out var normal);
                if (distance >= _h) continue;
                var (wall, slope) = Wall(distance);
                wallDensity += wall;
                wallGradient += normal * slope;
            }
            _wallGradient[i] = wallGradient;
            gradientI += wallGradient;
            var constraint = density * _volume + wallDensity - 1;
            if (constraint < 0) constraint *= _cohesion;
            var lambda = -constraint / (gradientSquares + gradientI.LengthSquared() + _epsilon);
            _lambda[i] = lambda;
            if (lambda != 0 && wallGradient != Vector3.Zero) PushBodies(p, lambda, slots);
        }
    }

    // Pressure against a solid moves the particle by λ times the solid's density gradient; its body takes the reaction.
    private void PushBodies(Vector3 p, float lambda, Span<Vector3> slots)
    {
        for (var c = 0; c < _colliderCount; c++)
        {
            ref readonly var collider = ref _colliders[c];
            if (collider.Body is null || !_reach[c].Contains(p)) continue;
            var distance = collider.SignedDistance(p, out var normal);
            if (distance >= _h) continue;
            var impulse = normal * (Wall(distance).Slope * lambda * -_mass / _dt);
            slots[2 * c] += impulse;
            slots[2 * c + 1] += Vector3.Cross(p - _centers[c], impulse);
        }
    }

    // Moves each particle by its density correction and out of the solids into the spare array, so the corrections all
    // read the positions before any of them moved; on the last iteration also takes the velocity from the motion.
    private void SolveDelta(int chunk)
    {
        var start = chunk * ChunkSize;
        var end = Math.Min(start + ChunkSize, Count);
        var slots = _impulses.AsSpan(chunk * _colliderCount * 2, _colliderCount * 2);
        var friction = _lastIteration ? _friction : 0;
        var inverseDt = 1 / _dt;
        ReadOnlySpan<Vector3> predicted = _predicted.AsSpan(0, Count);
        ReadOnlySpan<float> lambdas = _lambda.AsSpan(0, Count);
        float h = _h, h2 = _h2, poly6 = _poly6, spiky = _spiky, reference = _correctionReference, strength = _correctionScale;
        for (var i = start; i < end; i++)
        {
            var p = predicted[i];
            var lambda = lambdas[i];
            float dx = 0, dy = 0, dz = 0;
            foreach (var j in _neighbours.AsSpan(i * MaxNeighbours, _neighbourCount[i]))
            {
                var q = predicted[j];
                float x = p.X - q.X, y = p.Y - q.Y, z = p.Z - q.Z;
                var r2 = x * x + y * y + z * z;
                var r = MathF.Sqrt(r2);
                if (r <= 1e-9f || r >= h) continue;
                var d = h2 - r2;
                var ratio = poly6 * d * d * d * reference;
                var e = h - r;
                var scale = spiky * e * e / r * (lambda + lambdas[j] - strength * ratio * ratio * ratio * ratio);
                dx += x * scale;
                dy += y * scale;
                dz += z * scale;
            }
            p = Collide(i, p + (new Vector3(dx, dy, dz) * _volume + _wallGradient[i] * lambda), friction, slots);
            // Friction slides a particle along one solid, which can push it into another where two meet.
            if (friction > 0) p = Collide(i, p, 0, slots);
            _scratch[i] = p;
            if (_lastIteration) _velocities[i] = (p - _positions[i]) * inverseDt;
        }
    }

    private Vector3 Collide(int i, Vector3 p, float friction, Span<Vector3> slots)
    {
        for (var c = 0; c < _colliderCount; c++)
        {
            ref readonly var collider = ref _colliders[c];
            if (!_touch[c].Contains(p)) continue;
            var distance = collider.SignedDistance(p, out var normal);
            if (distance >= _radius) continue;
            // A particle past the surface may be nearer another face of a thin solid: send it back out the face
            // it came in through, measured along that face's normal.
            if (distance < 0 && collider.SignedDistance(_positions[i], out var entryNormal) is var entry and > 0)
                (distance, normal) = (entry + Vector3.Dot(p - _positions[i], entryNormal), entryNormal);
            var push = _radius - distance;
            var correction = normal * push;
            p += correction;
            if (friction > 0)
            {
                var relative = p - _positions[i] - collider.VelocityAt(p) * _dt;
                var slip = (relative - normal * Vector3.Dot(relative, normal)) * friction;
                // Coulomb: friction grows with how hard the particle presses on the solid, so liquid that only touches a
                // solid still flows along it, into the gap under a box lying on the floor.
                var length = slip.Length();
                if (length > push) slip *= push / length;
                p -= slip;
                correction -= slip;
            }
            if (collider.Body is null) continue;
            var impulse = correction * (-_mass / _dt);
            slots[2 * c] += impulse;
            slots[2 * c + 1] += Vector3.Cross(p - _centers[c], impulse);
        }
        return p;
    }

    private void ComputeVorticity(int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            var p = _predicted[i];
            var v = _velocities[i];
            var omega = Vector3.Zero;
            var baseIndex = i * MaxNeighbours;
            for (var n = 0; n < _neighbourCount[i]; n++)
            {
                var j = _neighbours[baseIndex + n];
                var offset = p - _predicted[j];
                omega += Vector3.Cross(_velocities[j] - v, -Spiky(offset, offset.Length()));
            }
            _vorticity[i] = omega * _volume;
        }
    }

    private void ConfineVorticity(int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            var p = _predicted[i];
            var eta = Vector3.Zero;
            var baseIndex = i * MaxNeighbours;
            for (var n = 0; n < _neighbourCount[i]; n++)
            {
                var j = _neighbours[baseIndex + n];
                var offset = p - _predicted[j];
                eta += Spiky(offset, offset.Length()) * _vorticity[j].Length();
            }
            var length = eta.Length();
            var force = length > 1e-9f ? Vector3.Cross(eta / length, _vorticity[i]) * _vorticityStrength : Vector3.Zero;
            _scratch[i] = _velocities[i] + force * _dt;
        }
    }

    private void ApplyViscosity(int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            var p = _predicted[i];
            var v = _velocities[i];
            var sum = Vector3.Zero;
            var baseIndex = i * MaxNeighbours;
            for (var n = 0; n < _neighbourCount[i]; n++)
            {
                var j = _neighbours[baseIndex + n];
                sum += (_velocities[j] - v) * Poly6(Vector3.DistanceSquared(p, _predicted[j]));
            }
            _scratch[i] = v + sum * (_viscosity * _volume);
        }
    }

    private Action<int> Chunked(Action<int, int> pass) => chunk =>
    {
        var start = chunk * ChunkSize;
        pass(start, Math.Min(start + ChunkSize, Count));
    };

    private void Run(Action<int> chunkPass)
    {
        var chunks = (Count + ChunkSize - 1) / ChunkSize;
#if VULTURED_BROWSER
        for (var chunk = 0; chunk < chunks; chunk++) chunkPass(chunk);
#else
        if (chunks == 1) chunkPass(0);
        else Parallel.For(0, chunks, chunkPass);
#endif
    }
}

/// <summary>What a step of <see cref="FluidSolver"/> reads from the component and scene settings.</summary>
internal readonly record struct FluidStepParameters(
    float Radius, Vector3 Gravity, int Iterations, float Viscosity, float SurfaceTension, float Vorticity, uint CollisionLayers,
    float Friction, float Buoyancy);
