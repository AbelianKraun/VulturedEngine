using System.Numerics;
using System.Text.Json.Serialization;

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
    /// <summary>
    /// The AgX curve: bright saturated colours fade towards white instead of clipping to a pure hue, and hues stay in place.
    /// Softer and less contrasty than <see cref="Aces"/>.
    /// </summary>
    AgX,
    /// <summary><see cref="AgX"/> with its Punchy look: more contrast and stronger colours.</summary>
    AgXPunchy,
    /// <summary><see cref="AgX"/> with its Golden look: warm and muted.</summary>
    AgXGolden,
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

    /// <summary>
    /// Adapts the exposure to the brightness of the picture, as an eye does: a picture that averages middle grey stays at
    /// <see cref="SceneRendering.Exposure"/>, a darker one brightens and a brighter one darkens. The exposure still
    /// multiplies the result. The browser meters its main camera only.
    /// </summary>
    public bool AutoExposure { get; set; }

    /// <summary>The part of the picture automatic exposure measures.</summary>
    public ExposureMetering Metering { get; set; }

    /// <summary>Stops added to the automatic exposure; positive is brighter.</summary>
    public float ExposureCompensation { get; set; }

    /// <summary>
    /// The darkest picture automatic exposure still brightens fully, in stops above middle grey: -4 is a sixteenth of it.
    /// Raise it to keep night dark.
    /// </summary>
    public float MinEv { get; set; } = -4;

    /// <summary>The brightest picture automatic exposure still darkens fully, in stops above middle grey.</summary>
    public float MaxEv { get; set; } = 6;

    /// <summary>How fast the eye gets used to a brighter picture: the share of the difference closed per second, as a rate. 0 holds the exposure.</summary>
    public float AdaptationSpeedUp { get; set; } = 3;

    /// <summary>How fast the eye gets used to a darker picture, as <see cref="AdaptationSpeedUp"/>.</summary>
    public float AdaptationSpeedDown { get; set; } = 1;

    /// <summary>Contrast around middle grey. 1 is neutral.</summary>
    public float Contrast { get; set; } = 1f;

    /// <summary>Colour intensity. 0 is greyscale, 1 is neutral.</summary>
    public float Saturation { get; set; } = 1f;

    /// <summary>White balance shift from -1 (cooler, bluer) to 1 (warmer, more orange). 0 is neutral.</summary>
    public float Temperature { get; set; }

    /// <summary>White balance shift from -1 (greener) to 1 (more magenta). 0 is neutral.</summary>
    public float Tint { get; set; }

    /// <summary>Added to the shadows of each channel after tone mapping, from -1 to 1. 0 is neutral.</summary>
    public Vector3 Lift { get; set; }

    /// <summary>Brightens (above 1) or darkens the midtones of each channel after tone mapping, from 0.1 to 5. 1 is neutral.</summary>
    public Vector3 Gamma { get; set; } = Vector3.One;

    /// <summary>Multiplies the highlights of each channel after tone mapping, from 0 to 4. 1 is neutral.</summary>
    public Vector3 Gain { get; set; } = Vector3.One;

    /// <summary>
    /// Image asset of a colour table that grades the finished picture, laid out as <see cref="ColorLut"/> describes. Turn
    /// on Lossless in the image's import settings. Null has none.
    /// </summary>
    public string? Lut { get; set; }

    /// <summary>How much of the colour table applies, from 0 to 1.</summary>
    public float LutStrength { get; set; } = 1;

    /// <summary>A caller-owned colour table that overrides <see cref="Lut"/> while set, such as a texture of <see cref="ColorLut"/> pixels.</summary>
    [JsonIgnore]
    public Texture? LutTexture { get; set; }

    /// <summary>The shift of the player's colour filter (<see cref="PlayerOptions.ColorFilter"/>).</summary>
    internal ColorFilterShift Filter { get; init; }

    /// <summary>Darkening of the corners, 0 (off) to 1.</summary>
    public float Vignette { get; set; }

    /// <summary>Strength of the animated noise laid over the picture, 0 (off) to 1.</summary>
    public float FilmGrain { get; set; }

    /// <exception cref="ArgumentException">A value is outside its range.</exception>
    internal void Validate()
    {
        if (!Enum.IsDefined(ToneMapping)) throw new ArgumentException("Set toneMapping to Aces, Neutral, AgX, AgXPunchy or AgXGolden.");
        if (!Enum.IsDefined(Metering)) throw new ArgumentException("Set metering to CenterWeighted or Average.");
        InRange(ExposureCompensation, "exposureCompensation", -16, 16);
        InRange(MinEv, "minEv", -16, 16);
        InRange(MaxEv, "maxEv", MinEv, 16);
        InRange(AdaptationSpeedUp, "adaptationSpeedUp", 0);
        InRange(AdaptationSpeedDown, "adaptationSpeedDown", 0);
        InRange(Contrast, "contrast", 0, 2);
        InRange(Saturation, "saturation", 0, 2);
        InRange(Temperature, "temperature", -1, 1);
        InRange(Tint, "tint", -1, 1);
        for (var channel = 0; channel < 3; channel++)
        {
            InRange(Lift[channel], "lift", -1, 1);
            InRange(Gamma[channel], "gamma", 0.1f, 5);
            InRange(Gain[channel], "gain", 0, 4);
        }
        InRange(LutStrength, "lutStrength", 0, 1);
        InRange(Vignette, "vignette", 0, 1);
        InRange(FilmGrain, "filmGrain", 0, 1);
        InRange(FocusDistance, "focusDistance", 0.1f, 100000);
        InRange(Aperture, "aperture", 0.7f, 64);
        InRange(FocalLength, "focalLength", 1, 300);
        InRange(ShutterAngle, "shutterAngle", 0, 360);
        InRange(MotionBlurMaxRadius, "motionBlurMaxRadius", 0, PostProcessMath.MaxMotionRadius);
        InRange(BackgroundBlurRadius, "backgroundBlurRadius", 0, 96);
    }

    internal static void InRange(float value, string name, float minimum, float maximum = float.MaxValue)
    {
        if (!float.IsFinite(value) || value < minimum || value > maximum)
            throw new ArgumentException($"{name} is outside the supported range [{minimum}, {maximum}].");
    }
}
