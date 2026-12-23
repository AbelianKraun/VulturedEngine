namespace Vultured;

/// <summary>How much of a scene's authored picture the player's machine draws.</summary>
public enum QualityTier
{
    /// <summary>No ray tracing, screen-space effects, light shafts, lens flare, depth of field or motion blur, and few shadowed lights.</summary>
    Low,
    /// <summary>No ray tracing, medium soft shadows and at most two point and eight spot or area lights with shadows.</summary>
    Medium,
    /// <summary>The scene as authored.</summary>
    High,
}

/// <summary>Shifts colours that a colour-blind player confuses towards ones they tell apart.</summary>
public enum ColorFilter
{
    None,
    /// <summary>For players who see little red.</summary>
    Protanopia,
    /// <summary>For players who see little green, the most common kind.</summary>
    Deuteranopia,
    /// <summary>For players who see little blue.</summary>
    Tritanopia,
}

/// <summary>What a player finds in the options of a game before choosing anything, from the project settings.</summary>
public sealed record PlayerOptionSettings
{
    public const float MinTextScale = 0.75f, MaxTextScale = 2, MinSensitivity = 0.1f, MaxSensitivity = 5;

    /// <summary>Size of the text and controls of the GUI, from 0.75 to 2.</summary>
    public float TextScale { get; init; } = 1;
    /// <summary>Draws the GUI in black, white and yellow with thick borders.</summary>
    public bool HighContrast { get; init; }
    public ColorFilter ColorFilter { get; init; }
    /// <summary>How far <see cref="ColorFilter"/> shifts the colours, from 0 to 1.</summary>
    public float ColorFilterStrength { get; init; } = 1;
    /// <summary>Size of camera shakes, from 0 to 1.</summary>
    public float CameraShake { get; init; } = 1;
    /// <summary>Length of the motion blur of the scenes that have it, from 0 (off) to 1.</summary>
    public float MotionBlur { get; init; } = 1;
    public QualityTier Quality { get; init; } = QualityTier.High;
    /// <summary>Factor for the mouse in actions with the role Look, from 0.1 to 5.</summary>
    public float MouseSensitivity { get; init; } = 1;
    /// <summary>Factor for gamepad sticks in actions with the role Look, from 0.1 to 5.</summary>
    public float GamepadSensitivity { get; init; } = 1;
    /// <summary>Turns the vertical direction of actions with the role Look round.</summary>
    public bool InvertLookY { get; init; }
    /// <summary>Actions with the role Hold stay down after a press until the next one.</summary>
    public bool ToggleHolds { get; init; }

    /// <exception cref="ArgumentException">A value is out of its range.</exception>
    public void Validate()
    {
        Check(TextScale, MinTextScale, MaxTextScale, "text scale");
        Check(ColorFilterStrength, 0, 1, "strength of the colour filter");
        Check(CameraShake, 0, 1, "camera shake");
        Check(MotionBlur, 0, 1, "motion blur");
        Check(MouseSensitivity, MinSensitivity, MaxSensitivity, "mouse sensitivity");
        Check(GamepadSensitivity, MinSensitivity, MaxSensitivity, "gamepad sensitivity");
        if (!Enum.IsDefined(ColorFilter)) throw new ArgumentException("The colour filter must be None, Protanopia, Deuteranopia or Tritanopia.");
        if (!Enum.IsDefined(Quality)) throw new ArgumentException("The quality must be Low, Medium or High.");

        static void Check(float value, float min, float max, string what)
        {
            if (!(value >= min && value <= max)) throw new ArgumentException(FormattableString.Invariant($"The {what} must be from {min} to {max}."));
        }
    }
}
