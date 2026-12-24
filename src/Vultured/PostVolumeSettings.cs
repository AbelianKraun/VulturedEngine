using System.Numerics;

namespace Vultured;

/// <summary>Where a Post volume acts, centred on the node and placed by its transform.</summary>
public enum PostVolumeShape
{
    /// <summary>Everywhere in the scene.</summary>
    Global,
    /// <summary>A box of <see cref="PostVolumeSettings.Size"/>.</summary>
    Box,
    /// <summary>A sphere of <see cref="PostVolumeSettings.Radius"/>.</summary>
    Sphere,
}

/// <summary>
/// The Post volume component: a region that changes how a camera inside it draws the scene. Each override left at null
/// keeps the value from below: the scene's <see cref="SceneRendering"/> settings, or what volumes of lower priority made
/// of them. Numbers and colours blend by the volume's weight at the camera; switches and choices change when that weight
/// reaches one half. Hide the node to switch the volume off.
/// </summary>
public sealed record PostVolumeSettings
{
    public PostVolumeShape Shape { get; init; }

    /// <summary>Edge lengths of the box in node units.</summary>
    public Vector3 Size { get; init; } = new(10);

    /// <summary>Radius of the sphere in node units.</summary>
    public float Radius { get; init; } = 5;

    /// <summary>Volumes blend in order of priority, the highest last. Those of one priority follow the hierarchy.</summary>
    public int Priority { get; init; }

    /// <summary>Metres outside the box or sphere over which the volume fades in. 0 switches at the surface.</summary>
    public float BlendDistance { get; init; } = 2;

    /// <summary>Strength of the whole volume, from 0 (off) to 1.</summary>
    public float Weight { get; init; } = 1;

    /// <summary>Overrides <see cref="SceneRendering.Exposure"/>.</summary>
    public float? Exposure { get; init; }
    public bool? AutoExposure { get; init; }
    public ExposureMetering? Metering { get; init; }
    public float? ExposureCompensation { get; init; }
    public float? MinEv { get; init; }
    public float? MaxEv { get; init; }
    public float? AdaptationSpeedUp { get; init; }
    public float? AdaptationSpeedDown { get; init; }

    public ToneMapping? ToneMapping { get; init; }
    public float? Contrast { get; init; }
    public float? Saturation { get; init; }
    public float? Temperature { get; init; }
    public float? Tint { get; init; }
    public Vector3? Lift { get; init; }
    public Vector3? Gamma { get; init; }
    public Vector3? Gain { get; init; }

    /// <summary>
    /// Overrides <see cref="PostProcessSettings.Lut"/>; an empty key fades the table below out. Between two tables the
    /// picture passes through the ungraded one at half weight.
    /// </summary>
    public string? Lut { get; init; }
    public float? LutStrength { get; init; }

    /// <summary>Overrides <see cref="SceneRendering.BloomStrength"/>.</summary>
    public float? BloomStrength { get; init; }
    /// <summary>Overrides <see cref="SceneRendering.GodRayStrength"/>.</summary>
    public float? GodRayStrength { get; init; }
    /// <summary>Overrides <see cref="SceneRendering.LensFlareStrength"/>.</summary>
    public float? LensFlareStrength { get; init; }
    public float? Vignette { get; init; }
    public float? FilmGrain { get; init; }
    public bool? Fxaa { get; init; }

    public bool? DepthOfField { get; init; }
    public bool? Autofocus { get; init; }
    public float? FocusDistance { get; init; }
    public float? Aperture { get; init; }
    public float? FocalLength { get; init; }
    public bool? MotionBlur { get; init; }
    public float? ShutterAngle { get; init; }
    public float? MotionBlurMaxRadius { get; init; }

    /// <summary>Overrides <see cref="VolumetricFogSettings.Density"/>. A scene without fog blends from none.</summary>
    public float? FogDensity { get; init; }
    /// <summary>Overrides <see cref="VolumetricFogSettings.Albedo"/>, the tint of the scattered light.</summary>
    public Vector3? FogColor { get; init; }
    /// <summary>Overrides <see cref="VolumetricFogSettings.BeamQuality"/>.</summary>
    public FogBeamQuality? FogBeams { get; init; }

    /// <summary>Overrides <see cref="SceneRendering.Transparency"/>, for a greenhouse in a scene that sorts, say.</summary>
    public TransparencyMode? Transparency { get; init; }

    public void Validate()
    {
        if (!Enum.IsDefined(Shape)) throw new ArgumentException("Choose a valid post volume shape.");
        if (!float.IsFinite(Size.LengthSquared()) || Size.X <= 0 || Size.Y <= 0 || Size.Z <= 0)
            throw new ArgumentException("The post volume box needs a positive size on every axis.");
        if (!float.IsFinite(Radius) || Radius <= 0) throw new ArgumentException("The post volume radius must be positive.");
        InRange(BlendDistance, "blendDistance", 0);
        InRange(Weight, "weight", 0, 1);
        InRange(Exposure, "exposure", 0.0001f);
        InRange(BloomStrength, "bloomStrength", 0);
        InRange(GodRayStrength, "godRayStrength", 0);
        InRange(LensFlareStrength, "lensFlareStrength", 0);
        InRange(FogDensity, "fogDensity", 0);
        if (FogColor is { } color && !(color.X is >= 0 and <= 1 && color.Y is >= 0 and <= 1 && color.Z is >= 0 and <= 1))
            throw new ArgumentException("fogColor requires linear RGB from 0 to 1.");
        if (FogBeams is { } beams && !Enum.IsDefined(beams)) throw new ArgumentException("Set fogBeams to Off, Low, Medium or High.");
        if (Transparency is { } mode && !Enum.IsDefined(mode)) throw new ArgumentException("Set transparency to Sorted or WeightedBlended.");
        // The overrides obey the limits of the settings they replace.
        var post = new PostProcessSettings();
        PostVolumes.Apply(this, 1, post);
        post.LutStrength = LutStrength ?? post.LutStrength;
        if (MinEv is null) post.MinEv = MathF.Min(post.MinEv, post.MaxEv);
        if (MaxEv is null) post.MaxEv = MathF.Max(post.MinEv, post.MaxEv);
        post.Validate();
    }

    private static void InRange(float? value, string name, float minimum, float maximum = float.MaxValue)
    {
        if (value is { } number) PostProcessSettings.InRange(number, name, minimum, maximum);
    }
}
