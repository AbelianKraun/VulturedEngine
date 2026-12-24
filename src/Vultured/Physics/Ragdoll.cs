using System.Numerics;

namespace Vultured.Physics;

public enum RagdollMode { Animated, Ragdoll, Recovering, Powered }

/// <summary>One skin instance, driven by animation, physics, or a timed recovery.</summary>
public sealed partial class Ragdoll : IDisposable
{
    private readonly PhysicsWorld _world;
    private readonly SkinPose _skin;
    private readonly RagdollLink[] _links;
    private readonly Matrix4x4[] _animation;
    private readonly Matrix4x4?[] _overrides;
    private readonly Matrix4x4[] _targetBones;
    private readonly Matrix4x4[] _targetBodies;
    private readonly Matrix4x4[] _recoveryStart;
    private readonly Vector3[] _linearVelocity;
    private readonly Vector3[] _angularVelocity;
    private Matrix4x4 _modelToWorld;
    private AnimationClip? _clip;
    private float _time;
    private bool _loop;
    private float _duration;
    private float _elapsed;
    private float _impactThreshold = float.PositiveInfinity;
    private RagdollDrive? _drive;
    private bool _disposed;

    internal Ragdoll(PhysicsWorld world, SkinPose skin, Matrix4x4 modelToWorld, RagdollLink[] links)
    {
        _world = world;
        _skin = skin;
        _links = links;
        _animation = new Matrix4x4[skin.Skeleton.JointCount];
        _overrides = new Matrix4x4?[skin.Skeleton.JointCount];
        _targetBones = new Matrix4x4[links.Length];
        _targetBodies = new Matrix4x4[links.Length];
        _recoveryStart = new Matrix4x4[links.Length];
        _linearVelocity = new Vector3[links.Length];
        _angularVelocity = new Vector3[links.Length];
        Bodies = Array.AsReadOnly(links.Select(link => link.Body).ToArray());
        Joints = Array.AsReadOnly(links.Select(link => link.Joint).OfType<PhysicsJoint>().ToArray());
        SetAnimation(null, 0, modelToWorld, 0);
        world.Stepping += BeforeStep;
        world.ContactImpulse += OnContact;
    }

    public RagdollMode Mode { get; private set; }
    public IReadOnlyList<PhysicsBody> Bodies { get; }
    public IReadOnlyList<PhysicsJoint> Joints { get; }
    public PhysicsBody RootBody => _links[0].Body;

    /// <summary>Positive impulse in N·s that releases an animated rig. Infinity disables automatic release.</summary>
    public float ImpactThreshold
    {
        get => _impactThreshold;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!(value > 0)) throw new ArgumentOutOfRangeException(nameof(value));
            _impactThreshold = value;
            foreach (var link in _links) link.Body.ReportContactImpulses = float.IsFinite(value);
        }
    }

    /// <summary>Optional filter for the body hitting the rig, such as a set of projectiles.</summary>
    public Predicate<PhysicsBody>? AcceptImpactFrom { get; set; }
    public event Action<ContactImpulseEvent>? ImpactTriggered;

    public PhysicsBody GetBody(string bone) => _links.First(link => link.Description.Bone == bone).Body;

    /// <summary>Sets the animation target for the coming frame. Call before advancing the world.</summary>
    public void SetAnimation(AnimationClip? clip, float time, Matrix4x4 modelToWorld, float deltaSeconds, bool loop = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RagdollMath.RequireRigid(modelToWorld, nameof(modelToWorld));
        _modelToWorld = modelToWorld;
        _clip = clip;
        _time = time;
        _loop = loop;
        UpdateTargets(deltaSeconds);
    }

    /// <summary>Copies the current pose to the GPU skin palette after the physics advance.</summary>
    public void UpdateSkin()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Mode == RagdollMode.Animated)
        {
            _skin.Sample(_clip, _time, _loop);
            return;
        }

        var worldToModel = RagdollMath.Inverse(_modelToWorld);
        for (var i = 0; i < _links.Length; i++)
        {
            var link = _links[i];
            var bone = Mode == RagdollMode.Recovering ? _targetBones[i] : ReadBone(link);
            _overrides[link.JointIndex] = bone * worldToModel;
        }
        _skin.Sample(_clip, _time, _loop, _overrides);
    }

    /// <summary>Releases all bodies while retaining velocities from their latest fixed step.</summary>
    public void EnterRagdoll() => EnterPhysics(RagdollMode.Ragdoll, null);

    /// <summary>Releases the rig and powers D6 joints. Bones marked kinematic in the description keep following the clip.</summary>
    public void EnterPowered(RagdollDrive? drive = null)
    {
        drive ??= new RagdollDrive();
        if (!float.IsFinite(drive.Stiffness) || drive.Stiffness < 0 ||
            !float.IsFinite(drive.Damping) || drive.Damping < 0 ||
            !float.IsFinite(drive.MaxTorque) || drive.MaxTorque <= 0)
            throw new ArgumentOutOfRangeException(nameof(drive));
        EnterPhysics(RagdollMode.Powered, drive);
    }

    /// <summary>Blends joint transforms from the current physical pose to the caller's animation target.</summary>
    public void BeginRecovery(float seconds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!float.IsFinite(seconds) || seconds <= 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (Mode is RagdollMode.Animated or RagdollMode.Recovering) return;
        for (var i = _links.Length - 1; i >= 0; i--)
        {
            var link = _links[i];
            var bone = ReadBone(link);
            _recoveryStart[i] = link.Parent < 0 ? bone : bone * RagdollMath.Inverse(ReadBone(_links[link.Parent]));
            link.Body.IsKinematic = true;
            SetBodyPose(link.Body, link.BodyFromBone * bone);
        }
        _duration = seconds;
        _elapsed = 0;
        Mode = RagdollMode.Recovering;
        UpdateTargets(0);
    }

    private void EnterPhysics(RagdollMode mode, RagdollDrive? drive)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (mode == RagdollMode.Ragdoll && Mode == mode) return;
        for (var i = 0; i < _links.Length; i++)
        {
            var link = _links[i];
            var kinematic = mode == RagdollMode.Powered && link.Description.KinematicWhenPowered;
            if (link.Body.IsKinematic != kinematic)
            {
                if (link.Body.IsKinematic)
                {
                    SetBodyPose(link.Body, _targetBodies[i]);
                    link.Body.IsKinematic = false;
                    link.Body.LinearVelocity = _linearVelocity[i];
                    link.Body.AngularVelocity = _angularVelocity[i];
                }
                else
                {
                    link.Body.IsKinematic = true;
                }
            }

            if (link.Joint is D6Joint joint)
                joint.SetDrive(link.Description.Joint!.Hinge ? D6Drive.Twist : D6Drive.Slerp,
                    drive?.Stiffness ?? 0, drive?.Damping ?? 0, drive?.MaxTorque ?? 0);
        }
        (Mode, _drive) = (mode, drive);
    }

    private void UpdateTargets(float deltaSeconds)
    {
        if (Mode == RagdollMode.Ragdoll) return;
        if (Mode == RagdollMode.Recovering)
        {
            _elapsed = MathF.Min(_elapsed + MathF.Max(0, deltaSeconds), _duration);
            if (_elapsed >= _duration) Mode = RagdollMode.Animated;
        }
        _skin.Skeleton.EvaluateJointTransforms(_clip, _time, _animation, _loop);
        var recovery = Mode == RagdollMode.Recovering ? _elapsed / _duration : 1f;
        var weight = recovery * recovery * (3 - 2 * recovery);
        for (var i = 0; i < _links.Length; i++)
        {
            var link = _links[i];
            RagdollMath.RequireRigid(_animation[link.JointIndex], nameof(_clip));
            var target = _animation[link.JointIndex] * _modelToWorld;
            if (Mode == RagdollMode.Recovering)
            {
                if (link.Parent < 0)
                    target = RagdollMath.Blend(_recoveryStart[i], target, weight);
                else
                {
                    var animatedParent = _animation[_links[link.Parent].JointIndex] * _modelToWorld;
                    var local = target * RagdollMath.Inverse(animatedParent);
                    target = RagdollMath.Blend(_recoveryStart[i], local, weight) * _targetBones[link.Parent];
                }
            }
            _targetBones[i] = target;
            _targetBodies[i] = link.BodyFromBone * target;
        }
    }

    private void BeforeStep(float seconds)
    {
        if (Mode == RagdollMode.Ragdoll) return;
        for (var i = 0; i < _links.Length; i++)
        {
            var link = _links[i];
            if (link.Body.IsKinematic)
            {
                var (position, rotation) = RagdollMath.Pose(_targetBodies[i]);
                _linearVelocity[i] = (position - link.Body.Position) / seconds;
                _angularVelocity[i] = RagdollMath.AngularVelocity(link.Body.Rotation, rotation, seconds);
                link.Body.SetKinematicTarget(position, rotation);
            }
            if (Mode == RagdollMode.Powered && link.Joint is D6Joint joint)
            {
                var target = RagdollMath.DriveRotation(joint.Frames, _targetBodies[link.Parent], _targetBodies[i]);
                joint.SetDriveTarget(Vector3.Zero, target);
            }
        }
    }

    private void OnContact(ContactImpulseEvent contact)
    {
        if (Mode != RagdollMode.Animated || contact.ImpulseOnA.LengthSquared() < _impactThreshold * _impactThreshold)
            return;
        var hitsA = Bodies.Contains(contact.A);
        if (!hitsA && !Bodies.Contains(contact.B)) return;
        var other = hitsA ? contact.B : contact.A;
        if (!other.IsDynamic || other.IsKinematic || (AcceptImpactFrom is { } accept && !accept(other))) return;
        var hit = hitsA ? contact.A : contact.B;
        var impulse = hitsA ? contact.ImpulseOnA : -contact.ImpulseOnA;
        EnterRagdoll();
        // The solver moved the projectile against a kinematic shape. Apply the other half to the released bone.
        hit.ApplyImpulseAt(impulse, contact.Point);
        ImpactTriggered?.Invoke(contact);
    }

    private Matrix4x4 ReadBone(RagdollLink link)
    {
        link.Body.GetInterpolatedPose(_world.Alpha, out var position, out var rotation);
        return link.BoneFromBody * RagdollMath.Matrix(position, rotation);
    }

    private static void SetBodyPose(PhysicsBody body, Matrix4x4 transform)
    {
        var (position, rotation) = RagdollMath.Pose(transform);
        body.SetPose(position, rotation);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _world.Stepping -= BeforeStep;
        _world.ContactImpulse -= OnContact;
        foreach (var link in _links)
            if (!link.Body.IsDestroyed) link.Body.Destroy();
    }
}
