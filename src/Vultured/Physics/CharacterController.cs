using System.Numerics;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

/// <summary>
/// A walking capsule on PhysX's character controller. It does not read input: each frame the caller passes the
/// horizontal velocity it wants to <see cref="Move"/> and calls <see cref="Jump"/> for a jump; the controller
/// adds gravity, slides along walls, climbs steps and slopes within its limits and keeps hold of the ground.
/// Create one with <see cref="PhysicsWorld.CreateCharacter"/>; the world frees any left when it is disposed.
/// </summary>
public sealed unsafe class CharacterController
{
    // Limit the time integrated after a stalled frame.
    private const float MaxMoveSeconds = 0.1f;
    private const float ContactTolerance = 0.005f;

    private readonly PhysicsWorld _world;
    private PxController* _native;
    private readonly float _contactOffset;
    private readonly float _walkableNormalY;
    private Vector3 _horizontalVelocity;
    private float _verticalSpeed;
    private readonly CharacterJumpWindow _jumpWindow = new();
    private readonly CharacterDrift _drift = new();
    private PhysicsBody? _platform;
    private Vector3 _platformPosition;
    private Quaternion _platformRotation;

    internal CharacterController(PhysicsWorld world, PxController* native, CharacterOptions options)
    {
        _world = world;
        _native = native;
        Options = options;
        Height = options.Height;
        _contactOffset = PxController_getContactOffset(native);
        _walkableNormalY = MathF.Cos(float.DegreesToRadians(options.SlopeLimitDegrees));
    }

    internal PxController* Native => _native;

    public CharacterOptions Options { get; }

    /// <summary>
    /// Free slot for the caller. While it holds a <see cref="Node"/>, as it does for Character components, that node's
    /// scripts get the character's collision and trigger callbacks.
    /// </summary>
    public object? Tag { get; set; }

    /// <summary>The capsule grown by the gap PhysX keeps around it, so it reaches what the character rests against.</summary>
    internal (Vector3 Center, float Radius, float HalfHeight) TouchCapsule =>
        (FootPosition + Vector3.UnitY * (Height / 2 + _contactOffset), Options.Radius + _contactOffset + ContactTolerance, Height / 2 - Options.Radius);

    public bool IsDestroyed => _native is null;
    public bool IsCrouching { get; private set; }
    public float Height { get; private set; }

    private PxRigidActor* Actor => (PxRigidActor*)PxController_getActor(_native);

    /// <summary>True when the last move ended resting on a surface.</summary>
    public bool IsGrounded { get; private set; }

    /// <summary>Upward speed in m/s, negative while falling. Zero on the ground.</summary>
    public float VerticalSpeed => _verticalSpeed;

    /// <summary>Position of the soles of the feet. Setting it teleports the character without a sweep.</summary>
    public Vector3 FootPosition
    {
        get
        {
            RequireNative();
            if (_away is { } feet) return feet;
            var p = PxController_getFootPosition(_native);
            return new Vector3((float)p.x, (float)p.y, (float)p.z);
        }
        set
        {
            RequireNative();
            if (_away is null) Put(value);
            else _away = value;
            _verticalSpeed = 0;
            _horizontalVelocity = Vector3.Zero;
            IsGrounded = false;
            _platform = null;
            _jumpWindow.Reset();
            _drift.Reset();
        }
    }

    private void Put(Vector3 feet)
    {
        var p = new PxExtendedVec3 { x = feet.X, y = feet.Y, z = feet.Z };
        PxController_setFootPosition_mut(_native, &p);
        PxController_invalidateCache_mut(_native);
    }

    // Where the feet count as being while the capsule is out of the way.
    private Vector3? _away;
    private const float FarOff = 10_000;

    /// <summary>
    /// Whether a ragdoll lies in place of the character. The capsule is then nowhere near the scene, and <see cref="Move"/>
    /// does nothing until it is back.
    /// </summary>
    internal bool Away
    {
        get => _away is not null;
        set
        {
            RequireNative();
            if (value == Away) return;
            var feet = FootPosition;
            if (value)
            {
                Put(feet + Vector3.UnitY * FarOff);
                _away = feet;
            }
            else
            {
                _away = null;
                FootPosition = feet;
            }
        }
    }

    /// <summary>Lets the limbs of the character's own ragdoll pass through the capsule; 0 ends it.</summary>
    internal void SetSelfCollision(uint word)
    {
        var count = PxRigidActor_getNbShapes(Actor);
        var shapes = stackalloc PxShape*[(int)count];
        PxRigidActor_getShapes(Actor, shapes, count, 0);
        for (var index = 0; index < count; index++) PhysicsCollider.WriteSelfCollision(shapes[index], word);
        PxScene_resetFiltering_mut(_world.Scene, (PxActor*)Actor);
    }

    /// <summary>Moves up with the ground under it, keeping its speed.</summary>
    internal void Lift(float height)
    {
        RequireNative();
        if (_away is { } feet)
        {
            _away = feet + Vector3.UnitY * height;
            return;
        }
        var p = PxController_getFootPosition(_native);
        var raised = new PxExtendedVec3 { x = p.x, y = p.y + height, z = p.z };
        PxController_setFootPosition_mut(_native, &raised);
        PxController_invalidateCache_mut(_native);
    }

    /// <summary>The speed it keeps between moves, for a rewind.</summary>
    internal (Vector3 Horizontal, float Vertical, bool Grounded) Motion
    {
        get => (_horizontalVelocity, _verticalSpeed, IsGrounded);
        set => (_horizontalVelocity, _verticalSpeed, IsGrounded) = value;
    }

    /// <summary>Queues a jump. It can be consumed on the ground, during coyote time, or on landing.</summary>
    public void Jump() => _jumpWindow.Request(Options.JumpBufferTime);

    /// <summary>
    /// Adds <paramref name="velocityChange"/> (m/s, world axes) at the next <see cref="Move"/>, for knockback and launch
    /// pads. On the ground the character regains its footing within about a second; in the air it keeps the speed.
    /// </summary>
    public void Push(Vector3 velocityChange) => _drift.Push(velocityChange);

    /// <summary>Shrinks the capsule while keeping the foot position fixed.</summary>
    public void Crouch()
    {
        RequireNative();
        if (!IsCrouching) Resize(Options.ResolvedCrouchingHeight, crouching: true);
    }

    /// <summary>Restores standing height if the additional space above the capsule is clear.</summary>
    public bool TryStand()
    {
        RequireNative();
        if (!IsCrouching) return true;
        var growth = Options.Height - Height;
        var upperCap = FootPosition + Vector3.UnitY * (Height - Options.Radius + _contactOffset);
        using var oneWay = _world.OneWayColliders > 0 ? new PhysicsWorld.OneWayFilter(_world, FootPosition, Actor, PxQueryHitType.Block) : null;
        if (growth > 0 && _world.SweepSphere(upperCap, Vector3.UnitY, growth + _contactOffset,
            Options.Radius, Actor, bodiesOnly: false, out _, oneWay))
            return false;
        Resize(Options.Height, crouching: false);
        return true;
    }

    private void Resize(float height, bool crouching)
    {
        PxController_resize_mut(_native, height - 2 * Options.Radius);
        PxController_setStepOffset_mut(_native, MathF.Min(Options.StepOffset, height));
        Height = height;
        IsCrouching = crouching;
    }

    /// <summary>
    /// Moves the character for <paramref name="seconds"/>. Only the horizontal part of
    /// <paramref name="desiredVelocity"/> (meters per second, world axes) is used; gravity and jumping own the
    /// vertical motion, and the force zones the character stands in push it. Returns the displacement actually made, which is
    /// shorter when something was in the way.
    /// </summary>
    public Vector3 Move(Vector3 desiredVelocity, float seconds)
    {
        RequireNative();
        if (!(seconds > 0) || Away) return Vector3.Zero;
        seconds = MathF.Min(seconds, MaxMoveSeconds);

        var before = FootPosition;
        var wasGrounded = IsGrounded;
        var gravity = _world.Gravity.Y;
        var (drift, rise, stride) = _drift.Step(_world.Zones.Items, before, Height, _verticalSpeed, gravity, seconds, wasGrounded, (Tag as Node)?.LayerMask ?? uint.MaxValue);
        var horizontal = new Vector3(desiredVelocity.X, 0, desiredVelocity.Z) * stride;
        var change = horizontal - _horizontalVelocity;
        var maxChange = Options.AirAcceleration * seconds;
        _horizontalVelocity = wasGrounded || change.LengthSquared() <= maxChange * maxChange
            ? horizontal : _horizontalVelocity + Vector3.Normalize(change) * maxChange;

        var jumping = _jumpWindow.TryConsume(wasGrounded);
        if (jumping) _verticalSpeed = Options.JumpSpeed;
        _verticalSpeed = MathF.Max(-Options.MaxFallSpeed, _verticalSpeed + gravity * seconds + rise);
        var down = _verticalSpeed * seconds;
        var travel = _horizontalVelocity + drift;
        if (wasGrounded && _verticalSpeed <= 0)
        {
            // Keep contact while travelling down a slope. The extra snap below can handle a sudden drop.
            var slope = MathF.Tan(float.DegreesToRadians(MathF.Min(89.9f, Options.SlopeLimitDegrees)));
            down = MathF.Min(down, -MathF.Min(Options.GroundSnapDistance,
                MathF.Max(1f, travel.Length() * slope) * seconds));
        }

        var displacement = travel * seconds + PlatformCarry(before);
        displacement.Y = down;
        var flags = MoveCapsule(displacement, seconds);
        if ((flags & PxControllerCollisionFlags.CollisionSides) != 0) _drift.Hold(displacement / seconds, (FootPosition - before) / seconds);
        if ((flags & PxControllerCollisionFlags.CollisionSides) != 0
            && Options.PushForce > 0 && Options.PushMassLimit > 0 && _horizontalVelocity.LengthSquared() > 0)
        {
            var (center, radius, halfHeight) = TouchCapsule;
            _world.PushCharacterContacts(center, radius, halfHeight, _horizontalVelocity, Options.PushForce * seconds, Options.PushMassLimit);
        }

        IsGrounded = (flags & PxControllerCollisionFlags.CollisionDown) != 0 && down <= 0;
        if (!IsGrounded && wasGrounded && !jumping && down <= 0)
            IsGrounded = TrySnapToGround(MathF.Max(0, Options.GroundSnapDistance + down));
        if (IsGrounded) _verticalSpeed = 0;
        else if ((flags & PxControllerCollisionFlags.CollisionUp) != 0 && _verticalSpeed > 0) _verticalSpeed = 0;
        _jumpWindow.Advance(seconds, wasGrounded && !jumping && !IsGrounded ? Options.CoyoteTime : null);
        TrackPlatform();
        return FootPosition - before;
    }

    private PxControllerCollisionFlags MoveCapsule(Vector3 displacement, float seconds)
    {
        PxVec3 delta = displacement;
        using var oneWay = _world.OneWayColliders > 0 ? new PhysicsWorld.OneWayFilter(_world, FootPosition) : null;
        var filters = PxControllerFilters_new(null, oneWay is null ? null : oneWay.Native, null);
        return PxController_move_mut(_native, &delta, 0.001f, seconds, &filters, null);
    }

    private bool TrySnapToGround(float distance)
    {
        if (distance <= 0) return false;
        // Probe the surface beneath the feet. At a ledge the round capsule can still touch its side.
        var origin = FootPosition + Vector3.UnitY * ContactTolerance;
        if (!_world.Raycast(origin, -Vector3.UnitY, distance + ContactTolerance, out var hit)
            || hit.Normal.Y < _walkableNormalY)
            return false;
        return (MoveCapsule(-Vector3.UnitY * distance, 0)
            & PxControllerCollisionFlags.CollisionDown) != 0;
    }

    private Vector3 PlatformCarry(Vector3 foot)
    {
        if (_platform is null || _platform.IsDestroyed) return Vector3.Zero;
        // PhysX already applies support motion along Y. Follow the same platform in the horizontal plane.
        var local = Vector3.Transform(foot - _platformPosition, Quaternion.Inverse(_platformRotation));
        return _platform.Position + Vector3.Transform(local, _platform.Rotation) - foot;
    }

    private void TrackPlatform()
    {
        _platform = null;
        if (!IsGrounded) return;
        PxControllerState state;
        PxController_getState(_native, &state);
        if (_world.GetBody(state.touchedActor) is not { IsKinematic: true } platform) return;
        _platform = platform;
        _platformPosition = platform.Position;
        _platformRotation = platform.Rotation;
    }

    /// <summary>Removes the character from the world.</summary>
    public void Destroy() => _world.Destroy(this);

    internal void MarkDestroyed() => _native = null;

    private void RequireNative() => ObjectDisposedException.ThrowIf(_native is null, this);
}
