namespace Vultured;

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
    public const int MinTargetFrameRate = 15, MaxTargetFrameRate = 360;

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
    /// <summary>The name of a <see cref="QualityTier"/>. High draws scenes as authored.</summary>
    public string Quality { get; init; } = QualityTier.Authored.Name;
    /// <summary>Lowers the resolution and then the tier by itself to hold <see cref="TargetFrameRate"/>.</summary>
    public bool AutoQuality { get; init; }
    /// <summary>The frame rate <see cref="AutoQuality"/> holds, from 15 to 360.</summary>
    public int TargetFrameRate { get; init; } = 60;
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
        Check(TargetFrameRate, MinTargetFrameRate, MaxTargetFrameRate, "target frame rate");
        if (string.IsNullOrWhiteSpace(Quality)) throw new ArgumentException("The quality must name a tier, such as High.");

        static void Check(float value, float min, float max, string what)
        {
            if (!(value >= min && value <= max)) throw new ArgumentException(FormattableString.Invariant($"The {what} must be from {min} to {max}."));
        }
    }
}
