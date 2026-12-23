namespace Vultured;

/// <summary>How the HDR image becomes the 0..1 range of the screen.</summary>
public enum ToneMapping
{
    /// <summary>The ACES filmic curve: a soft shoulder keeps detail in bright light, and shifts every colour a little.</summary>
    Aces,
    /// <summary>
    /// No curve: values up to 1 reach the screen as authored and brighter ones clip, for 2D games and flat art. Exposure,
    /// bloom and the grading values still apply; at 1, 0 and their defaults they leave the picture alone.
    /// </summary>
    Neutral,
}

/// <summary>
/// Controls for the HDR lens effects, final image, and Canvas2D backdrop.
/// The defaults leave the picture neutral apart from FXAA, which is on.
/// </summary>
public sealed record PostProcessSettings
{
    /// <summary>Radius in framebuffer pixels shared by Canvas2D backdrop requests, from 0 to 96.</summary>
    public float BackgroundBlurRadius { get; set; } = 24f;

    /// <summary>Enables depth of field on perspective views.</summary>
    public bool DepthOfField { get; set; }
    /// <summary>Manual focus distance in metres. Also used when autofocus sees sky.</summary>
    public float FocusDistance { get; set; } = 5f;
    /// <summary>Focus on the opaque surface at the centre of each view.</summary>
    public bool Autofocus { get; set; }
    /// <summary>Lens aperture as an f-number.</summary>
    public float Aperture { get; set; } = 2.8f;
    /// <summary>Lens focal length in millimetres, for a 24 mm vertical sensor.</summary>
    public float FocalLength { get; set; } = 50f;
    /// <summary>Enables depth-aware reconstruction along camera and object motion.</summary>
    public bool MotionBlur { get; set; }
    /// <summary>
    /// Exposure as a fraction of a 1/60 s frame, from 0 to 360 degrees. The shutter time does not change with the frame
    /// rate, so streaks keep their length at 144 or 240 Hz.
    /// </summary>
    public float ShutterAngle { get; set; } = 180f;
    /// <summary>Maximum half-length of a streak in framebuffer pixels, from 0 to 48.</summary>
    public float MotionBlurMaxRadius { get; set; } = 16f;

    /// <summary>Smooths the edges MSAA misses (alpha-tested leaves, specular highlights) after tone mapping.</summary>
    public bool Fxaa { get; set; } = true;

    public ToneMapping ToneMapping { get; set; }

    /// <summary>Contrast around middle grey. 1 is neutral.</summary>
    public float Contrast { get; set; } = 1f;

    /// <summary>Colour intensity. 0 is greyscale, 1 is neutral.</summary>
    public float Saturation { get; set; } = 1f;

    /// <summary>White balance shift from -1 (cooler, bluer) to 1 (warmer, more orange). 0 is neutral.</summary>
    public float Temperature { get; set; }

    /// <summary>Darkening of the corners, 0 (off) to 1.</summary>
    public float Vignette { get; set; }

    /// <summary>Strength of the animated noise laid over the picture, 0 (off) to 1.</summary>
    public float FilmGrain { get; set; }
}
