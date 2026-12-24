using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

/// <summary>The native PhysX library is missing or could not be loaded.</summary>
public sealed class PhysicsUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Settings fixed when a <see cref="PhysicsWorld"/> is created.</summary>
public sealed record PhysicsWorldOptions
{
    public Vector3 Gravity { get; init; } = new(0, -9.81f, 0);

    /// <summary>Length of one simulation step in seconds.</summary>
    public float FixedDeltaTime { get; init; } = 1f / 60f;

    /// <summary>Steps allowed per <see cref="PhysicsWorld.Advance"/> call; longer frames lose the excess time.</summary>
    public int MaxStepsPerFrame { get; init; } = 8;

    /// <summary>Extra threads for the solver. Small scenes gain nothing from more than a couple.</summary>
    public int WorkerThreads { get; init; } = 2;
}

/// <summary>
/// Rigid-body simulation on NVIDIA PhysX 5 through the MagicPhysX binding. Units are meters, kilograms and
/// seconds in a right-handed, Y-up world, the same as the scene. Call <see cref="Advance"/> once per frame with
/// the frame time; it runs as many fixed steps as fit. The world owns every native object it hands out
/// and releases them all in <see cref="Dispose"/>. Not thread-safe.
/// </summary>
public sealed unsafe partial class PhysicsWorld : IDisposable
{
    // Scene queries with this mask skip the controller manager's implicit kinematic actors.
    private const uint BodyQueryMask = 1;
    internal static readonly string NativePath = Path.Combine(AppContext.BaseDirectory, "runtimes",
        RuntimeInformation.RuntimeIdentifier, "native",
        OperatingSystem.IsWindows() ? "libmagicphysx.dll" : OperatingSystem.IsMacOS() ? "libmagicphysx.dylib" : "libmagicphysx.so");
    private static readonly object RuntimeGate = new();
    private static PxFoundation* s_foundation;
    private static PxPhysics* s_physics;
    private static int s_runtimeUsers;

    private readonly FixedTimestep _timestep;
    private readonly List<PhysicsBody> _bodies = [];
    private readonly List<PhysicsBody> _dynamicBodies = [];
    private readonly Dictionary<nint, PhysicsBody> _byActor = [];
    private readonly List<PhysicsMaterial> _materials = [];
    private readonly List<CharacterController> _characters = [];
    private readonly List<PhysicsJoint> _joints = [];
    private readonly Dictionary<nint, PhysicsCollider> _colliders = [];
    /// <summary>How many colliders are one-way platforms. Characters only filter what they touch while there are some.</summary>
    internal int OneWayColliders { get; set; }
    private readonly List<TriggerEvent> _pendingTriggers = [];
    private PxSimulationEventCallback* _eventCallback;
    private GCHandle _self;
    private PxControllerManager* _controllerManager;
    private PxDefaultCpuDispatcher* _dispatcher;
    private PxScene* _scene;
    private bool _holdsRuntime;
    private bool _disposed;

    /// <summary>Native objects this process has created and not yet released; zero when every world is disposed.</summary>
    internal static int LiveNativeObjects;

    /// <summary>Materials this world holds, its <see cref="DefaultMaterial"/> included.</summary>
    internal int MaterialCount => _materials.Count;

    public PhysicsWorld(PhysicsWorldOptions? options = null)
    {
        options ??= new PhysicsWorldOptions();
        _timestep = new FixedTimestep(options.FixedDeltaTime, options.MaxStepsPerFrame);
        try
        {
            AcquireRuntime();
            _holdsRuntime = true;

            _dispatcher = phys_PxDefaultCpuDispatcherCreate((uint)Math.Max(0, options.WorkerThreads), null,
                PxDefaultCpuDispatcherWaitForWorkMode.WaitForWork, 0);
            Interlocked.Increment(ref LiveNativeObjects);

            var sceneDesc = PxSceneDesc_new(PxPhysics_getTolerancesScale(s_physics));
            sceneDesc.gravity = options.Gravity;
            sceneDesc.cpuDispatcher = (PxCpuDispatcher*)_dispatcher;
            enable_custom_filter_shader(&sceneDesc, &ContactFilter, 1);
            sceneDesc.solverType = PxSolverType.Tgs;
            // Same inputs give the same poses whatever the thread timing, so render tests can compare frames.
            sceneDesc.flags |= PxSceneFlags.EnableEnhancedDeterminism;
            // Fixed at creation; the sweeps cost nothing until a body asks for them (PhysicsBody.CollisionDetection).
            sceneDesc.flags |= PxSceneFlags.EnableCcd;
            _scene = PxPhysics_createScene_mut(s_physics, &sceneDesc);
            if (_scene is null) throw new InvalidOperationException("PhysX could not create the scene.");
            Interlocked.Increment(ref LiveNativeObjects);

            _self = GCHandle.Alloc(this);
            var callbacks = new SimulationEventCallbackInfo
            {
                trigger_callback = &OnTriggerNative,
                trigger_user_data = (void*)GCHandle.ToIntPtr(_self),
                collision_callback = &OnContactNative,
                collision_user_data = (void*)GCHandle.ToIntPtr(_self),
            };
            _eventCallback = create_simulation_event_callbacks(&callbacks);
            PxScene_setSimulationEventCallback_mut(_scene, _eventCallback);
            Interlocked.Increment(ref LiveNativeObjects);

            DefaultMaterial = CreateMaterial();
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            ReleaseAll();
            throw new PhysicsUnavailableException(UnavailableMessage($"it failed to load ({e.GetType().Name})"), e);
        }
        catch
        {
            ReleaseAll();
            throw;
        }
    }

    /// <summary>Whether the PhysX library for the current runtime is present.</summary>
    public static bool IsNativeAvailable => File.Exists(NativePath);

    public PhysicsMaterial DefaultMaterial { get; } = null!;

    /// <summary>The mesh a node draws, for the mesh shapes of its components.</summary>
    internal Func<Node, MeshData?> Geometry { get; set; } = static node => node.MeshRenderer?.Mesh?.Source;

    /// <summary>Splits a mesh into hulls, or finds the ones the project has.</summary>
    internal Func<MeshData, ConvexDecompositionSettings?, IReadOnlyList<MeshData>> Decompose { get; init; } = ConvexDecomposition.Cached;

    /// <summary>Length of one simulation step in seconds.</summary>
    public float FixedDeltaTime => _timestep.StepSeconds;

    /// <summary>How far time has progressed into the next step (0 to 1); pass to <see cref="PhysicsBody.GetInterpolatedPose"/>.</summary>
    public float Alpha => _timestep.Alpha;

    /// <summary>Total fixed steps simulated so far.</summary>
    public long StepCount { get; private set; }

    public IReadOnlyList<PhysicsBody> Bodies => _bodies;

    public IReadOnlyList<PhysicsJoint> Joints => _joints;

    /// <summary>Something moving began overlapping a trigger collider. Raised from <see cref="Advance"/>, after the step.</summary>
    public event Action<TriggerEvent>? TriggerEntered;

    /// <summary>Something moving stopped overlapping a trigger collider. Raised from <see cref="Advance"/>, after the step.</summary>
    public event Action<TriggerEvent>? TriggerExited;

    /// <summary>A joint exceeded its break limit during <see cref="Advance"/>. Also raised on the joint itself.</summary>
    public event Action<PhysicsJoint>? JointBroken;

    internal PxPhysics* Physics => s_physics;
    /// <summary>
    /// Raised after every fixed step with its length in seconds, once the body poses are updated. Code that must
    /// stay in lockstep with the rigid bodies, such as <see cref="Soft.SoftWorld"/>, steps here.
    /// </summary>
    public event Action<float>? Stepped;

    /// <summary>Raised before every fixed step, while kinematic targets and drives can still be set.</summary>
    public event Action<float>? Stepping;

    internal PxScene* Scene => _scene;


    public Vector3 Gravity
    {
        get { ThrowIfDisposed(); return PxScene_getGravity(_scene); }
        set { ThrowIfDisposed(); PxVec3 g = value; PxScene_setGravity_mut(_scene, &g); }
    }

    public PhysicsMaterial CreateMaterial(float staticFriction = 0.6f, float dynamicFriction = 0.5f, float restitution = 0.1f)
    {
        ThrowIfDisposed();
        var native = PxPhysics_createMaterial_mut(s_physics, staticFriction, dynamicFriction, restitution);
        if (native is null) throw new InvalidOperationException("PhysX could not create the material.");
        Interlocked.Increment(ref LiveNativeObjects);
        var material = new PhysicsMaterial(this, native, staticFriction, dynamicFriction, restitution);
        _materials.Add(material);
        return material;
    }

    public PhysicsBody CreateStatic(ColliderShape shape, Vector3 position, Quaternion? rotation = null, PhysicsMaterial? material = null)
    {
        ThrowIfDisposed();
        var pose = MakePose(position, rotation);
        var actor = (PxRigidActor*)PxPhysics_createRigidStatic_mut(s_physics, &pose);
        return Register(actor, isDynamic: false, body => body.AddCollider(shape, material: material));
    }

    /// <summary>
    /// A body without a shape, to build from several with <see cref="PhysicsBody.AddCollider(ColliderShape, Vector3, Quaternion?, PhysicsMaterial?, bool)"/>.
    /// The mass of a dynamic one follows from them, at 500 kg/m³ unless <see cref="PhysicsBody.Density"/> or <see cref="PhysicsBody.Mass"/> says otherwise.
    /// </summary>
    public PhysicsBody CreateCompound(Vector3 position, Quaternion? rotation = null, bool dynamic = true)
    {
        ThrowIfDisposed();
        var pose = MakePose(position, rotation);
        var actor = dynamic ? (PxRigidActor*)PxPhysics_createRigidDynamic_mut(s_physics, &pose) : (PxRigidActor*)PxPhysics_createRigidStatic_mut(s_physics, &pose);
        return Register(actor, dynamic, static _ => { });
    }

    /// <summary>Static collider that follows <paramref name="mesh"/>'s triangles exactly (see <see cref="ColliderShape.TriangleMesh"/>).</summary>
    public PhysicsBody CreateStaticMesh(MeshData mesh, Vector3 position = default, Quaternion? rotation = null,
        PhysicsMaterial? material = null) =>
        CreateStatic(new ColliderShape.TriangleMesh(mesh), position, rotation, material);

    /// <param name="density">Kilograms per cubic meter; the mass follows from the shape's volume.</param>
    public PhysicsBody CreateDynamic(ColliderShape shape, Vector3 position, Quaternion? rotation = null,
        PhysicsMaterial? material = null, float density = 500f) =>
        CreateRigidDynamic(shape, position, rotation, material, density, isKinematic: false);

    /// <summary>Creates a platform or other body driven by <see cref="PhysicsBody.SetKinematicTarget"/>.</summary>
    public PhysicsBody CreateKinematic(ColliderShape shape, Vector3 position, Quaternion? rotation = null,
        PhysicsMaterial? material = null) =>
        CreateRigidDynamic(shape, position, rotation, material, density: 500f, isKinematic: true);

    private PhysicsBody CreateRigidDynamic(ColliderShape shape, Vector3 position, Quaternion? rotation,
        PhysicsMaterial? material, float density, bool isKinematic)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(density, 0f);
        if (shape is ColliderShape.TriangleMesh)
            throw new ArgumentException("A triangle mesh collider cannot be dynamic; use a convex shape or CreateStatic.", nameof(shape));
        var pose = MakePose(position, rotation);
        var actor = (PxRigidActor*)PxPhysics_createRigidDynamic_mut(s_physics, &pose);
        return Register(actor, isDynamic: true, body =>
        {
            body.SetInitialDensity(density);
            body.AddCollider(shape, material: material);
            if (isKinematic) body.IsKinematic = true;
        });
    }

    /// <summary>
    /// Static terrain from a grid of heights. <paramref name="heights"/> is row-major with X varying fastest
    /// (<c>heights[z * columns + x]</c>); a sample sits at <c>(x * spacing, h * heightScale, z * spacing)</c> from
    /// <paramref name="position"/>. Heights are stored as 16-bit integers, so resolution is about
    /// range / 65535 (0.2 mm for a 10 m range).
    /// </summary>
    public PhysicsBody CreateHeightfield(ReadOnlySpan<float> heights, int columns, int rows, float spacing,
        float heightScale = 1f, Vector3 position = default, PhysicsMaterial? material = null) =>
        CreateHeightfield(heights, columns, rows, spacing, heightScale, position, material, source: null);

    /// <summary>
    /// Static terrain from a <see cref="Heightfield"/>, in the same place, spacing and orientation as the rendered one.
    /// It follows the field: where <see cref="Heightfield.Holes"/> open, bodies fall through and rays and shape casts pass, and
    /// where the ground rises it takes the bodies and characters on it along.
    /// </summary>
    public PhysicsBody CreateHeightfield(Heightfield field, PhysicsMaterial? material = null) =>
        CreateHeightfield(field.Heights, field.Samples, field.Samples, field.CellSize, 1f,
            new Vector3(field.Origin.X, 0, field.Origin.Y), material, field);

    private PhysicsBody CreateHeightfield(ReadOnlySpan<float> heights, int columns, int rows, float spacing,
        float heightScale, Vector3 position, PhysicsMaterial? material, Heightfield? source)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(spacing, 0f);
        if (heights.Length != columns * rows)
            throw new ArgumentException($"Expected {columns * rows} heights for {columns}x{rows}, got {heights.Length}.", nameof(heights));

        var maxHeight = 0f;
        foreach (var h in heights) maxHeight = MathF.Max(maxHeight, MathF.Abs(h * heightScale));
        var quantum = maxHeight > 0 ? maxHeight / short.MaxValue : 1f;
        // PhysX rows run along X and columns along Z, with column fastest in memory.
        var samples = Quantize(heights, columns, rows, heightScale, quantum, source?.Holes, new(0, 0, columns, rows));

        var pose = MakePose(position, null);
        var actor = (PxRigidActor*)PxPhysics_createRigidStatic_mut(s_physics, &pose);
        return Register(actor, isDynamic: false, body =>
        {
            PxHeightField* field;
            fixed (HeightSample* data = samples)
            {
                var desc = Describe(data, columns, rows);
                field = phys_PxCreateHeightField(&desc, PxPhysics_getPhysicsInsertionCallback_mut(s_physics));
            }
            if (field is null) throw new InvalidOperationException("PhysX could not cook the heightfield.");
            var kept = false;
            try
            {
                var geometry = PxHeightFieldGeometry_new(field, default, quantum, spacing, spacing);
                var ground = material ?? DefaultMaterial;
                AttachGeometry(actor, (PxGeometry*)&geometry, ground, PxTransform_new_2(PxIDENTITY.PxIdentity));
                body.BaseMaterial = ground;
                if (source is null) return;
                var follower = _grounds[body] = new Ground(this, source, body, field, quantum);
                follower.Attach();
                kept = true;
            }
            finally { if (!kept) PxHeightField_release_mut(field); }
        });
    }

    /// <summary>
    /// A walking capsule standing with its feet at <paramref name="footPosition"/>. It moves only when
    /// <see cref="CharacterController.Move"/> is called, and collides with every static and dynamic body.
    /// </summary>
    public CharacterController CreateCharacter(CharacterOptions? options = null, Vector3 footPosition = default,
        PhysicsMaterial? material = null)
    {
        ThrowIfDisposed();
        options ??= new CharacterOptions();
        options.Validate();
        if (_controllerManager is null)
        {
            _controllerManager = phys_PxCreateControllerManager(_scene, true);
            if (_controllerManager is null) throw new InvalidOperationException("PhysX could not create the controller manager.");
            Interlocked.Increment(ref LiveNativeObjects);
        }

        var desc = PxCapsuleControllerDesc_new_alloc();
        PxController* native;
        try
        {
            desc->radius = options.Radius;
            desc->height = options.Height - 2 * options.Radius; // PhysX counts the straight part only.
            desc->climbingMode = PxCapsuleClimbingMode.Constrained;
            desc->slopeLimit = MathF.Cos(float.DegreesToRadians(options.SlopeLimitDegrees));
            desc->stepOffset = options.StepOffset;
            desc->nonWalkableMode = options.SlideOnSteepSlopes
                ? PxControllerNonWalkableMode.PreventClimbingAndForceSliding
                : PxControllerNonWalkableMode.PreventClimbing;
            desc->material = (material ?? DefaultMaterial).Native;
            // The descriptor positions the capsule's center; the exact foot position is set right after.
            desc->position = new PxExtendedVec3
            {
                x = footPosition.X, y = footPosition.Y + options.Height / 2 + desc->contactOffset, z = footPosition.Z,
            };
            if (!PxCapsuleControllerDesc_isValid(desc))
                throw new ArgumentException("The character options are not a valid PhysX controller.", nameof(options));
            native = PxControllerManager_createController_mut(_controllerManager, (PxControllerDesc*)desc);
        }
        finally { PxCapsuleControllerDesc_delete(desc); }
        if (native is null) throw new InvalidOperationException("PhysX could not create the character controller.");
        Interlocked.Increment(ref LiveNativeObjects);

        var character = new CharacterController(this, native, options);
        _characters.Add(character);
        character.FootPosition = footPosition;
        return character;
    }

    /// <summary>
    /// Connects two bodies rigidly. Pass <c>null</c> for a side to attach to the world; at least one side
    /// must be a dynamic body. <paramref name="frames"/> come from <see cref="JointFrames.FromWorld"/> or are given per body.
    /// </summary>
    public FixedJoint CreateFixedJoint(PhysicsBody? a, PhysicsBody? b, JointFrames frames) =>
        (FixedJoint)Join(JointKind.Fixed, a, b, frames);

    /// <summary>A hinge about the frames' X axis; add limits and a motor on the result.</summary>
    public RevoluteJoint CreateRevoluteJoint(PhysicsBody? a, PhysicsBody? b, JointFrames frames) =>
        (RevoluteJoint)Join(JointKind.Revolute, a, b, frames);

    /// <summary>A slider along the frames' X axis.</summary>
    public PrismaticJoint CreatePrismaticJoint(PhysicsBody? a, PhysicsBody? b, JointFrames frames) =>
        (PrismaticJoint)Join(JointKind.Prismatic, a, b, frames);

    /// <summary>A ball joint; add a cone limit on the result.</summary>
    public SphericalJoint CreateSphericalJoint(PhysicsBody? a, PhysicsBody? b, JointFrames frames) =>
        (SphericalJoint)Join(JointKind.Spherical, a, b, frames);

    /// <summary>Keeps the anchors within a distance range; starts with no limits, so call <see cref="DistanceJoint.SetRange"/>.</summary>
    public DistanceJoint CreateDistanceJoint(PhysicsBody? a, PhysicsBody? b, JointFrames frames) =>
        (DistanceJoint)Join(JointKind.Distance, a, b, frames);

    /// <summary>A joint with per-axis freedom, every axis locked at first.</summary>
    public D6Joint CreateD6Joint(PhysicsBody? a, PhysicsBody? b, JointFrames frames) =>
        (D6Joint)Join(JointKind.D6, a, b, frames);

    /// <summary>Frees the joint. The bodies stay.</summary>
    public void Destroy(PhysicsJoint joint)
    {
        ThrowIfDisposed();
        if (joint.IsDestroyed) return;
        _joints.Remove(joint);
        ReleaseJoint(joint);
    }

    private const int JointSolverIterations = 16;

    private enum JointKind { Fixed, Revolute, Prismatic, Spherical, Distance, D6 }

    private PhysicsJoint Join(JointKind kind, PhysicsBody? a, PhysicsBody? b, JointFrames frames)
    {
        ThrowIfDisposed();
        if (a is null && b is null) throw new ArgumentException("A joint needs at least one body.");
        if (a is { IsDestroyed: true } || b is { IsDestroyed: true }) throw new ArgumentException("A joint cannot use a destroyed body.");
        if (ReferenceEquals(a, b)) throw new ArgumentException("A joint needs two different bodies.");
        if (a is not { IsDynamic: true } && b is not { IsDynamic: true })
            throw new ArgumentException("At least one side of a joint must be a dynamic body.");
        var fa = PhysicsJoint.ToNative(frames.A);
        var fb = PhysicsJoint.ToNative(frames.B);
        var actorA = a is null ? null : a.Actor;
        var actorB = b is null ? null : b.Actor;
        PxJoint* native = kind switch
        {
            JointKind.Fixed => (PxJoint*)phys_PxFixedJointCreate(s_physics, actorA, &fa, actorB, &fb),
            JointKind.Revolute => (PxJoint*)phys_PxRevoluteJointCreate(s_physics, actorA, &fa, actorB, &fb),
            JointKind.Prismatic => (PxJoint*)phys_PxPrismaticJointCreate(s_physics, actorA, &fa, actorB, &fb),
            JointKind.Spherical => (PxJoint*)phys_PxSphericalJointCreate(s_physics, actorA, &fa, actorB, &fb),
            JointKind.Distance => (PxJoint*)phys_PxDistanceJointCreate(s_physics, actorA, &fa, actorB, &fb),
            _ => (PxJoint*)phys_PxD6JointCreate(s_physics, actorA, &fa, actorB, &fb),
        };
        if (native is null) throw new InvalidOperationException("PhysX could not create the joint.");
        Interlocked.Increment(ref LiveNativeObjects);
        PhysicsJoint joint = kind switch
        {
            JointKind.Fixed => new FixedJoint(this, native, a, b),
            JointKind.Revolute => new RevoluteJoint(this, native, a, b),
            JointKind.Prismatic => new PrismaticJoint(this, native, a, b),
            JointKind.Spherical => new SphericalJoint(this, native, a, b),
            JointKind.Distance => new DistanceJoint(this, native, a, b),
            _ => new D6Joint(this, native, a, b),
        };
        // Limits and motors yield visibly at the default 4 solver passes; jointed bodies get more.
        foreach (var body in new[] { a, b })
            if (body is { IsDynamic: true })
                body.SetSolverIterations(Math.Max(body.SolverPositionIterations, JointSolverIterations), Math.Max(body.SolverVelocityIterations, 4));
        joint.Frames = frames;
        _joints.Add(joint);
        return joint;
    }

    internal void Destroy(CharacterController character)
    {
        ThrowIfDisposed();
        if (character.IsDestroyed) return;
        _characters.Remove(character);
        ReleaseCharacter(character);
    }

    /// <summary>Removes the body from the world and frees it.</summary>
    public void Destroy(PhysicsBody body)
    {
        ThrowIfDisposed();
        if (body.IsDestroyed) return;
        foreach (var joint in _joints.Where(j => j.BodyA == body || j.BodyB == body).ToArray()) Destroy(joint);
        _bodies.Remove(body);
        if (body.IsDynamic) _dynamicBodies.Remove(body);
        var owned = body.Colliders.Select(collider => collider.OwnedMaterial).ToArray();
        ReleaseActor(body);
        ReleaseGround(body);
        if (body.OwnedMaterial is { } material) Destroy(material);
        foreach (var extra in body.ExtraMaterials) Destroy(extra);
        foreach (var own in owned)
            if (own is { IsReleased: false }) Destroy(own);
    }

    internal void Destroy(PhysicsMaterial material)
    {
        // PhysX counts references, so a shape of another body that a script gave this material keeps it alive.
        _materials.Remove(material);
        PxRefCounted_release_mut((PxRefCounted*)material.Native);
        Interlocked.Decrement(ref LiveNativeObjects);
        material.MarkReleased();
    }

    /// <summary>
    /// Feeds a frame's elapsed time to the simulation and runs the fixed steps it covers.
    /// Returns how many steps ran, possibly zero.
    /// </summary>
    public int Advance(float frameSeconds)
    {
        ThrowIfDisposed();
        var steps = _timestep.Advance(frameSeconds);
        for (var i = 0; i < steps; i++) Step();
        return steps;
    }

    /// <summary>Casts a ray and returns the closest hit within <paramref name="maxDistance"/> meters.</summary>
    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out RaycastHit hit)
    {
        ThrowIfDisposed();
        hit = default;
        if (direction.LengthSquared() < 1e-12f) return false;
        PxVec3 from = origin;
        PxVec3 unit = Vector3.Normalize(direction);
        var raw = default(PxRaycastHit);
        var filter = BodyQuery(PxQueryFlags.Static | PxQueryFlags.Dynamic);
        if (!PxSceneQueryExt_raycastSingle(_scene, &from, &unit, maxDistance, PxHitFlags.Default, &raw, &filter, null, null))
            return false;
        if (!_byActor.TryGetValue((nint)raw.actor, out var body)) return false;
        hit = MakeRayHit(body, raw);
        return true;
    }

    internal PhysicsBody? GetBody(PxRigidActor* actor) => _byActor.GetValueOrDefault((nint)actor);

    internal float CameraClearance(Vector3 origin, Vector3 direction, float distance, float radius, PhysicsBody? ignoredBody) =>
        SweepSphere(origin, direction, distance, radius, ignoredBody is null ? null : ignoredBody.Actor,
            bodiesOnly: true, out var hit) ? hit.distance : distance;

    internal bool SweepSphere(Vector3 origin, Vector3 unitDirection, float distance, float radius,
        PxRigidActor* ignoredActor, bool bodiesOnly, out PxSweepHit hit, OneWayFilter? oneWay = null)
    {
        ThrowIfDisposed();
        var flags = PxQueryFlags.Static | PxQueryFlags.Dynamic;
        if (ignoredActor is not null || oneWay is not null) flags |= PxQueryFlags.Prefilter;
        var filter = bodiesOnly ? BodyQuery(flags) : PxQueryFilterData_new_2(flags);
        var callback = ignoredActor is null || oneWay is not null ? null : create_raycast_filter_callback(ignoredActor);
        try
        {
            var geometry = PxSphereGeometry_new(radius);
            var pose = MakePose(origin, null);
            PxVec3 direction = unitDirection;
            PxSweepHit raw = default;
            var found = PxSceneQueryExt_sweepSingle(_scene, (PxGeometry*)&geometry, &pose, &direction,
                distance, PxHitFlags.Default, &raw, &filter, oneWay is null ? callback : oneWay.Native, null, 0);
            hit = raw;
            return found;
        }
        finally
        {
            if (callback is not null) PxQueryFilterCallback_delete(callback);
        }
    }

    internal void PushCharacterContacts(Vector3 center, float radius, float halfHeight, Vector3 velocity,
        float impulseLimit, float massLimit)
    {
        var geometry = PxCapsuleGeometry_new(radius, halfHeight);
        var pose = MakePose(center, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2));
        var filter = BodyQuery(PxQueryFlags.Dynamic);
        _pushes.Clear();
        foreach (var hit in OverlapEverything((PxGeometry*)&geometry, &pose, &filter))
        {
            if (GetBody(hit.actor) is not { IsKinematic: false } body || body.Mass >= massLimit) continue;
            var shapePose = PxShapeExt_getGlobalPose(hit.shape, hit.actor);
            PxVec3 normal;
            float depth;
            if (!PxGeometryQuery_computePenetration(&normal, &depth, (PxGeometry*)&geometry, &pose,
                    PxShape_getGeometry(hit.shape), &shapePose, default) || MathF.Abs(normal.y) > 0.6f)
                continue;

            // A body of several shapes is pushed once, where the character is deepest.
            var direction = Vector3.Normalize(new Vector3(-normal.x, 0, -normal.z));
            var known = _pushes.FindIndex(push => push.Body == body);
            if (known < 0) _pushes.Add((body, direction, depth));
            else if (depth > _pushes[known].Depth) _pushes[known] = (body, direction, depth);
        }

        foreach (var (body, direction, _) in _pushes)
        {
            if (Vector3.Dot(velocity, direction) <= 0) continue;
            var closingSpeed = Vector3.Dot(velocity - body.LinearVelocity, direction);
            if (closingSpeed > 0)
                body.ApplyImpulse(direction * MathF.Min(impulseLimit, closingSpeed * body.Mass));
        }
    }

    private readonly List<(PhysicsBody Body, Vector3 Direction, float Depth)> _pushes = [];

    private static PxQueryFilterData BodyQuery(PxQueryFlags flags)
    {
        var data = new PxFilterData { word0 = BodyQueryMask };
        return PxQueryFilterData_new_1(&data, flags);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stepping = null;
        Stepped = null;
        ContactImpulse = null;
        SurfaceContacts = null;
        _listener = null;
        ReleaseAll();
    }

    private void Step()
    {
        Stepping?.Invoke(_timestep.StepSeconds);
        var gravity = Gravity;
        foreach (var body in _dynamicBodies) body.ApplyScaledGravity(gravity);
        PrepareSurfaces();
        PxScene_simulate_mut(_scene, _timestep.StepSeconds, null, null, 0, true);
        uint error = 0;
        PxScene_fetchResults_mut(_scene, true, &error);
        StepCount++;
        foreach (var body in _dynamicBodies) body.CaptureStep();
        Stepped?.Invoke(_timestep.StepSeconds);
        ReportBrokenJoints();
        DispatchTriggers();
        DispatchContactImpulses();
        DispatchTouches();
    }

    private void ReportBrokenJoints()
    {
        foreach (var joint in _joints.ToArray())
        {
            if (joint.BreakReported || !joint.IsBroken) continue;
            joint.BreakReported = true;
            joint.RaiseBroken();
            JointBroken?.Invoke(joint);
        }
    }

    private void DispatchTriggers()
    {
        if (_pendingTriggers.Count == 0) return;
        var events = _pendingTriggers.ToArray();
        _pendingTriggers.Clear();
        foreach (var e in events)
        {
            // Skip pairs whose colliders were destroyed after the step produced them.
            if (e.Trigger.IsDestroyed || e.Other.IsDestroyed) continue;
            (e.Entered ? TriggerEntered : TriggerExited)?.Invoke(e);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnTriggerNative(void* userData, PxTriggerPair* pairs, uint count)
    {
        if (GCHandle.FromIntPtr((nint)userData).Target is not PhysicsWorld world) return;
        for (var i = 0; i < count; i++)
        {
            var pair = pairs[i];
            world.TrackTrigger(in pair);
            // A shape deleted this step is gone from our map as well; nothing useful to report.
            if ((pair.flags & (PxTriggerPairFlags.RemovedShapeTrigger | PxTriggerPairFlags.RemovedShapeOther)) != 0) continue;
            if (!world._colliders.TryGetValue((nint)pair.triggerShape, out var trigger) ||
                !world._colliders.TryGetValue((nint)pair.otherShape, out var other)) continue;
            var entered = (pair.status & PxPairFlag.NotifyTouchFound) != 0;
            if (!entered && (pair.status & PxPairFlag.NotifyTouchLost) == 0) continue;
            if (world.IsFirstOrLast(trigger, other, entered)) world._pendingTriggers.Add(new TriggerEvent(trigger, other, entered));
        }
    }

    internal void Register(PhysicsCollider collider)
    {
        foreach (var native in collider.Natives) _colliders[native] = collider;
    }

    internal void Unregister(PhysicsCollider collider)
    {
        RemoveNatives(collider);
        Forget(collider);
        ForgetPieces(collider);
    }

    private void RemoveNatives(PhysicsCollider collider)
    {
        foreach (var native in collider.Natives) _colliders.Remove(native);
    }

    private PhysicsBody Register(PxRigidActor* actor, bool isDynamic, Action<PhysicsBody> attach)
    {
        if (actor is null) throw new InvalidOperationException("PhysX could not create the actor.");
        Interlocked.Increment(ref LiveNativeObjects);
        var body = new PhysicsBody(this, actor, isDynamic);
        try
        {
            attach(body);
            PxScene_addActor_mut(_scene, (PxActor*)actor, null);
        }
        catch
        {
            foreach (var collider in body.Colliders) RemoveNatives(collider);
            PxActor_release_mut((PxActor*)actor);
            Interlocked.Decrement(ref LiveNativeObjects);
            throw;
        }
        _bodies.Add(body);
        BodyVersion++;
        if (isDynamic) _dynamicBodies.Add(body);
        _byActor[(nint)actor] = body;
        return body;
    }

    private void AttachGeometry(PxRigidActor* actor, PxGeometry* geometry, PhysicsMaterial material, PxTransform local)
    {
        var flags = PxShapeFlags.SimulationShape | PxShapeFlags.SceneQueryShape;
        var native = PxPhysics_createShape_mut(s_physics, geometry, material.Native, true, flags);
        if (native is null) throw new InvalidOperationException("PhysX could not create the shape.");
        var queryData = new PxFilterData { word0 = BodyQueryMask };
        PxShape_setQueryFilterData_mut(native, &queryData);
        WriteSimulationLayer(native, 0);
        PhysicsCollider.WriteFilterBit(native, BeltBit, HasBelts);
        PhysicsCollider.WriteFilterBit(native, SurfaceReportBit, material.Surface is not null);
        PxShape_setLocalPose_mut(native, &local);
        PxRigidActor_attachShape_mut(actor, native);
        // The actor keeps its own reference; dropping ours lets the shape die with the actor.
        PxShape_release_mut(native);
    }

    internal PxTriangleMesh* CookTriangleMesh(MeshData data)
    {
        if (data.Indices.Count < 3) throw new ArgumentException("A triangle mesh collider needs at least one triangle.", nameof(data));
        var points = new Vector3[data.Vertices.Count];
        for (var i = 0; i < points.Length; i++) points[i] = data.Vertices[i].Position;
        var triangles = new uint[data.Indices.Count / 3 * 3];
        for (var i = 0; i < triangles.Length; i++) triangles[i] = data.Indices[i];

        PxTriangleMesh* mesh;
        fixed (Vector3* p = points)
        fixed (uint* t = triangles)
        {
            var desc = PxTriangleMeshDesc_new();
            desc.points.count = (uint)points.Length;
            desc.points.stride = (uint)sizeof(Vector3);
            desc.points.data = p;
            desc.triangles.count = (uint)(triangles.Length / 3);
            desc.triangles.stride = 3 * sizeof(uint);
            desc.triangles.data = t;
            var cooking = PxCookingParams_new(PxPhysics_getTolerancesScale(s_physics));
            var result = default(PxTriangleMeshCookingResult);
            mesh = phys_PxCreateTriangleMesh(&cooking, &desc, PxPhysics_getPhysicsInsertionCallback_mut(s_physics), &result);
        }
        if (mesh is null) throw new InvalidOperationException("PhysX could not cook the triangle mesh.");
        return mesh;
    }

    internal PxConvexMesh* CookConvex(MeshData data)
    {
        var points = data.Vertices.Select(v => v.Position).Distinct().ToArray();
        if (points.Length < 4) throw new ArgumentException("A convex collider needs at least four distinct vertices.", nameof(data));
        PxConvexMesh* mesh;
        fixed (Vector3* p = points)
        {
            var desc = PxConvexMeshDesc_new();
            desc.points.count = (uint)points.Length;
            desc.points.stride = (uint)sizeof(Vector3);
            desc.points.data = p;
            desc.flags = PxConvexFlags.ComputeConvex;
            var cooking = PxCookingParams_new(PxPhysics_getTolerancesScale(s_physics));
            var result = default(PxConvexMeshCookingResult);
            mesh = phys_PxCreateConvexMesh(&cooking, &desc, PxPhysics_getPhysicsInsertionCallback_mut(s_physics), &result);
        }
        if (mesh is null) throw new InvalidOperationException("PhysX could not cook the convex mesh.");
        return mesh;
    }

    private void ReleaseCharacter(CharacterController character)
    {
        EndTouches(character);
        PxController_release_mut(character.Native);
        Interlocked.Decrement(ref LiveNativeObjects);
        character.MarkDestroyed();
    }

    private void ReleaseJoint(PhysicsJoint joint)
    {
        PxJoint_release_mut(joint.Native);
        Interlocked.Decrement(ref LiveNativeObjects);
        joint.MarkDestroyed();
    }

    private void ReleaseActor(PhysicsBody body)
    {
        EndTouches(body);
        var actor = body.Actor;
        foreach (var collider in body.Colliders)
        {
            RemoveNatives(collider);
            ForgetPieces(collider);
        }
        _byActor.Remove((nint)actor);
        PxScene_removeActor_mut(_scene, (PxActor*)actor, true);
        PxActor_release_mut((PxActor*)actor);
        Interlocked.Decrement(ref LiveNativeObjects);
        body.MarkDestroyed();
    }

    // Order matters: joints, characters, controller manager, actors, scene, materials, dispatcher, then physics and foundation once no world needs them.
    private void ReleaseAll()
    {
        foreach (var joint in _joints) ReleaseJoint(joint);
        _joints.Clear();
        foreach (var character in _characters) ReleaseCharacter(character);
        _characters.Clear();
        if (_controllerManager is not null)
        {
            PxControllerManager_release_mut(_controllerManager);
            _controllerManager = null;
            Interlocked.Decrement(ref LiveNativeObjects);
        }
        foreach (var body in _bodies) ReleaseActor(body);
        _bodies.Clear();
        _dynamicBodies.Clear();
        foreach (var ground in _grounds.Values) ground.Release();
        _grounds.Clear();
        if (_scene is not null)
        {
            PxScene_release_mut(_scene);
            _scene = null;
            Interlocked.Decrement(ref LiveNativeObjects);
        }
        ReleaseBelts();
        if (_eventCallback is not null)
        {
            destroy_simulation_event_callbacks(_eventCallback);
            _eventCallback = null;
            Interlocked.Decrement(ref LiveNativeObjects);
        }
        if (_self.IsAllocated) _self.Free();
        foreach (var material in _materials)
        {
            PxRefCounted_release_mut((PxRefCounted*)material.Native);
            Interlocked.Decrement(ref LiveNativeObjects);
        }
        _materials.Clear();
        if (_dispatcher is not null)
        {
            PxDefaultCpuDispatcher_release_mut(_dispatcher);
            _dispatcher = null;
            Interlocked.Decrement(ref LiveNativeObjects);
        }
        if (_holdsRuntime)
        {
            _holdsRuntime = false;
            ReleaseRuntime();
        }
    }

    // PhysX allows one foundation and one physics per process, so worlds share them and the last one out frees them.
    private static void AcquireRuntime()
    {
        if (!IsNativeAvailable) throw new PhysicsUnavailableException(UnavailableMessage("it was not found"));
        lock (RuntimeGate)
        {
            if (s_runtimeUsers == 0)
            {
                s_foundation = physx_create_foundation();
                Interlocked.Increment(ref LiveNativeObjects);
                try
                {
                    s_physics = physx_create_physics(s_foundation);
                    if (s_physics is null) throw new InvalidOperationException("PhysX could not create the physics object.");
                    Interlocked.Increment(ref LiveNativeObjects);
                }
                catch
                {
                    PxFoundation_release_mut(s_foundation);
                    s_foundation = null;
                    Interlocked.Decrement(ref LiveNativeObjects);
                    throw;
                }
            }
            s_runtimeUsers++;
        }
    }

    private static void ReleaseRuntime()
    {
        lock (RuntimeGate)
        {
            if (--s_runtimeUsers > 0) return;
            PxPhysics_release_mut(s_physics);
            s_physics = null;
            PxFoundation_release_mut(s_foundation);
            s_foundation = null;
            Interlocked.Add(ref LiveNativeObjects, -2);
        }
    }

    private static string UnavailableMessage(string problem) =>
        $"The PhysX native library ({NativePath}) is unusable: {problem}. " +
        (OperatingSystem.IsWindows() ? "Build it with tools/build-physx.ps1." : "Build it with tools/build-native-unix.sh physx.");

    internal static PxTransform MakePose(Vector3 position, Quaternion? rotation)
    {
        var q = Quaternion.Normalize(rotation ?? Quaternion.Identity);
        return PxTransform_new_5((PxVec3*)&position, (PxQuat*)&q);
    }

    internal bool IsDisposed => _disposed;

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    [StructLayout(LayoutKind.Sequential)]
    private struct HeightSample
    {
        public short Height;
        public byte Material0;
        public byte Material1;
    }
}
