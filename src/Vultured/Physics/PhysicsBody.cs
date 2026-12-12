using System.Numerics;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

/// <summary>
/// A rigid actor in a <see cref="PhysicsWorld"/>, static or dynamic. The pose is the state after the latest
/// fixed step; <see cref="GetInterpolatedPose"/> blends it with the one before for smooth rendering.
/// </summary>
public sealed unsafe class PhysicsBody : IFluidBody
{
    private readonly PhysicsWorld _world;
    private readonly List<PhysicsCollider> _colliders = [];
    private int _layer;
    private bool _reportContactImpulses;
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

    /// <summary>Free slot for the caller, for example the entity or game object this body belongs to.</summary>
    public object? Tag { get; set; }

    /// <summary>Requests solved contact impulses involving this body from its world.</summary>
    public bool ReportContactImpulses
    {
        get => _reportContactImpulses;
        set
        {
            RequireActor();
            if (value == _reportContactImpulses) return;
            _reportContactImpulses = value;
            foreach (var collider in _colliders) PhysicsCollider.WriteContactReporting(collider.Native, value);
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
        set => PxRigidBody_setAngularDamping_mut((PxRigidBody*)RequireDynamic(), value);
    }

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
            PxRigidBody_setRigidBodyFlag_mut((PxRigidBody*)Actor, PxRigidBodyFlag.Kinematic, value);
            if (!value)
            {
                RecomputeMass();
                PxRigidDynamic_wakeUp_mut((PxRigidDynamic*)Actor);
            }
        }
    }

    /// <summary>
    /// Solver passes for this body per step (PhysX default is 4 and 1). Raise them for heavy joint chains and
    /// stiff limits; each pass costs time on every body connected to this one.
    /// </summary>
    public void SetSolverIterations(int positionIterations, int velocityIterations)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(positionIterations, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(velocityIterations, 1);
        PxRigidDynamic_setSolverIterationCounts_mut((PxRigidDynamic*)RequireDynamic(), (uint)positionIterations, (uint)velocityIterations);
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
        PhysicsMaterial? material = null, bool isTrigger = false)
    {
        ArgumentNullException.ThrowIfNull(shape);
        RequireActor();
        var collider = new PhysicsCollider(_world, this, shape, offset, rotation ?? Quaternion.Identity,
            material ?? _world.DefaultMaterial, isTrigger);
        _colliders.Add(collider);
        _world.Register(collider);
        OnShapesChanged();
        return collider;
    }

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
        if (!IsDynamic || Actor is null || !_colliders.Any(c => !c.IsTrigger)) return;
        var body = (PxRigidBody*)Actor;
        PxVec3 center = _centerOfMassOffset ?? default;
        var centerPointer = _centerOfMassOffset is null ? null : &center;
        if (_fixedMass is { } mass) PxRigidBodyExt_setMassAndUpdateInertia_1(body, mass, centerPointer, false);
        else PxRigidBodyExt_updateMassAndInertia_1(body, _density, centerPointer, false);
        if (_inertia is { } inertia)
        {
            PxVec3 diagonal = inertia;
            PxRigidBody_setMassSpaceInertiaTensor_mut(body, &diagonal);
        }
    }

    internal void WakeUp()
    {
        if (IsDynamic && Actor is not null && !IsKinematic) PxRigidDynamic_wakeUp_mut((PxRigidDynamic*)Actor);
    }

    internal void OnShapesChanged()
    {
        RecomputeMass();
        // Waking an actor that is not in the scene yet (still being built) is invalid.
        if (IsDynamic && !IsKinematic && PxActor_getScene((PxActor*)Actor) is not null) PxRigidDynamic_wakeUp_mut((PxRigidDynamic*)Actor);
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

    Vector3 IFluidBody.Gravity => _world.Gravity;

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
