using System.Numerics;

namespace Vultured;

/// <summary>Imported model hierarchy, geometry, surfaces and animation on the CPU.</summary>
/// <param name="Nodes">Every node of the file, indexed by glTF node index.</param>
/// <param name="Roots">Indices of the default scene's root nodes.</param>
/// <param name="Meshes">Triangle meshes, indexed by glTF mesh index.</param>
public sealed record ImportedModel(
    string Name,
    IReadOnlyList<ImportedNode> Nodes,
    IReadOnlyList<int> Roots,
    IReadOnlyList<ImportedMesh> Meshes,
    IReadOnlyList<ImportedMaterial> Materials,
    IReadOnlyList<ImportedImage> Images,
    IReadOnlyList<ImportedSkin> Skins,
    IReadOnlyList<AnimationClip> Animations)
{
    /// <summary>Names of the file's material variants (KHR_materials_variants).</summary>
    public IReadOnlyList<string> Variants { get; init; } = [];
    public IReadOnlyList<ImportedCamera> Cameras { get; init; } = [];
    public IReadOnlyList<ImportedLight> Lights { get; init; } = [];
    /// <summary>What the importer left out or approximated.</summary>
    public IReadOnlyList<ModelNote> Notes { get; init; } = [];
    /// <summary>What the file is compressed with, such as "Draco geometry". Empty for an imported asset, which no longer is.</summary>
    public IReadOnlyList<string> Compression { get; init; } = [];
    /// <summary>The settings this model was imported with, or null for the file as it is.</summary>
    public ModelImportSettings? Settings { get; init; }
    /// <summary>Which bones are those of a person, from the import settings. Null leaves it to their names.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HumanoidAvatar? Avatar { get; init; }
    /// <summary>The sprite rig whose bones and clips these are, or null for a model with meshes.</summary>
    internal SpriteRigAsset? SpriteRig { get; init; }
}

/// <param name="Parent">Index of the parent node, or -1 for a root.</param>
/// <param name="Mesh">Index into <see cref="ImportedModel.Meshes"/>, or -1.</param>
/// <param name="Skin">Index into <see cref="ImportedModel.Skins"/>, or -1.</param>
public sealed record ImportedNode(
    string Name, Vector3 Translation, Quaternion Rotation, Vector3 Scale,
    int Parent, IReadOnlyList<int> Children, int Mesh, int Skin)
{
    public IReadOnlyList<float> MorphWeights { get; init; } = [];
    /// <summary>Index into <see cref="ImportedModel.Cameras"/>, or -1.</summary>
    public int Camera { get; init; } = -1;
    /// <summary>Index into <see cref="ImportedModel.Lights"/>, or -1.</summary>
    public int Light { get; init; } = -1;
}

/// <summary>A camera that looks along its node's -Z axis.</summary>
/// <param name="FieldOfView">Vertical, in radians; 0 for an orthographic camera.</param>
/// <param name="OrthographicSize">Half the height an orthographic camera sees, in meters.</param>
public sealed record ImportedCamera(string Name, float FieldOfView, float OrthographicSize, float Near, float Far);

/// <summary>A light of KHR_lights_punctual, which shines along its node's -Z axis.</summary>
/// <param name="Intensity">Lux for a directional light, candela for the others.</param>
/// <param name="Range">In meters; 0 when the file sets none.</param>
/// <param name="InnerAngle">Angle in radians from the axis to where a spot light starts to fade.</param>
public sealed record ImportedLight(string Name, LightType Type, Vector3 Color, float Intensity, float Range, float InnerAngle, float OuterAngle);

/// <summary>A model mesh with one triangle submesh per material assignment.</summary>
public sealed record ImportedMesh(string Name, IReadOnlyList<ImportedPrimitive> Primitives);

/// <param name="Material">Index into <see cref="ImportedModel.Materials"/>, or -1 for the default material.</param>
public sealed record ImportedPrimitive(MeshData Data, int Material)
{
    /// <summary>The shapes the geometry can take, which <see cref="Data"/> carries.</summary>
    public IReadOnlyList<ImportedMorphTarget> MorphTargets
    {
        get => Data.MorphTargets;
        // Other primitives may hold the same geometry with other targets.
        init => Data = ReferenceEquals(value, Data.MorphTargets) || value.Count == 0 && Data.MorphTargets.Count == 0 ? Data : Data.WithMorphTargets(value);
    }
    /// <summary>The material of each of <see cref="ImportedModel.Variants"/>, or -1 where a variant keeps <see cref="Material"/>. Empty without variants.</summary>
    public IReadOnlyList<int> VariantMaterials { get; init; } = [];

    /// <summary>The material index a variant shows, or the primitive's own for null and unknown names.</summary>
    internal int MaterialFor(ImportedModel model, string? variant)
    {
        for (var index = 0; variant is not null && index < Math.Min(model.Variants.Count, VariantMaterials.Count); index++)
            if (model.Variants[index] == variant && VariantMaterials[index] >= 0) return VariantMaterials[index];
        return Material;
    }

    public Aabb Bounds => Aabb.FromVertices(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Data.Vertices));
}

/// <summary>
/// A shape that a mesh can take: how far each vertex moves and how its normal and tangent change with the target at 1. An
/// empty array leaves them alone.
/// </summary>
public sealed record ImportedMorphTarget(Vector3[] Positions, Vector3[] Normals, Vector3[] Tangents)
{
    /// <summary>What scripts, clips and the editor call it. Empty numbers it.</summary>
    public string Name { get; init; } = "";
}

/// <summary>
/// A material as factors plus indices into <see cref="ImportedModel.Images"/> (-1 for none).
/// A null factor means the glTF file does not set it and the Vultured default applies.
/// </summary>
public sealed record ImportedMaterial(
    string Name,
    Vector4 BaseColor,
    int BaseColorImage,
    int NormalImage,
    int MetallicRoughnessImage,
    int OcclusionImage,
    int EmissiveImage,
    float? Metallic,
    float? Roughness,
    float? OcclusionStrength,
    Vector3? EmissiveColor,
    AlphaMode AlphaMode,
    float AlphaCutoff)
{
    public MaterialLayers Layers { get; init; } = MaterialLayers.Default;
    public ImportedLayerMaps? LayerMaps { get; init; }
    /// <summary>KHR_texture_transform of the base colour map, or of the first map that has one; it applies to every map.</summary>
    public UvTransform Uv { get; init; } = UvTransform.Identity;
    /// <summary>The normal map's own transform when it differs from <see cref="Uv"/>.</summary>
    public UvTransform? NormalUv { get; init; }
    /// <summary>How strongly the normal map bends the light, or null when the file does not say, which is 1.</summary>
    public float? NormalStrength { get; init; }
    /// <summary>The filter and wrap mode of the base color map, or of the first map without one; null for the engine's own.</summary>
    public TextureSampling? Sampling { get; init; }
    /// <summary>The project material drawn instead of this one, from the import settings.</summary>
    public string? Asset { get; init; }
}

/// <summary>Indices into the imported images, or -1 for an absent map.</summary>
public sealed record ImportedLayerMaps(
    int ClearCoat, int ClearCoatRoughness, int ClearCoatNormal, int SheenColor, int SheenRoughness,
    int Anisotropy, int Transmission, int Thickness, int Iridescence, int IridescenceThickness);

/// <summary>Encoded image file bytes (PNG, JPEG, WebP, KTX2, ...), exactly as stored in the glTF.</summary>
public sealed record ImportedImage(string Name, byte[] Content)
{
    /// <summary>Opens <see cref="Content"/> again in its cooked file, from any thread; null when it is only in memory.</summary>
    internal Func<Stream>? Reopen { get; init; }
}

/// <param name="Joints">Node indices of the joints, in the order vertices refer to them.</param>
/// <param name="InverseBindMatrices">One per joint, in System.Numerics row-vector convention.</param>
public sealed record ImportedSkin(string Name, IReadOnlyList<int> Joints, IReadOnlyList<Matrix4x4> InverseBindMatrices);
