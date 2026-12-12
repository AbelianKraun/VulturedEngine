namespace Vultured.Physics;

/// <summary>Shape and movement limits of a <see cref="CharacterController"/>. Lengths are meters.</summary>
public sealed record CharacterOptions
{
    public float Radius { get; init; } = 0.35f;

    /// <summary>Total height including both hemispheres, like a capsule collider.</summary>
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

    /// <summary>The options of a node's Character component; the others keep their defaults.</summary>
    internal static CharacterOptions From(CharacterSettings settings) => new()
    {
        Radius = settings.Radius,
        Height = settings.Height,
        SlopeLimitDegrees = settings.SlopeLimit,
        StepOffset = settings.StepOffset,
        JumpSpeed = settings.JumpSpeed,
        SlideOnSteepSlopes = settings.Slide,
    };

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
