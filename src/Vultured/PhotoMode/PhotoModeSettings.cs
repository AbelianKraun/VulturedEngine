using Silk.NET.Input;

namespace Vultured;

/// <summary>
/// The Photo mode component: gives the game a photo mode the player opens with a key or an input action. One node of the
/// scene has it. Scripts reach the running photo mode as <c>App.PhotoMode</c>, and turn it on without a component with
/// <see cref="PhotoMode.Enable"/>.
/// </summary>
public sealed record PhotoModeSettings
{
    /// <summary>Opens and closes it. <see cref="Key.Unknown"/> for none.</summary>
    public Key OpenKey { get; init; } = Key.F10;
    /// <summary>An input action that opens it, which can also be on a gamepad, or null.</summary>
    public string? OpenAction { get; init; }

    /// <summary>How fast the game runs meanwhile: 0 stands still, 0.1 is slow motion.</summary>
    public float TimeScale { get; init; }

    /// <summary>The ID of the player's node: what the camera orbits, what can be hidden and what changes pose. Null for none.</summary>
    public string? SubjectNode { get; init; }
    /// <summary>Metres above the node's origin that the camera orbits.</summary>
    public float SubjectHeight { get; init; } = 1;

    /// <summary>Metres the camera may go from the subject, or from where it was when there is none.</summary>
    public float MaxDistance { get; init; } = 10;
    /// <summary>Radius in metres that the camera keeps from colliders. 0 lets it pass through walls.</summary>
    public float CollisionRadius { get; init; } = 0.2f;
    public uint CollisionLayers { get; init; } = uint.MaxValue;
    /// <summary>Metres per second.</summary>
    public float MoveSpeed { get; init; } = 3;

    public bool AllowHideSubject { get; init; } = true;
    /// <summary>Lets the player step the subject's animation while the game stands still.</summary>
    public bool AllowPoses { get; init; } = true;
    public bool AllowClips { get; init; } = true;

    /// <summary>A texture under Assets/ that the player can put on the picture, or null.</summary>
    public string? Logo { get; init; }
    public CaptureFolder Folder { get; init; }

    internal void Validate()
    {
        if (!Enum.IsDefined(OpenKey) || !Enum.IsDefined(Folder)) throw new ArgumentException("Photo mode has an unknown key or folder.");
        Check(TimeScale, 0, 1, "time scale");
        Check(SubjectHeight, -100, 100, "subject height");
        Check(MaxDistance, 0.5f, 100000, "maximum distance");
        Check(CollisionRadius, 0, 10, "collision radius");
        Check(MoveSpeed, 0.01f, 1000, "move speed");

        static void Check(float value, float min, float max, string name)
        {
            if (!(value >= min && value <= max)) throw new ArgumentException($"The {name} of the photo mode must be from {min} to {max}.");
        }
    }
}

public enum PhotoCameraMode
{
    /// <summary>Moves freely.</summary>
    Fly,
    /// <summary>Turns around the subject, or around what was in the middle of the picture.</summary>
    Orbit,
}

/// <summary>What a photo changes about the picture. The scene's own settings stay as they are.</summary>
public sealed record PhotoLook
{
    /// <summary>Brighter or darker than the game, in stops from -4 to 4.</summary>
    public float Exposure { get; init; }
    /// <summary>The name of one of <see cref="PhotoMode.Filters"/>, or null.</summary>
    public string? Filter { get; init; }
    public float FilterStrength { get; init; } = 1;
    public float Vignette { get; init; }

    public bool DepthOfField { get; init; }
    /// <summary>Metres to what is sharp.</summary>
    public float FocusDistance { get; init; } = 5;
    /// <summary>The f-number, from 0.7 to 64: the smaller, the more blur.</summary>
    public float Aperture { get; init; } = 2.8f;

    public PhotoFrame Frame { get; init; } = new();

    internal void Validate()
    {
        PostProcessSettings.InRange(Exposure, "exposure", -4, 4);
        PostProcessSettings.InRange(FilterStrength, "filterStrength", 0, 1);
        PostProcessSettings.InRange(Vignette, "vignette", 0, 1);
        PostProcessSettings.InRange(FocusDistance, "focusDistance", 0.1f, 100000);
        PostProcessSettings.InRange(Aperture, "aperture", 0.7f, 64);
        ArgumentNullException.ThrowIfNull(Frame);
        Frame.Validate();
    }
}

/// <summary>A colour filter of the photo mode.</summary>
/// <param name="Grade">The grading it blends to: contrast, saturation, temperature, tint, lift, gamma, gain and film grain.</param>
public sealed record PhotoFilter(string Name, PostVolumeSettings Grade)
{
    internal static IEnumerable<PhotoFilter> Defaults =>
    [
        new("Warm", new() { Temperature = 0.35f, Saturation = 1.1f }),
        new("Cool", new() { Temperature = -0.35f, Contrast = 1.05f }),
        new("Vivid", new() { Saturation = 1.45f, Contrast = 1.12f }),
        new("Faded", new() { Saturation = 0.7f, Contrast = 0.85f, Lift = new(0.04f, 0.035f, 0.05f) }),
        new("Sepia", new() { Saturation = 0.12f, Temperature = 0.55f, Gain = new(1.12f, 0.98f, 0.78f) }),
        new("Noir", new() { Saturation = 0, Contrast = 1.35f, FilmGrain = 0.25f }),
    ];
}

/// <summary>The look of an open photo mode, on the <see cref="SceneRendering"/> of the scene it photographs.</summary>
internal sealed record PhotoGrade(PhotoLook Look, PhotoFilter? Filter, System.Numerics.Vector3 Camera)
{
    /// <summary>Changes the blend for the photo's own camera; monitors and other views keep theirs.</summary>
    public void Apply(BlendedPost result, System.Numerics.Vector3 position)
    {
        if (System.Numerics.Vector3.DistanceSquared(position, Camera) > 1e-6f) return;
        result.Exposure *= MathF.Pow(2, Look.Exposure);
        var post = result.PostProcessing with
        {
            Vignette = Look.Vignette, DepthOfField = Look.DepthOfField, Autofocus = false, FocusDistance = Look.FocusDistance, Aperture = Look.Aperture,
            // Turning the camera must not smear a picture that stands still.
            MotionBlur = false,
        };
        if (Filter is not null) PostVolumes.Apply(Filter.Grade, Look.FilterStrength, post);
        result.PostProcessing = post;
    }
}
