using System.Numerics;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>
/// The settings of a material that an instance can set for itself; everything else follows its parent. Each single
/// flag has the name of the <see cref="SurfaceSettings"/> property it stands for.
/// </summary>
[Flags]
public enum MaterialProperties : long
{
    None = 0,
    Graph = 1L << 0,
    BaseColor = 1L << 1,
    Metallic = 1L << 2,
    Roughness = 1L << 3,
    AlphaCutoff = 1L << 4,
    AlphaMode = 1L << 5,
    NormalStrength = 1L << 6,
    OcclusionStrength = 1L << 7,
    EmissiveColor = 1L << 8,
    Albedo = 1L << 9,
    NormalMap = 1L << 10,
    MetallicRoughnessMap = 1L << 11,
    OcclusionMap = 1L << 12,
    EmissiveMap = 1L << 13,
    Projection = 1L << 14,
    TriplanarScale = 1L << 15,
    TriplanarSharpness = 1L << 16,
    UvTiling = 1L << 17,
    UvOffset = 1L << 18,
    UvRotation = 1L << 19,
    UvScroll = 1L << 20,
    SeparateNormalUv = 1L << 21,
    NormalUvTiling = 1L << 22,
    NormalUvOffset = 1L << 23,
    NormalUvRotation = 1L << 24,
    NormalUvScroll = 1L << 25,
    HeightMap = 1L << 26,
    DisplacementMode = 1L << 27,
    HeightScale = 1L << 28,
    HeightMidLevel = 1L << 29,
    ParallaxDepthWrite = 1L << 30,
    MaxTessellationFactor = 1L << 31,
    ClearCoatNormalMap = 1L << 32,
    Layers = 1L << 33,
    ShadingModel = 1L << 34,
    ToonBands = 1L << 35,
    ToonRamp = 1L << 36,
    ToonShadowThreshold = 1L << 37,
    ToonSpecularStrength = 1L << 38,
    ToonRimStrength = 1L << 39,
    OutlineWidth = 1L << 40,
    OutlineColor = 1L << 41,
    VertexColors = 1L << 42,

    /// <summary>Every part of <c>Material.Uv</c>.</summary>
    Uv = UvTiling | UvOffset | UvRotation | UvScroll,
    /// <summary>Every part of <c>Material.NormalUv</c>.</summary>
    NormalUv = SeparateNormalUv | NormalUvTiling | NormalUvOffset | NormalUvRotation | NormalUvScroll,
    /// <summary>Every part of <c>Material.Displacement</c>.</summary>
    Displacement = DisplacementMode | HeightScale | HeightMidLevel | ParallaxDepthWrite | MaxTessellationFactor,
    /// <summary>The custom shader of <c>SurfaceSettings.Shader</c>.</summary>
    Shader = 1L << 43,
    /// <summary>Values of the custom shader's parameters. Each parameter follows the parent on its own.</summary>
    ShaderParameters = 1L << 44,
    All = (1L << 45) - 1,
}

/// <summary>The texture slots of a material that a node or a script can swap.</summary>
public enum MaterialMap : long
{
    Albedo = MaterialProperties.Albedo,
    /// <summary>Tangent-space normals, loaded with <c>normal: true</c>.</summary>
    NormalMap = MaterialProperties.NormalMap,
    /// <summary>G = roughness and B = metallic, loaded with <c>srgb: false</c>.</summary>
    MetallicRoughnessMap = MaterialProperties.MetallicRoughnessMap,
    /// <summary>Ambient occlusion in R, loaded with <c>srgb: false</c>.</summary>
    OcclusionMap = MaterialProperties.OcclusionMap,
    EmissiveMap = MaterialProperties.EmissiveMap,
}

/// <summary>
/// Values one Mesh Renderer draws in place of its material's, without a material of its own: null keeps the material's.
/// Nodes that share a mesh and a material still draw in one instanced call when only their numbers and colours differ;
/// a different texture takes a call of its own, shared by the nodes that swap in the same ones.
/// Set them with <c>App.SetMaterialOverrides</c> or <see cref="MeshRenderer.Overrides"/>.
/// </summary>
public sealed record MaterialOverrides
{
    internal static readonly MaterialOverrides Empty = new();

    public Vector4? BaseColor { get; init; }
    public Vector3? EmissiveColor { get; init; }
    public float? Metallic { get; init; }
    public float? Roughness { get; init; }
    public float? NormalStrength { get; init; }
    public float? OcclusionStrength { get; init; }
    /// <summary>With an <see cref="AlphaMode.Mask"/> material, pixels whose alpha is below this are not drawn.</summary>
    public float? AlphaCutoff { get; init; }
    public Vector2? UvTiling { get; init; }
    public Vector2? UvOffset { get; init; }
    /// <summary>Radians, counter-clockwise.</summary>
    public float? UvRotation { get; init; }
    /// <summary>Texture sizes per second.</summary>
    public Vector2? UvScroll { get; init; }

    /// <summary>Path of an image under <c>Assets/</c>, as the other map settings.</summary>
    public string? Albedo { get; init; }
    public string? NormalMap { get; init; }
    public string? MetallicRoughnessMap { get; init; }
    public string? OcclusionMap { get; init; }
    public string? EmissiveMap { get; init; }

    /// <summary>A texture a script holds, drawn in place of <see cref="Albedo"/>. The runtime textures are not saved.</summary>
    [JsonIgnore] public Texture? AlbedoTexture { get; init; }
    [JsonIgnore] public Texture? NormalTexture { get; init; }
    [JsonIgnore] public Texture? MetallicRoughnessTexture { get; init; }
    [JsonIgnore] public Texture? OcclusionTexture { get; init; }
    [JsonIgnore] public Texture? EmissiveTexture { get; init; }

    /// <summary>Values of the parameters of the material's custom shader, by name. See <c>App.SetShaderParameter</c>.</summary>
    public ShaderValues? ShaderParameters { get; init => field = value is { Count: > 0 } ? value : null; }

    [JsonIgnore] public bool IsEmpty => this == Empty;

    internal bool HasMaps => (Albedo ?? NormalMap ?? MetallicRoughnessMap ?? OcclusionMap ?? EmissiveMap) is not null
        || (AlbedoTexture ?? NormalTexture ?? MetallicRoughnessTexture ?? OcclusionTexture ?? EmissiveTexture) is not null;

    internal bool HasMapsOf(MaterialOverrides other) => ReferenceEquals(this, other)
        || (Albedo, NormalMap, MetallicRoughnessMap, OcclusionMap, EmissiveMap) == (other.Albedo, other.NormalMap, other.MetallicRoughnessMap, other.OcclusionMap, other.EmissiveMap)
        && ReferenceEquals(AlbedoTexture, other.AlbedoTexture) && ReferenceEquals(NormalTexture, other.NormalTexture)
        && ReferenceEquals(MetallicRoughnessTexture, other.MetallicRoughnessTexture) && ReferenceEquals(OcclusionTexture, other.OcclusionTexture)
        && ReferenceEquals(EmissiveTexture, other.EmissiveTexture);

    /// <summary>These overrides with <paramref name="texture"/> in <paramref name="map"/>; null goes back to the material's.</summary>
    public MaterialOverrides With(MaterialMap map, Texture? texture) => map switch
    {
        MaterialMap.Albedo => this with { AlbedoTexture = texture, Albedo = null },
        MaterialMap.NormalMap => this with { NormalTexture = texture, NormalMap = null },
        MaterialMap.MetallicRoughnessMap => this with { MetallicRoughnessTexture = texture, MetallicRoughnessMap = null },
        MaterialMap.OcclusionMap => this with { OcclusionTexture = texture, OcclusionMap = null },
        MaterialMap.EmissiveMap => this with { EmissiveTexture = texture, EmissiveMap = null },
        _ => throw new ArgumentOutOfRangeException(nameof(map)),
    };

    internal UvTransform Over(in UvTransform uv) => (UvTiling ?? UvOffset ?? UvScroll) is null && UvRotation is null ? uv : new()
    {
        Tiling = UvTiling ?? uv.Tiling, Offset = UvOffset ?? uv.Offset, Rotation = UvRotation ?? uv.Rotation, Scroll = UvScroll ?? uv.Scroll,
    };

    /// <summary>The surface with these overrides, runtime textures aside.</summary>
    internal SurfaceSettings Over(SurfaceSettings surface) => surface with
    {
        BaseColor = BaseColor ?? surface.BaseColor, EmissiveColor = EmissiveColor ?? surface.EmissiveColor,
        Metallic = Unit(Metallic) ?? surface.Metallic, Roughness = Unit(Roughness) ?? surface.Roughness,
        NormalStrength = NormalStrength ?? surface.NormalStrength, OcclusionStrength = OcclusionStrength ?? surface.OcclusionStrength,
        AlphaCutoff = AlphaCutoff ?? surface.AlphaCutoff,
        UvTiling = UvTiling ?? surface.UvTiling, UvOffset = UvOffset ?? surface.UvOffset,
        UvRotation = UvRotation ?? surface.UvRotation, UvScroll = UvScroll ?? surface.UvScroll,
        Albedo = Albedo ?? surface.Albedo, NormalMap = NormalMap ?? surface.NormalMap,
        MetallicRoughnessMap = MetallicRoughnessMap ?? surface.MetallicRoughnessMap,
        OcclusionMap = OcclusionMap ?? surface.OcclusionMap, EmissiveMap = EmissiveMap ?? surface.EmissiveMap,
        ShaderParameters = ShaderValues.Merge(ShaderParameters, surface.ShaderParameters),
    };

    internal static float? Unit(float? value) => value is { } set ? Math.Clamp(set, 0, 1) : null;
}

/// <summary>What a node draws once its material's parents and the node's own overrides are applied.</summary>
public readonly record struct MaterialValues
{
    public Vector4 BaseColor { get; init; }
    public Vector3 EmissiveColor { get; init; }
    public float Metallic { get; init; }
    public float Roughness { get; init; }
    public float NormalStrength { get; init; }
    public float OcclusionStrength { get; init; }
    public float AlphaCutoff { get; init; }
    public UvTransform Uv { get; init; }

    internal static MaterialValues Of(Material material, MaterialOverrides? overrides)
    {
        overrides ??= MaterialOverrides.Empty;
        return new()
        {
            BaseColor = overrides.BaseColor ?? material.BaseColor,
            EmissiveColor = overrides.EmissiveColor ?? material.EmissiveColor,
            Metallic = MaterialOverrides.Unit(overrides.Metallic) ?? material.Metallic,
            Roughness = MaterialOverrides.Unit(overrides.Roughness) ?? material.Roughness,
            NormalStrength = overrides.NormalStrength ?? material.NormalStrength,
            OcclusionStrength = overrides.OcclusionStrength ?? material.OcclusionStrength,
            AlphaCutoff = overrides.AlphaCutoff ?? material.AlphaCutoff,
            Uv = overrides.Over(material.Uv),
        };
    }
}
