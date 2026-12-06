using System.Numerics;

namespace Vultured;

public enum AlphaMode
{
    /// <summary>Alpha is ignored.</summary>
    Opaque,
    /// <summary>Each pixel is either fully drawn or skipped, by comparing alpha to a cutoff. Good for foliage and fences.</summary>
    Mask,
    /// <summary>The surface is blended over what is behind it. It casts no shadow.</summary>
    Blend,
}

/// <summary>Scene-wide lighting: the sun, which casts shadows, and a gradient sky that lights from all around.</summary>
/// <param name="SunDirection">Direction the light travels, from the sun towards the scene.</param>
/// <param name="GroundColor">Radiance arriving from below the horizon.</param>
public readonly record struct Lighting(
    Vector3 SunDirection, Vector3 SunColor, Vector3 SkyZenith, Vector3 SkyHorizon, Vector3 GroundColor)
{
    /// <summary>Shadows are drawn out to this distance from the camera, then fade out. Clamped to the camera's far plane.</summary>
    public float ShadowDistance { get; init; } = 60f;

    /// <summary>Fraction of the sky the cloud layer covers, 0 (no clouds, no cost) to 1.</summary>
    public float CloudCoverage { get; init; } = 0.5f;

    /// <summary>Extinction multiplier of the cloud layer; higher is darker and more opaque.</summary>
    public float CloudDensity { get; init; } = 1f;

    /// <summary>World altitude of the cloud layer's bottom, in metres.</summary>
    public float CloudAltitude { get; init; } = 1500f;

    /// <summary>Height of the cloud layer above <see cref="CloudAltitude"/>, in metres.</summary>
    public float CloudThickness { get; init; } = 1500f;

    /// <summary>Horizontal wind in metres per second (world X and Z) that the clouds drift with.</summary>
    public Vector2 WindVelocity { get; init; } = new(8f, 3f);

    public static Lighting Default { get; } = new(
        SunDirection: new Vector3(-0.7f, -1f, 0.35f),
        SunColor: new Vector3(1f, 0.95f, 0.85f) * 4.5f,
        SkyZenith: new Vector3(0.10f, 0.22f, 0.52f),
        SkyHorizon: new Vector3(0.40f, 0.50f, 0.64f),
        GroundColor: new Vector3(0.16f, 0.15f, 0.14f));
}

/// <summary>Light radiating from a point; its contribution fades to zero at <paramref name="Range"/>.</summary>
/// <param name="Color">Linear RGB colour multiplied by intensity.</param>
/// <param name="Cookie">Optional cube map that tints the light by the direction it leaves in, e.g. a gobo; multiplies <paramref name="Color"/>.</param>
public readonly record struct PointLight(Vector3 Position, Vector3 Color, float Range = 10f
#if !VULTURED_BROWSER
    , CubeTexture? Cookie = null
#endif
    )
{
    public bool CastShadows { get; init; }
    public PointShadowResolution ShadowResolution { get; init; } = PointShadowResolution.Medium;

    /// <summary>Multiplier for receiver normal offset and slope bias. The default is 1.</summary>
    public float ShadowBias { get; init; } = 1f;

    internal string? CookieKey { get; init; }
}

/// <summary>
/// Cone of light from a point. Full strength inside <paramref name="InnerAngle"/>, fading smoothly to zero at
/// <paramref name="OuterAngle"/>; distance falloff is the same as for <see cref="PointLight"/>.
/// </summary>
/// <param name="Direction">Direction the light travels; need not be normalised.</param>
/// <param name="Color">Linear RGB colour multiplied by intensity.</param>
/// <param name="InnerAngle">Half-angle in radians of the fully lit core.</param>
/// <param name="OuterAngle">Half-angle in radians where the light ends. Clamped below pi/2.</param>
/// <param name="Cookie">
/// Optional image projected through the cone like a slide projector, as if by a perspective camera whose field of view
/// is twice the outer angle; its colour multiplies <paramref name="Color"/>. Load it with <c>srgb: true</c>.
/// </param>
public readonly record struct SpotLight(
    Vector3 Position, Vector3 Direction, Vector3 Color, float Range = 10f, float InnerAngle = 0.35f, float OuterAngle = 0.6f
#if !VULTURED_BROWSER
    , Texture? Cookie = null
#endif
    )
{
    internal string? CookieKey { get; init; }
}

/// <summary>
/// Rectangular area light, shaded with linearly transformed cosines so it gives soft highlights and wide diffuse
/// light. It faces along <c>cross(Right, Up)</c> and is also drawn as a glowing quad.
/// </summary>
/// <param name="Position">Centre of the rectangle.</param>
/// <param name="Right">Half-extent along the rectangle's width, as a vector.</param>
/// <param name="Up">Half-extent along its height, as a vector; should be perpendicular to <paramref name="Right"/>.</param>
/// <param name="Color">Linear RGB radiance, multiplied by <paramref name="Intensity"/>.</param>
/// <param name="Range">Distance from the rectangle beyond which it no longer lights anything; also bounds its cluster volume.</param>
/// <param name="TwoSided">Emits from both faces instead of only the one <c>cross(Right, Up)</c> points to.</param>
/// <param name="Image">
/// Optional picture the rectangle shows and emits (a screen, a stained-glass window); multiplies <paramref name="Color"/>.
/// It is stretched over the rectangle with its top towards <paramref name="Up"/>. Load it with <c>srgb: true</c>.
/// </param>
public readonly record struct RectLight(
    Vector3 Position, Vector3 Right, Vector3 Up, Vector3 Color, float Intensity = 1f, float Range = 10f,
    bool TwoSided = false
#if !VULTURED_BROWSER
    , Texture? Image = null
#endif
    )
{
    internal string? ImageKey { get; init; }
}
