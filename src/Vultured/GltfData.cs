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
    IReadOnlyList<AnimationClip> Animations);

/// <param name="Parent">Index of the parent node, or -1 for a root.</param>
/// <param name="Mesh">Index into <see cref="ImportedModel.Meshes"/>, or -1.</param>
/// <param name="Skin">Index into <see cref="ImportedModel.Skins"/>, or -1.</param>
public sealed record ImportedNode(
    string Name, Vector3 Translation, Quaternion Rotation, Vector3 Scale,
    int Parent, IReadOnlyList<int> Children, int Mesh, int Skin)
{
    public IReadOnlyList<float> MorphWeights { get; init; } = [];
}

/// <summary>A model mesh with one triangle submesh per material assignment.</summary>
public sealed record ImportedMesh(string Name, IReadOnlyList<ImportedPrimitive> Primitives);

/// <param name="Material">Index into <see cref="ImportedModel.Materials"/>, or -1 for the default material.</param>
public sealed record ImportedPrimitive(MeshData Data, int Material)
{
    public IReadOnlyList<ImportedMorphTarget> MorphTargets { get; init; } = [];
    public Aabb Bounds => Aabb.FromVertices(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(Data.Vertices));
}

public sealed record ImportedMorphTarget(Vector3[] Positions, Vector3[] Normals, Vector3[] Tangents);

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
}

/// <summary>Indices into the imported images, or -1 for an absent map.</summary>
public sealed record ImportedLayerMaps(
    int ClearCoat, int ClearCoatRoughness, int ClearCoatNormal, int SheenColor, int SheenRoughness,
    int Anisotropy, int Transmission, int Thickness, int Iridescence, int IridescenceThickness);

/// <summary>Encoded image file bytes (PNG, JPEG, ...), exactly as stored in the glTF.</summary>
public sealed record ImportedImage(string Name, byte[] Content);

/// <param name="Joints">Node indices of the joints, in the order vertices refer to them.</param>
/// <param name="InverseBindMatrices">One per joint, in System.Numerics row-vector convention.</param>
public sealed record ImportedSkin(string Name, IReadOnlyList<int> Joints, IReadOnlyList<Matrix4x4> InverseBindMatrices);
