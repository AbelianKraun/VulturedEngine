using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>Per-object data in the instance storage buffer. Must match ObjectData in common.glsl (std430, 320 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct ObjectData
{
    public Matrix4x4 Model;
    // Rows of NormalMatrix.Compute; the shader reads them as the columns of a mat3. W: 1 with a lightmap, 1 with dynamic
    // layers, the light channel bits.
    public Vector4 NormalRow0;
    public Vector4 NormalRow1;
    public Vector4 NormalRow2;

    public Matrix4x4 PreviousModel;
    public Vector4 Displacement;
    public Vector4 PreviousDisplacement;
    public TextureMapping Mapping;
    public SurfaceConstants Surface;

    public static ObjectData From(in Matrix4x4 model) => From(model, model);

    public static ObjectData From(in Matrix4x4 model, in Matrix4x4 previousModel)
    {
        var normal = NormalMatrix.Compute(model);
        return new ObjectData
        {
            Model = model,
            PreviousModel = previousModel,
            Mapping = TextureMapping.Identity,
            NormalRow0 = new Vector4(normal.M11, normal.M12, normal.M13, 0),
            NormalRow1 = new Vector4(normal.M21, normal.M22, normal.M23, 0),
            NormalRow2 = new Vector4(normal.M31, normal.M32, normal.M33, BitConverter.UInt32BitsToSingle(LightChannels.All)),
        };
    }
}

/// <summary>
/// The material values that may differ between the objects of one draw, as the shaders read them: the last three
/// vectors of ObjectData in common.glsl, and the first three of its Object push constants for custom shaders.
/// </summary>
/// <param name="Factors">Metallic, roughness, normal map strength (0 without a map), alpha cutoff (0 = none).</param>
/// <param name="Emissive">RGB = emissive colour, A = occlusion strength.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct SurfaceConstants(Vector4 BaseColor, Vector4 Factors, Vector4 Emissive)
{
    public static SurfaceConstants For(in RenderItem item)
    {
        var values = item.Values;
        return new(values.BaseColor,
            new(values.Metallic, values.Roughness, item.NormalMap is null ? 0 : values.NormalStrength,
                item.Material.AlphaMode == AlphaMode.Mask ? values.AlphaCutoff : 0),
            new(values.EmissiveColor, values.OcclusionStrength));
    }
}

/// <summary>A run of consecutive items drawn with one instanced call.</summary>
/// <param name="Representative">The first item; its mesh and material apply to every instance.</param>
/// <param name="FirstInstance">Index of the first instance's <see cref="ObjectData"/> in the storage buffer.</param>
internal readonly record struct DrawBatch<T>(T Representative, int FirstInstance, int InstanceCount);

internal static class DrawBatching
{
    /// <summary>
    /// Groups consecutive items for which <paramref name="sameDraw"/> holds into batches, in order.
    /// Non-adjacent duplicates stay separate, so the caller's draw order (e.g. back to front) is kept.
    /// </summary>
    /// <param name="firstInstance">Storage buffer index of <paramref name="items"/>[0].</param>
    public static void Build<T>(
        ReadOnlySpan<T> items, Func<T, T, bool> sameDraw, List<DrawBatch<T>> batches, int firstInstance)
    {
        var start = 0;
        for (var i = 1; i <= items.Length; i++)
        {
            if (i < items.Length && sameDraw(items[start], items[i])) continue;
            batches.Add(new DrawBatch<T>(items[start], firstInstance + start, i - start));
            start = i;
        }
    }

    public static bool SameMeshAndMaterial(RenderItem a, RenderItem b) =>
        ReferenceEquals(a.Mesh, b.Mesh) && a.Lod == b.Lod && ReferenceEquals(a.Material, b.Material) && ReferenceEquals(a.Skin, b.Skin) && ReferenceEquals(a.Morph, b.Morph)
        && a.LayerMask == b.LayerMask && ReferenceEquals(a.MirrorNode, b.MirrorNode) && ReferenceEquals(a.Lightmap, b.Lightmap)
        && ReferenceEquals(a.Layers, b.Layers) && ReferenceEquals(a.Textures, b.Textures)
        && (a.Material is not CustomMaterial || SameValues(a, b) && ReferenceEquals(a.Parameters, b.Parameters));

    /// <summary>Why <see cref="SameMeshAndMaterial"/> keeps two items that follow each other apart, for people; null when it does not.</summary>
    public static string? SplitReason(in RenderItem a, in RenderItem b) =>
        SameMeshAndMaterial(a, b) ? null
        : !ReferenceEquals(a.Mesh, b.Mesh) ? "another mesh"
        : a.Lod != b.Lod ? "another level of detail"
        : !ReferenceEquals(a.Material, b.Material) ? "another material"
        : !ReferenceEquals(a.Skin, b.Skin) || !ReferenceEquals(a.Morph, b.Morph) ? "a pose of its own"
        : a.LayerMask != b.LayerMask ? "other layers"
        : !ReferenceEquals(a.MirrorNode, b.MirrorNode) ? "a mirror"
        : !ReferenceEquals(a.Lightmap, b.Lightmap) ? "another lightmap"
        : !ReferenceEquals(a.Layers, b.Layers) ? "dynamic layers of its own"
        : !ReferenceEquals(a.Textures, b.Textures) ? "textures of its own"
        : "values of its own for a custom shader";

    /// <summary>A custom shader's own code reads the values as push constants, one set per draw.</summary>
    private static bool SameValues(in RenderItem a, in RenderItem b) =>
        ReferenceEquals(a.Source, b.Source) && ReferenceEquals(a.Overrides, b.Overrides) || a.Values == b.Values && a.Toon == b.Toon && a.Outline == b.Outline;
}
