using System.Numerics;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

/// <summary>
/// A rigid actor in a <see cref="PhysicsWorld"/>, static or dynamic. The pose is the state after the latest
/// fixed step; <see cref="GetInterpolatedPose"/> blends it with the one before for smooth rendering.
/// </summary>
public sealed unsafe partial class PhysicsBody : IFluidBody
{
    private readonly PhysicsWorld _world;
    private readonly List<PhysicsCollider> _colliders = [];
    private int _layer;
    private bool _reportContactImpulses;
    private CollisionDetection _collisionDetection;
    private float _gravityScale = 1;
    private float _density = 500f;
    private float? _fixedMass;
    private Vector3 _previousPosition;
    private Quaternion _previousRotation;
    private Vector3 _position;
    private Quaternion _rotation;

    internal PhysicsBody(PhysicsWorld world, PxRigidActor* actor, bool isDynamic)
    {
        _world = world;
        Actor = actor;
        IsDynamic = isDynamic;
        ReadPose();
        _previousPosition = _position;
        _previousRotation = _rotation;
    }

    internal PxRigidActor* Actor { get; private set; }
    internal PhysicsWorld World => _world;

    /// <summary>True for a dynamic actor, including one currently <see cref="IsKinematic"/>.</summary>
    public bool IsDynamic { get; }
    public bool IsStatic => !IsDynamic;
    public bool IsDestroyed => Actor is null;

    /// <summary>Collision layer 0 to 31 that queries filter on (<see cref="QueryFilter.LayerMask"/>); 0 by default. It does not change what the body collides with.</summary>
    public int Layer
    {
        get { RequireActor(); return _layer; }
        set { _world.SetLayer(this, value); _layer = value; }
    }

    /// <summary>A trigger is found by queries that ask for triggers, but other bodies pass through it.</summary>
    public bool IsTrigger { get => _world.IsTrigger(this); set => _world.SetTrigger(this, value); }

    /// <summary>A material made for this body alone, released with it.</summary>
    internal PhysicsMaterial? OwnedMaterial { get; set; }

    /// <summary>More of them, for a body whose colliders have different surfaces.</summary>
    internal PhysicsMaterial[] ExtraMaterials { get; set; } = [];

    /// <summary>Keeps the shapes up with the nodes they come from; null for a body a script made.</summary>
    internal CompoundBody? Compound { get; set; }

    /// <summary>
    /// What the body is made of: a name of the world's <see cref="PhysicsWorld.Surfaces"/>, or null. Reading gives the
    /// surface of the first collider. Assigning sets it on every collider. A body from a Body component also takes the
    /// friction and bounce of the type; another one takes them with <see cref="PhysicsMaterial.Surface"/>.
    /// </summary>
    public string? Surface
    {
        get => _colliders.Count > 0 ? _colliders[0].SurfaceName : null;
        set
        {
            RequireActor();
            if (OwnedMaterial is { } own) own.Surface = value;
            foreach (var collider in _colliders)
            {
                if (collider.OwnedMaterial is { } material && material == collider.Material) material.Surface = value;
                collider.Surface = collider.Material == OwnedMaterial || collider.Material == collider.OwnedMaterial ? null : value;
            }
        }
    }

    /// <summary>The material of a shape without a collider handle.</summary>
    internal PhysicsMaterial? BaseMaterial { get; set; }

    /// <summary>The surface at a point of a body without collider handles, such as the terrain's painted layers.</summary>
    internal Func<Vector3, string?>? SurfaceAt
    {
        get;
        set
        {
            field = value;
            if (value is not null) _world.ReportSurfaces(this);
        }
    }

    private Vector3 _stepCenter, _stepLinear, _stepAngular;

    /// <summary>Keeps the motion the body has before a step: a contact is reported once the solver has stopped it.</summary>
    /// <summary>The part of an explosion the body takes, below 1 for a limb: the blast is meant for the whole character.</summary>
    internal float BlastShare { get; set; } = 1;

    internal void CaptureMotion() => (_stepCenter, _stepLinear, _stepAngular) = IsSleeping ? (_position, default, default) : (CenterOfMass, LinearVelocity, AngularVelocity);

    /// <summary>The motion before the last step, while the world <see cref="PhysicsWorld.KeepsMotion"/>.</summary>
    internal (Vector3 Linear, Vector3 Angular) MotionBefore => (_stepLinear, _stepAngular);

    /// <summary>How fast a point of the body moved before the last step.</summary>
    internal Vector3 VelocityBefore(Vector3 point) => IsDynamic ? _stepLinear + Vector3.Cross(_stepAngular, point - _stepCenter) : Vector3.Zero;

    /// <summary>
    /// Free slot for the caller, for example the entity or game object this body belongs to. While it holds a
    /// <see cref="Node"/>, as it does for authored bodies, that node's scripts get the body's collision and trigger callbacks.
    /// </summary>
    public object? Tag
    {
        get => _tag;
        set
        {
            _tag = value;
            _world.BodyVersion++;
        }
    }
    private object? _tag;

    /// <summary>
    /// The node whose body this is: the one in <see cref="Tag"/>, or for a part that brings its scripts no callbacks, such
    /// as a limb of a ragdoll, the one assigned.
    /// </summary>
    internal Node? Owner { get => _owner ?? _tag as Node; set => _owner = value; }
    private Node? _owner;

    /// <summary>Reports what this body touches to the scripts of its node and of the other's.</summary>
    internal bool ReportCollisions { get; private set; }

    internal void EnableCollisionReports()
    {
        if (ReportCollisions)
        {
            // A pair at rest reports nothing by itself; filtering it again tells the script attached last.
            _world.ResetFiltering(this);
            return;
        }
        ReportCollisions = true;
        foreach (var shape in _world.ShapesOf(this)) PhysicsCollider.WriteFilterBit(shape, PhysicsWorld.CollisionReportBit, true);
        // Pairs that already touch were filtered without the bit.
        _world.ResetFiltering(this);
    }

    /// <summary>Requests solved contact impulses involving this body from its world.</summary>
    public bool ReportContactImpulses
    {
        get => _reportContactImpulses;
        set
        {
            RequireActor();
            if (value == _reportContactImpulses) return;
            _reportContactImpulses = value;
            foreach (var collider in _colliders) collider.WriteFilterBit(PhysicsWorld.ContactReportBit, value);
        }
    }

    public Vector3 Position => _position;
    public Quaternion Rotation => _rotation;

    public bool IsSleeping => IsDynamic && PxRigidDynamic_isSleeping((PxRigidDynamic*)RequireActor());

    public Vector3 LinearVelocity
    {
        get => PxRigidBody_getLinearVelocity((PxRigidBody*)RequireDynamic());
        set { PxVec3 v = value; PxRigidDynamic_setLinearVelocity_mut(RequireSimulatedBody(), &v, true); }
    }

    public Vector3 AngularVelocity
    {
        get => PxRigidBody_getAngularVelocity((PxRigidBody*)RequireDynamic());
        set { PxVec3 v = value; PxRigidDynamic_setAngularVelocity_mut(RequireSimulatedBody(), &v, true); }
    }

    /// <summary>Rate at which spin decays (per second); raise it so rolling bodies come to rest. PhysX default is 0.05.</summary>
    public float AngularDamping
    {
        get => PxRigidBody_getAngularDamping((PxRigidBody*)RequireDynamic());
        set => PxRigidBody_setAngularDamping_mut((PxRigidBody*)RequireDynamic(), NotNegative(value));
    }

    /// <summary>Rate at which speed decays (per second), like air drag; 0 by default.</summary>
    public float LinearDamping
    {
        get => PxRigidBody_getLinearDamping((PxRigidBody*)RequireDynamic());
        set => PxRigidBody_setLinearDamping_mut((PxRigidBody*)RequireDynamic(), NotNegative(value));
    }

    /// <summary>
    /// How the body finds what it hits between steps. Choose <see cref="CollisionDetection.Continuous"/> for bullets and
    /// thrown props that would pass through a thin wall; only the bodies that ask for it cost more. A kinematic body
    /// keeps the setting but is not swept until it is dynamic again.
    /// </summary>
    public CollisionDetection CollisionDetection
    {
        get { RequireDynamic(); return _collisionDetection; }
        set
        {
            RequireDynamic();
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (value == _collisionDetection) return;
            _collisionDetection = value;
            WriteCollisionDetection(IsKinematic);
            foreach (var collider in _colliders) collider.WriteFilterBit(PhysicsWorld.SweptBit, IsSwept);
        }
    }

    internal bool IsSwept => _collisionDetection == CollisionDetection.Continuous;

    // PhysX refuses swept detection on a kinematic body.
    private void WriteCollisionDetection(bool kinematic)
    {
        var body = (PxRigidBody*)Actor;
        PxRigidBody_setRigidBodyFlag_mut(body, PxRigidBodyFlag.EnableCcd, IsSwept && !kinematic);
        PxRigidBody_setRigidBodyFlag_mut(body, PxRigidBodyFlag.EnableSpeculativeCcd, _collisionDetection == CollisionDetection.Speculative);
    }

    /// <summary>
    /// World axes the simulation neither moves the body along nor turns it about, whatever pushes it. Lock
    /// <c>PositionZ | RotationX | RotationY</c> to keep a body in the XY plane. <see cref="SetPose"/> and kinematic
    /// targets ignore the locks.
    /// </summary>
    public BodyAxes LockedAxes
    {
        get => (BodyAxes)PxRigidDynamic_getRigidDynamicLockFlags((PxRigidDynamic*)RequireDynamic());
        set
        {
            RequireDynamic();
            if ((value & ~BodyAxes.All) != 0) throw new ArgumentOutOfRangeException(nameof(value));
            if (value == LockedAxes) return;
            // BodyAxes has the bits of PxRigidDynamicLockFlags.
            PxRigidDynamic_setRigidDynamicLockFlags_mut((PxRigidDynamic*)Actor, (PxRigidDynamicLockFlags)value);
            WakeUp();
        }
    }

    /// <summary>Share of <see cref="PhysicsWorld.Gravity"/> the body feels: 1 by default, 0 turns gravity off, a negative value pulls the other way.</summary>
    public float GravityScale
    {
        get { RequireDynamic(); return _gravityScale; }
        set
        {
            RequireDynamic();
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            if (value == _gravityScale) return;
            _gravityScale = value;
            PxActor_setActorFlag_mut((PxActor*)Actor, PxActorFlag.DisableGravity, value != 1);
            WakeUp();
        }
    }

    // PhysX has gravity on or off per body; any other share is an acceleration given before each step.
    internal void ApplyScaledGravity(Vector3 gravity)
    {
        if (_gravityScale is 0 or 1 || IsKinematic || IsSleeping) return;
        PxVec3 acceleration = gravity * _gravityScale;
        PxRigidBody_addForce_mut((PxRigidBody*)Actor, &acceleration, PxForceMode.Acceleration, false);
    }

    /// <summary>Speed limit in m/s; 0, the default, means no limit.</summary>
    public float MaxLinearVelocity
    {
        get => FromNativeLimit(PxRigidBody_getMaxLinearVelocity((PxRigidBody*)RequireDynamic()));
        set => PxRigidBody_setMaxLinearVelocity_mut((PxRigidBody*)RequireDynamic(), ToNativeLimit(value));
    }

    /// <summary>Spin limit in rad/s, 100 by default; 0 means no limit. Raise it for fast wheels and rotors.</summary>
    public float MaxAngularVelocity
    {
        get => FromNativeLimit(PxRigidBody_getMaxAngularVelocity((PxRigidBody*)RequireDynamic()));
        set => PxRigidBody_setMaxAngularVelocity_mut((PxRigidBody*)RequireDynamic(), ToNativeLimit(value));
    }

    private const float NoLimit = 1e16f; // PhysX's own default for the linear limit.
    private static float FromNativeLimit(float value) => value >= NoLimit ? 0 : value;
    private static float ToNativeLimit(float value) => NotNegative(value) == 0 ? NoLimit : value;

    /// <summary>Kinetic energy per kilogram (m²/s²) under which the body may fall asleep, 0.005 by default; 0 keeps it awake.</summary>
    public float SleepThreshold
    {
        get => PxRigidDynamic_getSleepThreshold((PxRigidDynamic*)RequireDynamic());
        set => PxRigidDynamic_setSleepThreshold_mut((PxRigidDynamic*)RequireDynamic(), NotNegative(value));
    }

    private static float NotNegative(float value) =>
        float.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value), "The value must be finite and not negative.");

    /// <summary>The shapes on this body, in the order they were added.</summary>
    public IReadOnlyList<PhysicsCollider> Colliders => _colliders;

    /// <summary>
    /// Mass in kilograms. Assigning fixes it, and the inertia then follows the shapes when they change, until
    /// <see cref="Density"/> is assigned. Left alone, the mass is density times the shapes' volume.
    /// </summary>
    public float Mass
    {
        get => PxRigidBody_getMass((PxRigidBody*)RequireDynamic());
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, 0f);
            RequireDynamic();
            _fixedMass = value;
            RecomputeMass();
        }
    }

    /// <summary>Kilograms per cubic meter. Assigning derives mass and inertia from the current shapes, now and after each edit.</summary>
    public float Density
    {
        get { RequireDynamic(); return _density; }
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, 0f);
            RequireDynamic();
            _density = value;
            _fixedMass = null;
            RecomputeMass();
        }
    }

    /// <summary>
    /// A kinematic body is moved only by <see cref="SetKinematicTarget"/> or <see cref="SetPose"/>: gravity and
    /// collisions do not move it, but it pushes dynamic bodies. Switching back to dynamic keeps the mass.
    /// </summary>
    public bool IsKinematic
    {
        get => IsDynamic && (PxRigidBody_getRigidBodyFlags((PxRigidBody*)RequireActor()) & PxRigidBodyFlags.Kinematic) != 0;
        set
        {
            RequireDynamic();
            if (value == IsKinematic) return;
            if (value) WriteCollisionDetection(kinematic: true);
            PxRigidBody_setRigidBodyFlag_mut((PxRigidBody*)Actor, PxRigidBodyFlag.Kinematic, value);
            if (!value)
            {
                WriteCollisionDetection(kinematic: false);
                RecomputeMass();
                PxRigidDynamic_wakeUp_mut((PxRigidDynamic*)Actor);
            }
        }
    }

    /// <summary>
    /// Solver passes for this body per step, 1 to 255 (PhysX default is 4 and 1). Raise them for heavy joint chains and
    /// stiff limits; each pass costs time on every body connected to this one. Creating a joint raises them to at least 16 and 4.
    /// </summary>
    public void SetSolverIterations(int positionIterations, int velocityIterations)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(positionIterations, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(velocityIterations, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(positionIterations, 255);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(velocityIterations, 255);
        PxRigidDynamic_setSolverIterationCounts_mut((PxRigidDynamic*)RequireDynamic(), (uint)positionIterations, (uint)velocityIterations);
    }

    public int SolverPositionIterations => SolverIterations().Position;
    public int SolverVelocityIterations => SolverIterations().Velocity;

    private (int Position, int Velocity) SolverIterations()
    {
        uint position, velocity;
        PxRigidDynamic_getSolverIterationCounts((PxRigidDynamic*)RequireDynamic(), &position, &velocity);
        return ((int)position, (int)velocity);
    }

    /// <summary>Moves a kinematic body to the pose by the end of the next step, pushing what is in the way.</summary>
    public void SetKinematicTarget(Vector3 position, Quaternion rotation)
    {
        if (!IsKinematic) throw new InvalidOperationException("Only a kinematic body follows a target; set IsKinematic first.");
        var pose = PxTransform_new_5((PxVec3*)&position, (PxQuat*)&rotation);
        PxRigidDynamic_setKinematicTarget_mut((PxRigidDynamic*)Actor, &pose);
    }

    /// <summary>Adds a shape, optionally offset from the body's origin or as a trigger, and returns its handle.</summary>
    public PhysicsCollider AddCollider(ColliderShape shape, Vector3 offset = default, Quaternion? rotation = null,
        PhysicsMaterial? material = null, bool isTrigger = false) => AddCollider(shape, offset, rotation, material, isTrigger, null, true);

    internal PhysicsCollider AddCollider(ColliderShape shape, Vector3 offset, Quaternion? rotation, PhysicsMaterial? material, bool isTrigger, int? layer, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(shape);
        RequireActor();
        var collider = new PhysicsCollider(_world, this, shape, offset, rotation ?? Quaternion.Identity,
            material ?? _world.DefaultMaterial, isTrigger, layer, enabled);
        _colliders.Add(collider);
        _world.Register(collider);
        OnShapesChanged();
        return collider;
    }

    /// <summary>
    /// Adds a shape described like one of a Colliders component, in the space of the body's node: its sizes and offset grow
    /// with the scale of the node, and the mesh shapes take the mesh the node draws.
    /// </summary>
    public PhysicsCollider AddCollider(ColliderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.Problem is { } problem) throw new ArgumentException(problem, nameof(settings));
        return PhysicsAuthoring.AddCollider(this, Owner, settings, ShapeScale, Vector3.Zero, Quaternion.Identity);
    }

    /// <summary>The first shape called <paramref name="name"/>, or null.</summary>
    public PhysicsCollider? FindCollider(string name) => _colliders.Find(collider => collider.Name == name);

    /// <summary>The scale of the node when the body was made, which its shapes have.</summary>
    internal Vector3 ShapeScale { get; set; } = Vector3.One;

    /// <summary>
    /// Centre of mass in body coordinates. Assigning moves it there, for example low in a car's chassis; null puts it
    /// back at the shapes' centroid. Kept through later collider edits.
    /// </summary>
    public Vector3? CenterOfMassOffset
    {
        get { RequireDynamic(); return _centerOfMassOffset; }
        set
        {
            RequireDynamic();
            if (value is { } v && !float.IsFinite(v.X + v.Y + v.Z)) throw new ArgumentOutOfRangeException(nameof(value));
            _centerOfMassOffset = value;
            RecomputeMass();
        }
    }

    /// <summary>
    /// Diagonal moment of inertia in kg·m² about the centre of mass, in body axes. Null derives it from the shapes;
    /// a value overrides that through later collider edits.
    /// </summary>
    public Vector3? InertiaTensor
    {
        get => IsDynamic && Actor is not null ? PxRigidBody_getMassSpaceInertiaTensor((PxRigidBody*)Actor) : null;
        set
        {
            RequireDynamic();
            if (value is { } v && (v.X <= 0 || v.Y <= 0 || v.Z <= 0 || !float.IsFinite(v.X + v.Y + v.Z)))
                throw new ArgumentOutOfRangeException(nameof(value), "Inertia must be positive and finite.");
            _inertia = value;
            RecomputeMass();
        }
    }

    private Vector3? _centerOfMassOffset;
    private Vector3? _inertia;

    /// <summary>Recomputes mass and inertia from the current shapes. Done automatically after every collider edit.</summary>
    public void RecomputeMass()
    {
        if (!IsDynamic || Actor is null || !_colliders.Any(c => c.IsSolid)) return;
        var body = (PxRigidBody*)Actor;
        PxVec3 center = _centerOfMassOffset ?? default;
        var centerPointer = _centerOfMassOffset is null ? null : &center;
        if (_fixedMass is { } mass) PxRigidBodyExt_setMassAndUpdateInertia_1(body, mass, centerPointer, false);
        else PxRigidBodyExt_updateMassAndInertia_1(body, _density, centerPointer, false);
        if (_inertia is { } inertia)
        {
            // The mass frame still has the shapes' principal axes; the override is given about the body's.
            Vector3 position = PxRigidBody_getCMassLocalPose(body).p;
            var rotation = Quaternion.Identity;
            var frame = PxTransform_new_5((PxVec3*)&position, (PxQuat*)&rotation);
            PxRigidBody_setCMassLocalPose_mut(body, &frame);
            PxVec3 diagonal = inertia;
            PxRigidBody_setMassSpaceInertiaTensor_mut(body, &diagonal);
        }
    }

    /// <summary>Makes a sleeping body simulate again. Static and kinematic bodies ignore it.</summary>
    public void WakeUp()
    {
        if (CanSleep) PxRigidDynamic_wakeUp_mut((PxRigidDynamic*)Actor);
    }

    /// <summary>
    /// Stops the body where it is, with zero velocity, until something touches it, a script moves it or
    /// <see cref="WakeUp"/> is called. Static and kinematic bodies ignore it.
    /// </summary>
    public void Sleep()
    {
        if (CanSleep) PxRigidDynamic_putToSleep_mut((PxRigidDynamic*)Actor);
    }

    // PhysX rejects both calls on an actor that is not in the scene yet (still being built).
    private bool CanSleep => IsDynamic && Actor is not null && !IsKinematic && PxActor_getScene((PxActor*)Actor) is not null;

    internal void OnShapesChanged()
    {
        _bulk = null;
        RecomputeMass();
        WakeUp();
    }

    internal void Forget(PhysicsCollider collider)
    {
        _colliders.Remove(collider);
        OnShapesChanged();
    }

    internal void SetInitialDensity(float density) => _density = density;

    /// <summary>Changes velocity by <paramref name="impulse"/> divided by the mass (newton seconds).</summary>
    public void ApplyImpulse(Vector3 impulse)
    {
        PxVec3 v = impulse;
        PxRigidBody_addForce_mut((PxRigidBody*)RequireSimulatedBody(), &v, PxForceMode.Impulse, true);
    }

    /// <summary>Applies an impulse at a world-space point, changing both linear and angular velocity.</summary>
    public void ApplyImpulseAt(Vector3 impulse, Vector3 point)
    {
        PxVec3 force = impulse, position = point;
        PxRigidBodyExt_addForceAtPos((PxRigidBody*)RequireSimulatedBody(), &force, &position, PxForceMode.Impulse, true);
    }

    /// <summary>Changes angular velocity by the inverse inertia times <paramref name="impulse"/> (newton metre seconds, world axes).</summary>
    public void ApplyAngularImpulse(Vector3 impulse)
    {
        PxVec3 v = impulse;
        PxRigidBody_addTorque_mut((PxRigidBody*)RequireDynamic(), &v, PxForceMode.Impulse, true);
    }

    /// <summary>World position of the centre of mass after the latest step.</summary>
    public Vector3 CenterOfMass =>
        IsDynamic ? _position + Vector3.Transform(PxRigidBody_getCMassLocalPose((PxRigidBody*)RequireActor()).p, _rotation) : _position;

    Vector3 IFluidBody.Gravity => _world.Gravity * _gravityScale;

    (Vector3 Linear, Vector3 Angular) IFluidBody.VelocityChange(Vector3 impulse, Vector3 angularImpulse)
    {
        var body = (PxRigidBody*)RequireDynamic();
        Quaternion axes = PxRigidBody_getCMassLocalPose(body).q;
        axes = _rotation * axes;
        Vector3 inertia = PxRigidBody_getMassSpaceInertiaTensor(body);
        var local = Vector3.Transform(angularImpulse, Quaternion.Conjugate(axes)) / inertia;
        return (impulse / PxRigidBody_getMass(body), Vector3.Transform(local, axes));
    }

    /// <summary>Moves the body instantly. Both interpolation poses jump, so it does not smear across frames.</summary>
    public void SetPose(Vector3 position, Quaternion rotation)
    {
        var pose = PxTransform_new_5((PxVec3*)&position, (PxQuat*)&rotation);
        PxRigidActor_setGlobalPose_mut(RequireActor(), &pose, true);
        _position = _previousPosition = position;
        _rotation = _previousRotation = rotation;
    }

    /// <summary>The pose between the last two fixed steps; <paramref name="alpha"/> is <see cref="PhysicsWorld.Alpha"/>.</summary>
    public void GetInterpolatedPose(float alpha, out Vector3 position, out Quaternion rotation)
    {
        position = Vector3.Lerp(_previousPosition, _position, alpha);
        rotation = Quaternion.Slerp(_previousRotation, _rotation, alpha);
    }

    /// <summary>Removes the body from its world and frees it. The handle is dead afterwards.</summary>
    public void Destroy() => _world.Destroy(this);

    /// <summary>Called by the world after each fixed step on dynamic bodies.</summary>
    internal void CaptureStep()
    {
        _previousPosition = _position;
        _previousRotation = _rotation;
        if (IsKinematic || !IsSleeping) ReadPose();
    }

    internal void MarkDestroyed()
    {
        foreach (var collider in _colliders) collider.MarkDestroyed();
        _colliders.Clear();
        Actor = null;
    }

    private void ReadPose()
    {
        var pose = PxRigidActor_getGlobalPose(Actor);
        _position = pose.p;
        _rotation = pose.q;
    }

    private PxRigidActor* RequireActor() =>
        Actor is not null ? Actor : throw new ObjectDisposedException(nameof(PhysicsBody), "The body was destroyed.");

    private PxRigidActor* RequireDynamic() =>
        IsDynamic ? RequireActor() : throw new InvalidOperationException("A static body has no velocity or mass.");

    private PxRigidDynamic* RequireSimulatedBody()
    {
        var actor = RequireDynamic();
        if (IsKinematic) throw new InvalidOperationException("A kinematic body moves by targets.");
        return (PxRigidDynamic*)actor;
    }
}
