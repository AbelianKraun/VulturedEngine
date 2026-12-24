using System.Numerics;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

/// <summary>A joint anchor expressed in the space of one body, or in world space when that side of the joint is the world.</summary>
public readonly record struct JointFrame(Vector3 Position, Quaternion Rotation)
{
    public static JointFrame Identity => new(Vector3.Zero, Quaternion.Identity);
}

/// <summary>
/// Where a joint attaches on each side. Hinge, slider and D6 joints act about the frame's X axis, so
/// <see cref="FromWorld"/> turns a world axis into that.
/// </summary>
public readonly record struct JointFrames(JointFrame A, JointFrame B)
{
    /// <summary>The same frame on both bodies' current poses: a world point and the joint axis (default X).</summary>
    public static JointFrames FromWorld(PhysicsBody? a, PhysicsBody? b, Vector3 anchor, Vector3? axis = null)
    {
        var rotation = axis is { } v ? RotationFromX(v) : Quaternion.Identity;
        return new JointFrames(ToLocal(a, anchor, rotation), ToLocal(b, anchor, rotation));
    }

    private static JointFrame ToLocal(PhysicsBody? body, Vector3 position, Quaternion rotation)
    {
        if (body is null) return new JointFrame(position, rotation);
        var inverse = Quaternion.Inverse(body.Rotation);
        return new JointFrame(Vector3.Transform(position - body.Position, inverse), Quaternion.Normalize(inverse * rotation));
    }

    private static Quaternion RotationFromX(Vector3 axis)
    {
        if (axis.LengthSquared() < 1e-12f) throw new ArgumentException("The joint axis must not be zero.", nameof(axis));
        var to = Vector3.Normalize(axis);
        var dot = Vector3.Dot(Vector3.UnitX, to);
        if (dot > 0.999999f) return Quaternion.Identity;
        if (dot < -0.999999f) return Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        var cross = Vector3.Cross(Vector3.UnitX, to);
        return Quaternion.Normalize(new Quaternion(cross, 1 + dot));
    }
}

/// <summary>
/// A constraint between two bodies, or between one body and the world (pass <c>null</c> for that side). The
/// world owns the native joint: <see cref="Destroy"/> frees it, destroying either body destroys the joints
/// attached to it, and disposing the world frees the rest. Angles are radians, distances meters.
/// </summary>
public abstract unsafe class PhysicsJoint
{
    /// <summary>Break limit that never breaks.</summary>
    public const float Unbreakable = float.MaxValue;

    private float _breakForce = Unbreakable;
    private float _breakTorque = Unbreakable;
    private bool _collideConnected;

    private protected PhysicsJoint(PhysicsWorld world, PxJoint* native, PhysicsBody? a, PhysicsBody? b)
    {
        World = world;
        Native = native;
        BodyA = a;
        BodyB = b;
    }

    internal PxJoint* Native { get; private set; }
    internal bool BreakReported { get; set; }

    public PhysicsWorld World { get; }
    public PhysicsBody? BodyA { get; }
    public PhysicsBody? BodyB { get; }

    /// <summary>The anchors the joint was created with, in each body's space (world space for a <c>null</c> side).</summary>
    public JointFrames Frames { get; internal set; }

    public bool IsDestroyed => Native is null;

    /// <summary>Free slot for the caller.</summary>
    public object? Tag { get; set; }

    /// <summary>Raised from <see cref="PhysicsWorld.Advance"/> once, right after the step in which the joint broke.</summary>
    public event Action<PhysicsJoint>? Broken;

    /// <summary>True after the joint exceeded its break force or torque. A broken joint no longer constrains anything.</summary>
    public bool IsBroken => !IsDestroyed && (PxJoint_getConstraintFlags(Native) & PxConstraintFlags.Broken) != 0;

    public float BreakForce => _breakForce;
    public float BreakTorque => _breakTorque;

    /// <summary>Breaks the joint when the force (newtons) or torque (newton meters) it applies exceeds the limit.</summary>
    public void SetBreakLimits(float force, float torque)
    {
        Modify();
        ArgumentOutOfRangeException.ThrowIfNegative(force);
        ArgumentOutOfRangeException.ThrowIfNegative(torque);
        _breakForce = force;
        _breakTorque = torque;
        PxJoint_setBreakForce_mut(Native, force, torque);
    }

    /// <summary>Whether the two connected bodies still collide with each other. Off by default.</summary>
    public bool CollideConnected
    {
        get => _collideConnected;
        set
        {
            Modify();
            _collideConnected = value;
            PxJoint_setConstraintFlag_mut(Native, PxConstraintFlag.CollisionEnabled, value);
        }
    }

    /// <summary>Frees the native joint. The bodies stay.</summary>
    public void Destroy() => World.Destroy(this);

    internal void MarkDestroyed() => Native = null;

    internal void RaiseBroken() => Broken?.Invoke(this);

    /// <summary>Guards a change to the joint and wakes the bodies, which could otherwise sleep through it.</summary>
    private protected void Modify()
    {
        RequireAlive();
        BodyA?.WakeUp();
        BodyB?.WakeUp();
    }

    private protected void RequireAlive()
    {
        if (IsDestroyed) throw new ObjectDisposedException(GetType().Name, "The joint was destroyed.");
    }

    internal static PxTransform ToNative(JointFrame frame)
    {
        var p = frame.Position;
        var q = Quaternion.Normalize(frame.Rotation);
        return PxTransform_new_5((PxVec3*)&p, (PxQuat*)&q);
    }

    private protected static PxSpring NewSpring(float stiffness, float damping) =>
        new() { stiffness = stiffness, damping = damping };
}

/// <summary>Welds two frames together.</summary>
public sealed unsafe class FixedJoint : PhysicsJoint
{
    internal FixedJoint(PhysicsWorld world, PxJoint* native, PhysicsBody? a, PhysicsBody? b) : base(world, native, a, b) { }
}

/// <summary>A hinge about the frames' X axis, with optional angle limits and a motor.</summary>
public sealed unsafe class RevoluteJoint : PhysicsJoint
{
    internal RevoluteJoint(PhysicsWorld world, PxJoint* native, PhysicsBody? a, PhysicsBody? b) : base(world, native, a, b) { }

    private PxRevoluteJoint* Joint => (PxRevoluteJoint*)Native;

    public bool LimitEnabled { get; private set; }
    public float LowerLimit { get; private set; }
    public float UpperLimit { get; private set; }
    public bool MotorEnabled { get; private set; }
    public float MotorVelocity { get; private set; }
    public float MotorMaxTorque { get; private set; } = float.MaxValue;

    /// <summary>Current hinge angle, relative to the pose the joint was created in.</summary>
    public float Angle { get { RequireAlive(); return PxRevoluteJoint_getAngle(Joint); } }

    /// <summary>Current angular speed about the hinge.</summary>
    public float Velocity { get { RequireAlive(); return PxRevoluteJoint_getVelocity(Joint); } }

    /// <summary>Limits the angle to [<paramref name="lower"/>, <paramref name="upper"/>], both within (-pi, pi). A spring makes the stop soft.</summary>
    public void SetLimit(float lower, float upper, float springStiffness = 0f, float springDamping = 0f)
    {
        Modify();
        if (!(lower < upper)) throw new ArgumentException("The lower limit must be below the upper limit.");
        var spring = NewSpring(springStiffness, springDamping);
        var limit = PxJointAngularLimitPair_new_1(lower, upper, &spring);
        PxRevoluteJoint_setLimit_mut(Joint, &limit);
        PxRevoluteJoint_setRevoluteJointFlag_mut(Joint, PxRevoluteJointFlag.LimitEnabled, true);
        (LimitEnabled, LowerLimit, UpperLimit) = (true, lower, upper);
    }

    public void ClearLimit()
    {
        Modify();
        PxRevoluteJoint_setRevoluteJointFlag_mut(Joint, PxRevoluteJointFlag.LimitEnabled, false);
        LimitEnabled = false;
    }

    /// <summary>Drives the hinge toward a speed (radians per second) with at most <paramref name="maxTorque"/>.</summary>
    public void SetMotor(float targetVelocity, float maxTorque = float.MaxValue)
    {
        Modify();
        ArgumentOutOfRangeException.ThrowIfNegative(maxTorque);
        PxRevoluteJoint_setDriveVelocity_mut(Joint, targetVelocity, true);
        PxRevoluteJoint_setDriveForceLimit_mut(Joint, maxTorque);
        PxRevoluteJoint_setRevoluteJointFlag_mut(Joint, PxRevoluteJointFlag.DriveEnabled, true);
        (MotorEnabled, MotorVelocity, MotorMaxTorque) = (true, targetVelocity, maxTorque);
    }

    public void DisableMotor()
    {
        Modify();
        PxRevoluteJoint_setRevoluteJointFlag_mut(Joint, PxRevoluteJointFlag.DriveEnabled, false);
        MotorEnabled = false;
    }
}

/// <summary>A slider along the frames' X axis, with optional position limits.</summary>
public sealed unsafe class PrismaticJoint : PhysicsJoint
{
    internal PrismaticJoint(PhysicsWorld world, PxJoint* native, PhysicsBody? a, PhysicsBody? b) : base(world, native, a, b) { }

    private PxPrismaticJoint* Joint => (PxPrismaticJoint*)Native;

    public bool LimitEnabled { get; private set; }
    public float LowerLimit { get; private set; }
    public float UpperLimit { get; private set; }

    /// <summary>Current offset along the axis, relative to where the joint was created.</summary>
    public float Position { get { RequireAlive(); return PxPrismaticJoint_getPosition(Joint); } }

    public float Velocity { get { RequireAlive(); return PxPrismaticJoint_getVelocity(Joint); } }

    public void SetLimit(float lower, float upper, float springStiffness = 0f, float springDamping = 0f)
    {
        Modify();
        if (!(lower < upper)) throw new ArgumentException("The lower limit must be below the upper limit.");
        var spring = NewSpring(springStiffness, springDamping);
        var limit = PxJointLinearLimitPair_new_1(lower, upper, &spring);
        PxPrismaticJoint_setLimit_mut(Joint, &limit);
        PxPrismaticJoint_setPrismaticJointFlag_mut(Joint, PxPrismaticJointFlag.LimitEnabled, true);
        (LimitEnabled, LowerLimit, UpperLimit) = (true, lower, upper);
    }

    public void ClearLimit()
    {
        Modify();
        PxPrismaticJoint_setPrismaticJointFlag_mut(Joint, PxPrismaticJointFlag.LimitEnabled, false);
        LimitEnabled = false;
    }
}

/// <summary>A ball joint that keeps the anchors together and can limit how far the frames' X axes swing apart.</summary>
public sealed unsafe class SphericalJoint : PhysicsJoint
{
    internal SphericalJoint(PhysicsWorld world, PxJoint* native, PhysicsBody? a, PhysicsBody? b) : base(world, native, a, b) { }

    private PxSphericalJoint* Joint => (PxSphericalJoint*)Native;

    public bool LimitEnabled { get; private set; }
    public float YLimitAngle { get; private set; }
    public float ZLimitAngle { get; private set; }

    public float SwingY { get { RequireAlive(); return PxSphericalJoint_getSwingYAngle(Joint); } }
    public float SwingZ { get { RequireAlive(); return PxSphericalJoint_getSwingZAngle(Joint); } }

    /// <summary>Elliptical cone limit; both half-angles in (0, pi).</summary>
    public void SetConeLimit(float yAngle, float zAngle, float springStiffness = 0f, float springDamping = 0f)
    {
        Modify();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(yAngle, 0f);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(zAngle, 0f);
        var spring = NewSpring(springStiffness, springDamping);
        var limit = PxJointLimitCone_new_1(yAngle, zAngle, &spring);
        PxSphericalJoint_setLimitCone_mut(Joint, &limit);
        PxSphericalJoint_setSphericalJointFlag_mut(Joint, PxSphericalJointFlag.LimitEnabled, true);
        (LimitEnabled, YLimitAngle, ZLimitAngle) = (true, yAngle, zAngle);
    }

    public void ClearLimit()
    {
        Modify();
        PxSphericalJoint_setSphericalJointFlag_mut(Joint, PxSphericalJointFlag.LimitEnabled, false);
        LimitEnabled = false;
    }
}

/// <summary>Keeps the distance between the anchors within a range, optionally as a spring.</summary>
public sealed unsafe class DistanceJoint : PhysicsJoint
{
    internal DistanceJoint(PhysicsWorld world, PxJoint* native, PhysicsBody? a, PhysicsBody? b) : base(world, native, a, b)
    {
        // PhysX starts with no limits enabled; a joint that does nothing is never what the caller wants.
        SetRange(0f, null);
    }

    private PxDistanceJoint* Joint => (PxDistanceJoint*)Native;

    public float MinDistance { get; private set; }
    public float? MaxDistance { get; private set; }
    public bool SpringEnabled { get; private set; }
    public float Stiffness { get; private set; }
    public float Damping { get; private set; }

    /// <summary>Current distance between the anchors.</summary>
    public float Distance { get { RequireAlive(); return PxDistanceJoint_getDistance(Joint); } }

    /// <summary>Allowed distance range; a <c>null</c> maximum leaves the joint free to stretch.</summary>
    public void SetRange(float min, float? max)
    {
        Modify();
        ArgumentOutOfRangeException.ThrowIfNegative(min);
        if (max is { } m && m < min) throw new ArgumentException("The maximum distance must not be below the minimum.");
        PxDistanceJoint_setMinDistance_mut(Joint, min);
        PxDistanceJoint_setDistanceJointFlag_mut(Joint, PxDistanceJointFlag.MinDistanceEnabled, min > 0f);
        if (max is { } upper) PxDistanceJoint_setMaxDistance_mut(Joint, upper);
        PxDistanceJoint_setDistanceJointFlag_mut(Joint, PxDistanceJointFlag.MaxDistanceEnabled, max is not null);
        (MinDistance, MaxDistance) = (min, max);
    }

    /// <summary>Makes the limits soft: outside the range a spring pulls the anchors back.</summary>
    public void SetSpring(float stiffness, float damping)
    {
        Modify();
        PxDistanceJoint_setStiffness_mut(Joint, stiffness);
        PxDistanceJoint_setDamping_mut(Joint, damping);
        PxDistanceJoint_setDistanceJointFlag_mut(Joint, PxDistanceJointFlag.SpringEnabled, true);
        (SpringEnabled, Stiffness, Damping) = (true, stiffness, damping);
    }

    public void DisableSpring()
    {
        Modify();
        PxDistanceJoint_setDistanceJointFlag_mut(Joint, PxDistanceJointFlag.SpringEnabled, false);
        SpringEnabled = false;
    }
}

/// <summary>The six degrees of freedom of a D6 joint, in the first frame's space: three translations, twist about X, and two swings.</summary>
public enum D6Axis { X = 0, Y = 1, Z = 2, Twist = 3, Swing1 = 4, Swing2 = 5 }

/// <summary>
/// General joint with an independent <see cref="JointMotion"/> on each of six axes; all start locked. Limited
/// linear axes use <see cref="SetLinearLimit"/>, twist uses <see cref="SetTwistLimit"/> and the swing pair
/// uses <see cref="SetSwingLimit"/>. Drives pull toward <see cref="SetDriveTarget"/> like springs.
/// </summary>
public sealed unsafe class D6Joint : PhysicsJoint
{
    private readonly JointMotion[] _motion = new JointMotion[6];

    internal D6Joint(PhysicsWorld world, PxJoint* native, PhysicsBody? a, PhysicsBody? b) : base(world, native, a, b) { }

    private PxD6Joint* Joint => (PxD6Joint*)Native;

    public JointMotion GetMotion(D6Axis axis) => _motion[(int)axis];

    public void SetMotion(D6Axis axis, JointMotion motion)
    {
        Modify();
        PxD6Joint_setMotion_mut(Joint, (PxD6Axis)(int)axis, (PxD6Motion)(int)motion);
        _motion[(int)axis] = motion;
    }

    public float TwistAngle { get { RequireAlive(); return PxD6Joint_getTwistAngle(Joint); } }
    public float SwingY { get { RequireAlive(); return PxD6Joint_getSwingYAngle(Joint); } }
    public float SwingZ { get { RequireAlive(); return PxD6Joint_getSwingZAngle(Joint); } }

    public (float Lower, float Upper) TwistLimit
    {
        get { RequireAlive(); var limit = PxD6Joint_getTwistLimit(Joint); return (limit.lower, limit.upper); }
    }

    public (float Y, float Z) SwingLimit
    {
        get { RequireAlive(); var limit = PxD6Joint_getSwingLimit(Joint); return (limit.yAngle, limit.zAngle); }
    }

    /// <summary>Range of a <see cref="JointMotion.Limited"/> translation axis (X, Y or Z), in meters from the anchor.</summary>
    public void SetLinearLimit(D6Axis axis, float lower, float upper)
    {
        Modify();
        if (axis > D6Axis.Z) throw new ArgumentException("Only X, Y and Z have linear limits.", nameof(axis));
        if (!(lower < upper)) throw new ArgumentException("The lower limit must be below the upper limit.");
        var spring = NewSpring(0f, 0f);
        var limit = PxJointLinearLimitPair_new_1(lower, upper, &spring);
        PxD6Joint_setLinearLimit_mut(Joint, (PxD6Axis)(int)axis, &limit);
    }

    public void SetTwistLimit(float lower, float upper)
    {
        Modify();
        if (!(lower < upper)) throw new ArgumentException("The lower limit must be below the upper limit.");
        var spring = NewSpring(0f, 0f);
        var limit = PxJointAngularLimitPair_new_1(lower, upper, &spring);
        PxD6Joint_setTwistLimit_mut(Joint, &limit);
    }

    public void SetSwingLimit(float yAngle, float zAngle)
    {
        Modify();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(yAngle, 0f);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(zAngle, 0f);
        var spring = NewSpring(0f, 0f);
        var limit = PxJointLimitCone_new_1(yAngle, zAngle, &spring);
        PxD6Joint_setSwingLimit_mut(Joint, &limit);
    }

    /// <summary>
    /// Spring (<paramref name="stiffness"/>) and damper (<paramref name="damping"/>) toward the drive target and velocity on one
    /// axis. With <paramref name="acceleration"/> they count per kilogram, so light and heavy bodies follow alike.
    /// </summary>
    public void SetDrive(D6Drive drive, float stiffness, float damping, float forceLimit = float.MaxValue, bool acceleration = false)
    {
        Modify();
        var native = PxD6JointDrive_new_1(stiffness, damping, forceLimit, acceleration);
        PxD6Joint_setDrive_mut(Joint, (PxD6Drive)(int)drive, &native);
    }

    /// <summary>Pose of the second frame, relative to the first, that the drives pull toward.</summary>
    public void SetDriveTarget(Vector3 position, Quaternion rotation)
    {
        Modify();
        var p = position;
        var q = Quaternion.Normalize(rotation);
        var pose = PxTransform_new_5((PxVec3*)&p, (PxQuat*)&q);
        PxD6Joint_setDrivePosition_mut(Joint, &pose, true);
    }

    public void SetDriveVelocity(Vector3 linear, Vector3 angular)
    {
        Modify();
        PxVec3 l = linear, a = angular;
        PxD6Joint_setDriveVelocity_mut(Joint, &l, &a, true);
    }
}
