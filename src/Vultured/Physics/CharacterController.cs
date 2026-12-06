using System.Numerics;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

/// <summary>Shape and movement limits of a <see cref="CharacterController"/>. Lengths are meters.</summary>
public sealed record CharacterOptions
{
    public float Radius { get; init; } = 0.35f;

    /// <summary>Total height including both hemispheres, like <see cref="ColliderShape.Capsule"/>.</summary>
    public float Height { get; init; } = 1.8f;

    /// <summary>Steepest slope the character can walk up, in degrees from horizontal.</summary>
    public float SlopeLimitDegrees { get; init; } = 45f;

    /// <summary>Tallest ledge the character steps onto without jumping.</summary>
    public float StepOffset { get; init; } = 0.4f;

    /// <summary>Upward speed at the start of a jump; the jump height is speed squared over twice gravity.</summary>
    public float JumpSpeed { get; init; } = 5f;

    /// <summary>Slopes above the limit push the character back down instead of just blocking it.</summary>
    public bool SlideOnSteepSlopes { get; init; } = true;

    /// <summary>Total crouched height. By default the straight portion shrinks to 40%.</summary>
    public float? CrouchingHeight { get; init; }

    /// <summary>Maximum change in horizontal speed per second while airborne, in m/s².</summary>
    public float AirAcceleration { get; init; } = 12f;

    public float CoyoteTime { get; init; } = 0.1f;
    public float JumpBufferTime { get; init; } = 0.12f;
    public float MaxFallSpeed { get; init; } = 35f;
    public float GroundSnapDistance { get; init; } = 0.25f;

    /// <summary>Maximum horizontal force the character can exert on a body, in newtons.</summary>
    public float PushForce { get; init; } = 200f;

    /// <summary>Bodies with this mass or greater, in kilograms, cannot be pushed.</summary>
    public float PushMassLimit { get; init; } = 75f;

    internal float ResolvedCrouchingHeight =>
        CrouchingHeight ?? MathF.Max(MathF.BitIncrement(2 * Radius), 2 * Radius + (Height - 2 * Radius) * 0.4f);

    internal void Validate()
    {
        InRange(Radius, float.Epsilon, float.MaxValue);
        InRange(Height, MathF.BitIncrement(2 * Radius), float.MaxValue);
        InRange(ResolvedCrouchingHeight, MathF.BitIncrement(2 * Radius), Height, nameof(CrouchingHeight));
        InRange(SlopeLimitDegrees, 0, 90);
        InRange(StepOffset, 0, Height);
        InRange(JumpSpeed, 0, float.MaxValue);
        InRange(AirAcceleration, 0, float.MaxValue);
        InRange(CoyoteTime, 0, float.MaxValue);
        InRange(JumpBufferTime, 0, float.MaxValue);
        InRange(MaxFallSpeed, float.Epsilon, float.MaxValue);
        InRange(GroundSnapDistance, 0, float.MaxValue);
        InRange(PushForce, 0, float.MaxValue);
        InRange(PushMassLimit, 0, float.MaxValue);
    }

    private static void InRange(float value, float min, float max,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(value))] string? name = null)
    {
        if (!(value >= min && value <= max)) throw new ArgumentOutOfRangeException(name);
    }
}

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
            var p = PxController_getFootPosition(_native);
            return new Vector3((float)p.x, (float)p.y, (float)p.z);
        }
        set
        {
            RequireNative();
            var p = new PxExtendedVec3 { x = value.X, y = value.Y, z = value.Z };
            PxController_setFootPosition_mut(_native, &p);
            PxController_invalidateCache_mut(_native);
            _verticalSpeed = 0;
            _horizontalVelocity = Vector3.Zero;
            IsGrounded = false;
            _platform = null;
            _jumpWindow.Reset();
        }
    }

    /// <summary>Queues a jump. It can be consumed on the ground, during coyote time, or on landing.</summary>
    public void Jump() => _jumpWindow.Request(Options.JumpBufferTime);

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
        if (growth > 0 && _world.SweepSphere(upperCap, Vector3.UnitY, growth + _contactOffset,
            Options.Radius, Actor, bodiesOnly: false, out _))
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
    /// vertical motion. Returns the displacement actually made, which is shorter when something was in the way.
    /// </summary>
    public Vector3 Move(Vector3 desiredVelocity, float seconds)
    {
        RequireNative();
        if (!(seconds > 0)) return Vector3.Zero;
        seconds = MathF.Min(seconds, MaxMoveSeconds);

        var before = FootPosition;
        var wasGrounded = IsGrounded;
        var horizontal = new Vector3(desiredVelocity.X, 0, desiredVelocity.Z);
        var change = horizontal - _horizontalVelocity;
        var maxChange = Options.AirAcceleration * seconds;
        _horizontalVelocity = wasGrounded || change.LengthSquared() <= maxChange * maxChange
            ? horizontal : _horizontalVelocity + Vector3.Normalize(change) * maxChange;

        var jumping = _jumpWindow.TryConsume(wasGrounded);
        if (jumping) _verticalSpeed = Options.JumpSpeed;
        _verticalSpeed = MathF.Max(-Options.MaxFallSpeed, _verticalSpeed + _world.Gravity.Y * seconds);
        var down = _verticalSpeed * seconds;
        if (wasGrounded && !jumping)
        {
            // Keep contact while travelling down a slope. The extra snap below can handle a sudden drop.
            var slope = MathF.Tan(float.DegreesToRadians(MathF.Min(89.9f, Options.SlopeLimitDegrees)));
            down = MathF.Min(down, -MathF.Min(Options.GroundSnapDistance,
                MathF.Max(1f, _horizontalVelocity.Length() * slope) * seconds));
        }

        var displacement = _horizontalVelocity * seconds + PlatformCarry(before);
        displacement.Y = down;
        var flags = MoveCapsule(displacement, seconds);
        if ((flags & PxControllerCollisionFlags.CollisionSides) != 0
            && Options.PushForce > 0 && Options.PushMassLimit > 0 && _horizontalVelocity.LengthSquared() > 0)
        {
            var center = FootPosition + Vector3.UnitY * (Height / 2 + _contactOffset);
            _world.PushCharacterContacts(center, Options.Radius + _contactOffset + ContactTolerance,
                Height / 2 - Options.Radius, _horizontalVelocity, Options.PushForce * seconds, Options.PushMassLimit);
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
        var filters = PxControllerFilters_new(null, null, null);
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
