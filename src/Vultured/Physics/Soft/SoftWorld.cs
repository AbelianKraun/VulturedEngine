using System.Numerics;

namespace Vultured.Physics.Soft;

/// <summary>Settings of a <see cref="SoftWorld"/>.</summary>
public sealed record SoftWorldOptions
{
    /// <summary>Solver substeps per step. Stiffness grows with their square; cost grows linearly.</summary>
    public int Substeps { get; init; } = 10;

    /// <summary>Step length when the world steps on its own (<see cref="SoftWorld.Advance"/>); a linked world uses the physics world's.</summary>
    public float FixedDeltaTime { get; init; } = 1f / 60f;

    public Vector3 Gravity { get; init; } = new(0, -9.81f, 0);

    /// <summary>Height of an infinite ground plane facing +Y, or null for none. Independent of PhysX.</summary>
    public float? GroundHeight { get; init; }
}

/// <summary>
/// Cloth and soft bodies on the CPU with extended position-based dynamics (XPBD; Macklin, Müller and Chentanez
/// 2016) in its small-steps form (Macklin et al. 2019): every step is split into substeps of one constraint
/// iteration each. Particles collide with the shapes of a linked <see cref="PhysicsWorld"/>, static and dynamic,
/// and push dynamic bodies back; an optional ground plane works without PhysX.
/// <para>
/// Linked to a physics world, it steps right after each PhysX step (<see cref="PhysicsWorld.Stepped"/>), so
/// pins and contacts see the bodies' fresh poses and the reaction impulses land before the next PhysX step.
/// Without one, call <see cref="Advance"/> every frame or <see cref="Step"/> per fixed step. Not thread-safe.
/// </para>
/// </summary>
public sealed class SoftWorld : IDisposable
{
    private readonly List<SoftObject> _objects = [];
    private readonly SoftColliders _colliders = new();
    private readonly PhysicsWorld? _physics;
    private readonly FixedTimestep? _timestep;
    private int _substeps;
    private bool _disposed;

    public SoftWorld(PhysicsWorld? physics = null, SoftWorldOptions? options = null)
    {
        options ??= new SoftWorldOptions();
        Substeps = options.Substeps;
        Gravity = options.Gravity;
        GroundHeight = options.GroundHeight;
        _physics = physics;
        if (physics is null)
        {
            if (!float.IsFinite(options.FixedDeltaTime)) throw new ArgumentOutOfRangeException(nameof(options.FixedDeltaTime));
            _timestep = new FixedTimestep(options.FixedDeltaTime);
        }
        else
        {
            physics.Stepped += SimulateStep;
        }
    }

    public IReadOnlyList<SoftObject> Objects => _objects;

    /// <inheritdoc cref="SoftWorldOptions.Substeps"/>
    public int Substeps
    {
        get => _substeps;
        set => _substeps = value >= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value), "At least one substep.");
    }

    public Vector3 Gravity { get; set; }

    /// <summary>
    /// Velocity in metres per second of air that reaches every cloth of this world, on top of <see cref="Air"/>; cloth feels
    /// it as drag and lift.
    /// </summary>
    public Vector3 Wind { get; set; }

    /// <summary>The wind each cloth samples along its surface. <c>App.SoftPhysics</c> has the scene's; null is still air.</summary>
    public IWind? Air { get; set; }

    /// <summary>Kilograms per cubic metre; 1.2 is air at sea level.</summary>
    public float AirDensity { get; set; } = 1.2f;

    /// <inheritdoc cref="SoftWorldOptions.GroundHeight"/>
    public float? GroundHeight { get; set; }

    /// <summary>How far time has progressed into the next step (0 to 1); pass to <see cref="SoftObject.WriteVertices"/>.</summary>
    public float Alpha => _physics?.Alpha ?? _timestep!.Alpha;

    public long StepCount { get; private set; }

    public T Add<T>(T body) where T : SoftObject
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(body);
        if (body.World is not null) throw new InvalidOperationException("The object already belongs to a soft world.");
        body.World = this;
        _objects.Add(body);
        return body;
    }

    public void Remove(SoftObject body)
    {
        if (body.World != this) return;
        _objects.Remove(body);
        body.World = null;
    }

    /// <summary>Feeds a frame's time to an unlinked world and runs the fixed steps it covers.</summary>
    public int Advance(float frameSeconds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_timestep is null) throw new InvalidOperationException("This world steps with its PhysicsWorld; call PhysicsWorld.Advance instead.");
        var steps = _timestep.Advance(frameSeconds);
        for (var i = 0; i < steps; i++) SimulateStep(_timestep.StepSeconds);
        return steps;
    }

    /// <summary>
    /// One step of <paramref name="dt"/> seconds for an unlinked world.
    /// </summary>
    public void Step(float dt)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_physics is not null) throw new InvalidOperationException("This world steps with its PhysicsWorld; call PhysicsWorld.Advance instead.");
        if (!float.IsFinite(dt) || dt <= 0f) throw new ArgumentOutOfRangeException(nameof(dt));
        SimulateStep(dt);
    }

    private void SimulateStep(float dt)
    {
        if (_disposed) return;
        var h = dt / _substeps;
        foreach (var body in _objects)
        {
            body.BeginStep();
            body.SampleAir(Air);
            _colliders.Gather(body, _physics, GroundHeight, dt);
            for (var s = 0; s < _substeps; s++)
            {
                body.ApplyForces(h, this);
                body.Integrate(h, Gravity);
                body.ApplyPins((s + 1f) / _substeps);
                body.SolveConstraints(h);
                body.SolveTethers();
                _colliders.Resolve(body, h);
                body.UpdateVelocities(h);
            }
            _colliders.ApplyReactions();
        }
        StepCount++;
    }

    /// <summary>Unhooks the world from its physics world and releases ownership of its objects.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_physics is not null) _physics.Stepped -= SimulateStep;
        foreach (var body in _objects) body.World = null;
        _objects.Clear();
    }
}
