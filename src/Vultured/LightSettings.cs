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

/// <summary>
/// The scene's environment light: a gradient sky that lights from all around, shadow distance and the cloud layer.
/// The sun is a node with a <see cref="DirectionalLightSettings"/> component.
/// </summary>
/// <param name="GroundColor">Radiance arriving from below the horizon.</param>
public readonly record struct Lighting(Vector3 SkyZenith, Vector3 SkyHorizon, Vector3 GroundColor)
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

    /// <summary>Use rounded cumulus towers with a defined base and detailed self-shadowing.</summary>
    public bool CumulusClouds { get; init; }

    /// <summary>
    /// How much the clouds overhead take from the sunlight below them, from 0 (no cloud shadows) to 1 (as much as they
    /// absorb). The shadows move with the clouds. A scene with a skybox has no clouds of its own and gets none.
    /// </summary>
    public float CloudShadowStrength { get; init => field = Math.Clamp(value, 0, 1); }

    /// <summary>Metres over which the edge of a cloud shadow fades.</summary>
    public float CloudShadowSoftness { get; init => field = Math.Max(0, value); } = 25;

    /// <summary>Horizontal wind in metres per second (world X and Z) that the clouds drift with.</summary>
    public Vector2 WindVelocity { get; init; } = new(8f, 3f);

    public static Lighting Default { get; } = new(
        SkyZenith: new Vector3(0.10f, 0.22f, 0.52f),
        SkyHorizon: new Vector3(0.40f, 0.50f, 0.64f),
        GroundColor: new Vector3(0.16f, 0.15f, 0.14f));
}

/// <summary>
/// Light channels are the 32 layers of the project. A light shines on the renderers that share a channel with its
/// <c>Channels</c>, and those that share one with its <c>ShadowChannels</c> cast shadows from it. A renderer is on the
/// channels of its node's layers unless its Mesh renderer sets <see cref="MeshRendererSettings.LightChannels"/>.
/// </summary>
public static class LightChannels
{
    public const uint All = uint.MaxValue;

    /// <summary>The channels of what has no Mesh renderer: terrain, vegetation, water and particles stay on layer 0.</summary>
    public const uint Default = 1;

    /// <summary>The channels the renderer on <paramref name="node"/> is on.</summary>
    public static uint Of(Node node) => node.Components?.MeshRenderer?.LightChannels
        ?? (node.LayerMask == 0 ? All : node.LayerMask);
}

/// <summary>The environment and the sun of one frame, flattened for the renderer's passes.</summary>
internal readonly record struct FrameLighting(
    Vector3 SunDirection, Vector3 SunColor, Vector3 SkyZenith, Vector3 SkyHorizon, Vector3 GroundColor, float ShadowDistance,
    float CloudCoverage, float CloudDensity, float CloudAltitude, float CloudThickness, Vector2 WindVelocity, bool CumulusClouds)
{
    public uint SunChannels { get; init; } = LightChannels.All;
    public uint SunShadowChannels { get; init; } = LightChannels.All;

    public static FrameLighting From(in Lighting environment, in DirectionalLight sun) => new(
        sun.Direction, sun.Color, environment.SkyZenith, environment.SkyHorizon, environment.GroundColor, environment.ShadowDistance,
        environment.CloudCoverage, environment.CloudDensity, environment.CloudAltitude, environment.CloudThickness,
        environment.WindVelocity, environment.CumulusClouds)
    {
        SunChannels = sun.Channels,
        SunShadowChannels = sun.ShadowChannels,
    };
}

/// <summary>
/// The sun as the renderer draws it in one frame: gathered from the scene's directional light node, or <see cref="None"/>.
/// </summary>
/// <param name="Direction">Direction the light travels, from the sun towards the scene.</param>
/// <param name="Color">Linear RGB colour multiplied by intensity.</param>
public readonly record struct DirectionalLight(Vector3 Direction, Vector3 Color)
{
    /// <summary>No sun: black light shining straight down, so shadow setup still has a direction.</summary>
    public static DirectionalLight None { get; } = new(-Vector3.UnitY, Vector3.Zero);

    /// <summary>Light channels it shines on and, separately, those that cast shadows from it.</summary>
    public uint Channels { get; init; } = LightChannels.All;
    public uint ShadowChannels { get; init; } = LightChannels.All;
}

/// <summary>
/// A point light as the renderer draws it in one frame, in world space; scenes author it as a node with
/// <see cref="PointLightSettings"/>. Its contribution fades to zero at <paramref name="Range"/>.
/// </summary>
/// <param name="Color">Linear RGB colour multiplied by intensity.</param>
/// <param name="Cookie">Optional cube map that tints the light by the direction it leaves in, e.g. a gobo; multiplies <paramref name="Color"/>.</param>
public readonly record struct PointLight(Vector3 Position, Vector3 Color, float Range = 10f, CubeTexture? Cookie = null)
{
    public LightShadow Shadow { get; init; }
    /// <summary>Light channels it shines on and, separately, those that cast shadows from it.</summary>
    public uint Channels { get; init; } = LightChannels.All;
    public uint ShadowChannels { get; init; } = LightChannels.All;
    /// <summary>Share of the light that volumetric fog scatters.</summary>
    public float FogScattering { get; init; } = 1;
    /// <summary>Angular shape of the light around <see cref="ProfileDirection"/>, its horizontal angle 0 along <see cref="ProfileAxis"/>.</summary>
    public LightProfile? Profile { get; init; }
    public Vector3 ProfileDirection { get; init; } = -Vector3.UnitY;
    public Vector3 ProfileAxis { get; init; } = Vector3.UnitX;
}

/// <summary>
/// A spot light as the renderer draws it in one frame; scenes author it as a node with <see cref="SpotLightSettings"/>.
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
    Vector3 Position, Vector3 Direction, Vector3 Color, float Range = 10f, float InnerAngle = 0.35f, float OuterAngle = 0.6f,
    Texture? Cookie = null)
{
    public LightShadow Shadow { get; init; }
    /// <summary>Light channels it shines on and, separately, those that cast shadows from it.</summary>
    public uint Channels { get; init; } = LightChannels.All;
    public uint ShadowChannels { get; init; } = LightChannels.All;
    /// <summary>Share of the light that volumetric fog scatters.</summary>
    public float FogScattering { get; init; } = 1;
    /// <summary>Angular shape of the light around <see cref="Direction"/>, its horizontal angle 0 along <see cref="ProfileAxis"/>.</summary>
    public LightProfile? Profile { get; init; }
    public Vector3 ProfileAxis { get; init; } = Vector3.UnitX;
}

/// <summary>
/// An area light as the renderer draws it in one frame; scenes author it as a node with <see cref="AreaLightSettings"/>.
/// Rectangular area light, shaded with linearly transformed cosines so it gives soft highlights and wide diffuse
/// light. It faces along <c>cross(Right, Up)</c> and can also draw a glowing quad.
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
    bool TwoSided = false, Texture? Image = null)
{
    /// <summary>Draw the emitting plane in addition to lighting the scene.</summary>
    public bool ShowPlane { get; init; } = true;
    public LightShadow Shadow { get; init; }
    /// <summary>Light channels it shines on and, separately, those that cast shadows from it.</summary>
    public uint Channels { get; init; } = LightChannels.All;
    public uint ShadowChannels { get; init; } = LightChannels.All;
}

/// <summary>A light that shines from the node's position in every direction. Colour and range are here; the position is the node's.</summary>
public sealed record PointLightSettings
{
    /// <summary>Linear RGB colour, multiplied by <see cref="Intensity"/>.</summary>
    public Vector3 Color { get; init; } = Vector3.One;
    public float Intensity { get; init; } = 1;
    /// <summary>Distance in metres at which the light fades to zero.</summary>
    public float Range { get; init; } = 10;
    /// <summary>Draw a shadow map while the light is among the strongest <see cref="SceneRendering.PointShadowBudget"/>.</summary>
    public bool CastShadows { get; init; }
    public PointShadowResolution ShadowResolution { get; init; } = PointShadowResolution.Medium;
    /// <summary>Multiplier for receiver normal offset and slope bias.</summary>
    public float ShadowBias { get; init; } = 1;
    /// <summary>Extra multiplier for the part of the offset along the surface normal.</summary>
    public float ShadowNormalBias { get; init; } = 1;
    /// <summary>Radius of the light source in metres: shadows soften with the distance from the object that casts them. 0 keeps a narrow edge.</summary>
    public float ShadowSoftness { get; init; }
    /// <summary>Surfaces closer to the light than this cast no shadow, such as the lamp around it. At most a tenth of the range.</summary>
    public float ShadowNearPlane { get; init; } = 0.05f;
    /// <summary>
    /// How much of this light volumetric fog scatters: 1 is what its strength gives, 0 leaves it out of the fog at no cost.
    /// With <see cref="CastShadows"/> the beam stops at what stands in it, see <see cref="VolumetricFogSettings.BeamQuality"/>.
    /// </summary>
    public float FogScattering { get; init; } = 1;
    /// <summary>Optional cube map of six image keys (+X, -X, +Y, -Y, +Z, -Z) joined by ';' that tints the light by direction.</summary>
    public string? Cookie { get; init; }
    /// <summary>Photometric file (<c>.ies</c>) that gives the light the angular shape of a real lamp, by asset key or one of <see cref="LightProfile.BuiltInKeys"/>.</summary>
    public string? Profile { get; init; }
    /// <summary>Take the light's strength from <see cref="Profile"/>: <see cref="Intensity"/> then multiplies its candela values.</summary>
    public bool UseProfileIntensity { get; init; }
    /// <summary>Renderers the light shines on: those with a light channel in common. Everything by default.</summary>
    public uint Channels { get; init; } = LightChannels.All;
    /// <summary>Renderers that cast a shadow from this light: those with a light channel in common. Everything by default.</summary>
    public uint ShadowChannels { get; init; } = LightChannels.All;
}

/// <summary>A cone of light from the node's position along the node's forward axis (local -Z).</summary>
public sealed record SpotLightSettings
{
    public Vector3 Color { get; init; } = Vector3.One;
    public float Intensity { get; init; } = 1;
    public float Range { get; init; } = 10;
    /// <summary>Half-angle in radians of the fully lit core.</summary>
    public float InnerAngle { get; init; } = 0.35f;
    /// <summary>Half-angle in radians where the light ends, below pi/2.</summary>
    public float OuterAngle { get; init; } = 0.6f;
    /// <summary>Draw a shadow map while the light is among the strongest <see cref="SceneRendering.SpotShadowBudget"/>.</summary>
    public bool CastShadows { get; init; }
    /// <summary>Largest size of the shadow map. It halves at two ranges from the camera and again at four.</summary>
    public PointShadowResolution ShadowResolution { get; init; } = PointShadowResolution.Medium;
    /// <summary>Multiplier for receiver normal offset and slope bias.</summary>
    public float ShadowBias { get; init; } = 1;
    /// <summary>Extra multiplier for the part of the offset along the surface normal.</summary>
    public float ShadowNormalBias { get; init; } = 1;
    /// <summary>Radius of the light source in metres: shadows soften with the distance from the object that casts them. 0 keeps a narrow edge.</summary>
    public float ShadowSoftness { get; init; } = 0.05f;
    /// <summary>Surfaces closer to the light than this cast no shadow, such as the lamp around it. At most a tenth of the range.</summary>
    public float ShadowNearPlane { get; init; } = 0.05f;
    /// <summary>
    /// How much of this light volumetric fog scatters: 1 is what its strength gives, 0 leaves it out of the fog at no cost.
    /// With <see cref="CastShadows"/> the beam stops at what stands in it, see <see cref="VolumetricFogSettings.BeamQuality"/>.
    /// </summary>
    public float FogScattering { get; init; } = 1;
    /// <summary>Optional image key projected through the cone like a slide projector.</summary>
    public string? Cookie { get; init; }
    /// <summary>Photometric file (<c>.ies</c>) that gives the light the angular shape of a real lamp, by asset key or one of <see cref="LightProfile.BuiltInKeys"/>.</summary>
    public string? Profile { get; init; }
    /// <summary>Take the light's strength from <see cref="Profile"/>: <see cref="Intensity"/> then multiplies its candela values.</summary>
    public bool UseProfileIntensity { get; init; }
    /// <summary>Renderers the light shines on: those with a light channel in common. Everything by default.</summary>
    public uint Channels { get; init; } = LightChannels.All;
    /// <summary>Renderers that cast a shadow from this light: those with a light channel in common. Everything by default.</summary>
    public uint ShadowChannels { get; init; } = LightChannels.All;
}

/// <summary>
/// A glowing rectangle centred on the node that emits along the node's forward axis (local -Z). Its width runs along
/// local -X, so a picture on it reads correctly to someone facing the light, and its height along local +Y.
/// </summary>
public sealed record AreaLightSettings
{
    public Vector3 Color { get; init; } = Vector3.One;
    public float Intensity { get; init; } = 1;
    public float Range { get; init; } = 10;
    /// <summary>Width and height of the rectangle in metres.</summary>
    public Vector2 Size { get; init; } = Vector2.One;
    /// <summary>Emits from both faces instead of only the front one.</summary>
    public bool TwoSided { get; init; }
    /// <summary>Draw the glowing rectangle. Hiding it preserves the light, highlights and image projection.</summary>
    public bool ShowPlane { get; init; } = true;
    /// <summary>
    /// Draw a shadow map from the centre of the rectangle while the light is among the strongest
    /// <see cref="SceneRendering.SpotShadowBudget"/>. It covers 65 degrees to each side of the front face.
    /// </summary>
    public bool CastShadows { get; init; }
    /// <summary>Largest size of the shadow map. It halves at two ranges from the camera and again at four.</summary>
    public PointShadowResolution ShadowResolution { get; init; } = PointShadowResolution.Medium;
    /// <summary>Multiplier for receiver normal offset and slope bias.</summary>
    public float ShadowBias { get; init; } = 1;
    /// <summary>Extra multiplier for the part of the offset along the surface normal.</summary>
    public float ShadowNormalBias { get; init; } = 1;
    /// <summary>Softness as a multiple of <see cref="Size"/>: 1 matches the rectangle, 0 keeps a narrow edge.</summary>
    public float ShadowSoftness { get; init; } = 1;
    /// <summary>Surfaces closer to the light than this cast no shadow, such as the lamp around it. At most a tenth of the range.</summary>
    public float ShadowNearPlane { get; init; } = 0.05f;
    /// <summary>Optional image key the rectangle shows and emits.</summary>
    public string? Image { get; init; }
    /// <summary>Renderers the light shines on: those with a light channel in common. Everything by default.</summary>
    public uint Channels { get; init; } = LightChannels.All;
    /// <summary>Renderers that cast a shadow from this light: those with a light channel in common. Everything by default.</summary>
    public uint ShadowChannels { get; init; } = LightChannels.All;
}

/// <summary>
/// The sun: parallel light along the node's forward axis (local -Z), whatever the node's position. One directional
/// light drives the sun of a scene, the first in tree order; the others are ignored.
/// </summary>
public sealed record DirectionalLightSettings
{
    public Vector3 Color { get; init; } = Vector3.One;
    public float Intensity { get; init; } = 1;
    /// <summary>Renderers the light shines on: those with a light channel in common. Everything by default.</summary>
    public uint Channels { get; init; } = LightChannels.All;
    /// <summary>Renderers that cast a shadow from this light: those with a light channel in common. Everything by default.</summary>
    public uint ShadowChannels { get; init; } = LightChannels.All;

    /// <summary>The warm midday sun new scenes start with.</summary>
    public static DirectionalLightSettings Daylight { get; } = new() { Color = new(1f, 0.95f, 0.85f), Intensity = 4.5f };

    /// <summary>The direction new scenes' sun shines in: from high up, behind the left shoulder of the default camera.</summary>
    public static Vector3 DefaultDirection { get; } = new(-0.7f, -1f, 0.35f);
}

public enum LightType { Directional, Point, Spot, Area }

/// <summary>
/// The runtime half of a node's light component: what a script reaches through <c>App.GetLight(node)</c>. It reads and
/// writes the component settings on the node and holds the textures resolved from their keys. Position and direction
/// come from the node's transform: move or rotate the node to move or aim the light.
/// </summary>
public sealed class Light
{
    internal Light(Node node) => Node = node;

    public Node Node { get; }

    public LightType Type => Node.Components switch
    {
        { DirectionalLight: not null } => LightType.Directional,
        { PointLight: not null } => LightType.Point,
        { SpotLight: not null } => LightType.Spot,
        _ => LightType.Area,
    };

    /// <summary>Linear RGB colour of the light, multiplied by <see cref="Intensity"/>.</summary>
    public Vector3 Color
    {
        get => Node.Components switch
        {
            { DirectionalLight: { } sun } => sun.Color,
            { PointLight: { } point } => point.Color,
            { SpotLight: { } spot } => spot.Color,
            { AreaLight: { } area } => area.Color,
            _ => default,
        };
        set => Update(sun => sun with { Color = value }, point => point with { Color = value },
            spot => spot with { Color = value }, area => area with { Color = value });
    }

    public float Intensity
    {
        get => Node.Components switch
        {
            { DirectionalLight: { } sun } => sun.Intensity,
            { PointLight: { } point } => point.Intensity,
            { SpotLight: { } spot } => spot.Intensity,
            { AreaLight: { } area } => area.Intensity,
            _ => 0,
        };
        set => Update(sun => sun with { Intensity = value }, point => point with { Intensity = value },
            spot => spot with { Intensity = value }, area => area with { Intensity = value });
    }

    /// <summary>Whether the area light draws its emitting plane. Other light types have no plane and ignore writes.</summary>
    public bool ShowPlane
    {
        get => Node.Components?.AreaLight?.ShowPlane == true;
        set
        {
            if (Node.Components is { AreaLight: { } area } components && area.ShowPlane != value)
                Node.Components = components with { AreaLight = area with { ShowPlane = value } };
        }
    }

    /// <summary>Whether the light casts shadows from a shadow map. The sun always does and ignores writes.</summary>
    public bool CastShadows
    {
        get => Node.Components switch
        {
            { DirectionalLight: not null } => true,
            { PointLight: { } point } => point.CastShadows,
            { SpotLight: { } spot } => spot.CastShadows,
            { AreaLight: { } area } => area.CastShadows,
            _ => false,
        };
        set => Update(sun => sun, point => point with { CastShadows = value },
            spot => spot with { CastShadows = value }, area => area with { CastShadows = value });
    }

    /// <summary>
    /// Shadow softness: the radius of a point or spot light's source in metres, or a multiple of an area light's size.
    /// The sun has none and ignores writes.
    /// </summary>
    public float ShadowSoftness
    {
        get => Node.Components switch
        {
            { PointLight: { } point } => point.ShadowSoftness,
            { SpotLight: { } spot } => spot.ShadowSoftness,
            { AreaLight: { } area } => area.ShadowSoftness,
            _ => 0,
        };
        set => Update(sun => sun, point => point with { ShadowSoftness = value },
            spot => spot with { ShadowSoftness = value }, area => area with { ShadowSoftness = value });
    }

    /// <summary>
    /// How much of a point or spot light volumetric fog scatters: 1 is what its strength gives, 0 leaves it out of the
    /// fog. Area and directional lights read 0 and 1 and ignore writes.
    /// </summary>
    public float FogScattering
    {
        get => Node.Components switch
        {
            { DirectionalLight: not null } => 1,
            { PointLight: { } point } => point.FogScattering,
            { SpotLight: { } spot } => spot.FogScattering,
            _ => 0,
        };
        set => Update(sun => sun, point => point with { FogScattering = value },
            spot => spot with { FogScattering = value }, area => area);
    }

    /// <summary>
    /// The light channels it shines on, one bit per layer: renderers that share none stay dark to it. Direct light, fog,
    /// reflection captures and bakes all follow it.
    /// </summary>
    public uint Channels
    {
        get => Node.Components switch
        {
            { DirectionalLight: { } sun } => sun.Channels,
            { PointLight: { } point } => point.Channels,
            { SpotLight: { } spot } => spot.Channels,
            { AreaLight: { } area } => area.Channels,
            _ => LightChannels.All,
        };
        set => Update(sun => sun with { Channels = value }, point => point with { Channels = value },
            spot => spot with { Channels = value }, area => area with { Channels = value });
    }

    /// <summary>The light channels whose renderers cast shadows from it, whatever <see cref="Channels"/> says.</summary>
    public uint ShadowChannels
    {
        get => Node.Components switch
        {
            { DirectionalLight: { } sun } => sun.ShadowChannels,
            { PointLight: { } point } => point.ShadowChannels,
            { SpotLight: { } spot } => spot.ShadowChannels,
            { AreaLight: { } area } => area.ShadowChannels,
            _ => LightChannels.All,
        };
        set => Update(sun => sun with { ShadowChannels = value }, point => point with { ShadowChannels = value },
            spot => spot with { ShadowChannels = value }, area => area with { ShadowChannels = value });
    }

    /// <summary>
    /// Whether the strength comes from <see cref="Profile"/>, with <see cref="Intensity"/> multiplying its candela
    /// values. Area and directional lights have no profile and ignore writes.
    /// </summary>
    public bool UseProfileIntensity
    {
        get => Node.Components switch
        {
            { PointLight: { } point } => point.UseProfileIntensity,
            { SpotLight: { } spot } => spot.UseProfileIntensity,
            _ => false,
        };
        set => Update(sun => sun, point => point with { UseProfileIntensity = value },
            spot => spot with { UseProfileIntensity = value }, area => area);
    }

    private LightProfile? _profile;
    private string? _profileKey;

    /// <summary>
    /// The angular shape of a point or spot light. Loading resolves it from the settings key; a script can assign its
    /// own, such as one from <c>App.LoadLightProfile</c>, <see cref="LightProfile.Parse"/> or
    /// <see cref="LightProfile.Create"/>. Null shines evenly. Area and directional lights ignore it.
    /// </summary>
    public LightProfile? Profile
    {
        get => _profile;
        set => (_profile, _profileKey) = (value, ProfileKey);
    }

    private string? ProfileKey => Node.Components switch
    {
        { PointLight: { } point } => point.Profile,
        { SpotLight: { } spot } => spot.Profile,
        _ => null,
    };

    /// <summary>World position of the light: the node's.</summary>
    public Vector3 Position => Node.WorldMatrix.Translation;

    /// <summary>Unit direction the light travels: the node's forward axis (local -Z) in world space.</summary>
    public Vector3 Direction => LightGather.Forward(Node.WorldMatrix);

    private Texture? _cookie;
    private CubeTexture? _cubeCookie;

    /// <summary>The spot light's cookie or the area light's image. Loading resolves it from the settings key; a script can assign its own.</summary>
    public Texture? Cookie
    {
        get => _cookie;
        set
        {
            _cookie = value;
            ResolvedKey = TextureKey;
        }
    }

    /// <summary>The point light's cube cookie. Loading resolves it from the settings key; a script can assign its own.</summary>
    public CubeTexture? CubeCookie
    {
        get => _cubeCookie;
        set
        {
            _cubeCookie = value;
            ResolvedKey = TextureKey;
        }
    }

    /// <summary>The settings key the textures were resolved for; a different key in the settings resolves them again.</summary>
    internal string? ResolvedKey { get; private set; }

    internal string? TextureKey => Node.Components switch
    {
        { PointLight: { } point } => point.Cookie,
        { SpotLight: { } spot } => spot.Cookie,
        { AreaLight: { } area } => area.Image,
        _ => null,
    };

    /// <summary>Resolves the profile and the textures again when their keys in the settings changed since the last time.</summary>
    internal void Refresh(Scene scene)
    {
        RefreshProfile(scene.ResolveSceneProfile);
        Refresh(scene.ResolveSceneTexture, scene.ResolveSceneCube);
    }

    private void RefreshProfile(Func<string, LightProfile?>? resolve)
    {
        var key = ProfileKey;
        if (key == _profileKey) return;
        var builtIn = key is not null && LightProfile.IsBuiltIn(key);
        if (key is { Length: > 0 } && resolve is null && !builtIn) return;
        _profileKey = key;
        _profile = null;
        if (key is not { Length: > 0 }) return;
        try
        {
            _profile = builtIn ? LightProfile.BuiltIn(key) : resolve!(key);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException)
        {
            Log.Warning($"'{Node.Name}' shines without its profile '{key}': {error.Message}");
        }
    }

    internal void Refresh(Func<string, bool, Texture?>? resolveTexture, Func<string, CubeTexture?>? resolveCube)
    {
        var key = TextureKey;
        if (key == ResolvedKey) return;
        var point = Type == LightType.Point;
        if (key is not null && (point ? resolveCube is null : resolveTexture is null)) return;
        _cookie = key is null || point ? null : resolveTexture!(key, false);
        _cubeCookie = key is null || !point ? null : resolveCube!(key);
        ResolvedKey = key;
    }

    private void Update(Func<DirectionalLightSettings, DirectionalLightSettings> sun, Func<PointLightSettings, PointLightSettings> point,
        Func<SpotLightSettings, SpotLightSettings> spot, Func<AreaLightSettings, AreaLightSettings> area)
    {
        if (Node.Components is not { } components) return;
        Node.Components = components switch
        {
            { DirectionalLight: { } value } => components with { DirectionalLight = sun(value) },
            { PointLight: { } value } => components with { PointLight = point(value) },
            { SpotLight: { } value } => components with { SpotLight = spot(value) },
            { AreaLight: { } value } => components with { AreaLight = area(value) },
            _ => components,
        };
    }
}

/// <summary>
/// The lights of one frame, gathered from the light components of the visible nodes: the per-frame arrays the renderer
/// draws. Point, spot and area lights together are limited to <see cref="Renderer.MaxLights"/>; the rest are ignored.
/// </summary>
internal sealed class LightGather
{
    public List<PointLight> Points { get; } = [];
    public List<SpotLight> Spots { get; } = [];
    public List<RectLight> Rects { get; } = [];
    public DirectionalLight? Sun { get; set; }

    public void Clear()
    {
        Points.Clear();
        Spots.Clear();
        Rects.Clear();
        Sun = null;
    }

    /// <summary>Adds the lights of <paramref name="scene"/>; the sun only from a scene that may drive it, and only the first one.</summary>
    public void Add(Scene scene, bool sun)
    {
        Add(scene, scene.Root, sun);
        foreach (var flame in scene.Flames)
            if (flame.LightIntensity > 0) Points.Add(flame.CreateLight());
    }

    private void Add(Scene scene, Node node, bool sun)
    {
        if (!node.Visible) return;
        if (node.Components is { } components)
        {
            var world = node.WorldMatrix;
            var runtime = node.Runtime.Light;
            runtime?.Refresh(scene);
            if (components.DirectionalLight is { } directional && sun && Sun is null)
                Sun = new DirectionalLight(Forward(world), directional.Color * directional.Intensity)
                {
                    Channels = directional.Channels, ShadowChannels = directional.ShadowChannels,
                };
            if (components.PointLight is { } point)
                Points.Add(new PointLight(world.Translation, point.Color * Strength(point.Intensity, point.UseProfileIntensity, runtime!),
                    point.Range, runtime!.CubeCookie)
                {
                    Channels = point.Channels, ShadowChannels = point.ShadowChannels, FogScattering = point.FogScattering,
                    Profile = runtime.Profile, ProfileDirection = Forward(world), ProfileAxis = Right(world),
                    Shadow = new(point.CastShadows, point.ShadowResolution, point.ShadowBias, point.ShadowNormalBias,
                        point.ShadowSoftness, point.ShadowNearPlane),
                });
            if (components.SpotLight is { } spot)
                Spots.Add(new SpotLight(world.Translation, Forward(world),
                    spot.Color * Strength(spot.Intensity, spot.UseProfileIntensity, runtime!), spot.Range,
                    spot.InnerAngle, spot.OuterAngle, runtime!.Cookie)
                {
                    Channels = spot.Channels, ShadowChannels = spot.ShadowChannels, FogScattering = spot.FogScattering,
                    Profile = runtime.Profile, ProfileAxis = Right(world),
                    Shadow = new(spot.CastShadows, spot.ShadowResolution, spot.ShadowBias, spot.ShadowNormalBias,
                        spot.ShadowSoftness, spot.ShadowNearPlane),
                });
            if (components.AreaLight is { } area)
            {
                var (right, up) = AreaAxes(world, area.Size);
                Rects.Add(new RectLight(world.Translation, right, up, area.Color, area.Intensity, area.Range, area.TwoSided,
                    runtime!.Cookie)
                {
                    ShowPlane = area.ShowPlane,
                    Channels = area.Channels, ShadowChannels = area.ShadowChannels,
                    Shadow = new(area.CastShadows, area.ShadowResolution, area.ShadowBias, area.ShadowNormalBias,
                        area.ShadowSoftness, area.ShadowNearPlane),
                });
            }
        }
        foreach (var child in node.Children) Add(scene, child, sun);
    }

    /// <summary>Brightness of a point or spot light: its intensity, times the candela of its profile when it asks for them.</summary>
    internal static float Strength(float intensity, bool fromProfile, Light light) =>
        fromProfile && light.Profile is { } profile ? intensity * profile.MaxCandela : intensity;

    /// <summary>The node's local +X in world space, unit length: the horizontal angle 0 of a light profile.</summary>
    public static Vector3 Right(in Matrix4x4 world)
    {
        var right = new Vector3(world.M11, world.M12, world.M13);
        return right.LengthSquared() > 1e-12f ? Vector3.Normalize(right) : Vector3.UnitX;
    }

    /// <summary>The node's forward axis (local -Z) in world space, unit length; straight down for a degenerate matrix.</summary>
    public static Vector3 Forward(in Matrix4x4 world)
    {
        var forward = -new Vector3(world.M31, world.M32, world.M33);
        return forward.LengthSquared() > 1e-12f ? Vector3.Normalize(forward) : -Vector3.UnitY;
    }

    /// <summary>The rectangle's half extents: width along local -X, height along local +Y, scaled by <paramref name="size"/> and not by the node.</summary>
    public static (Vector3 Right, Vector3 Up) AreaAxes(in Matrix4x4 world, Vector2 size)
    {
        var x = new Vector3(world.M11, world.M12, world.M13);
        var y = new Vector3(world.M21, world.M22, world.M23);
        x = x.LengthSquared() > 1e-12f ? Vector3.Normalize(x) : Vector3.UnitX;
        y = y.LengthSquared() > 1e-12f ? Vector3.Normalize(y) : Vector3.UnitY;
        return (-x * (size.X * 0.5f), y * (size.Y * 0.5f));
    }
}
