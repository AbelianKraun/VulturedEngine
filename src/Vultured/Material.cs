using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// Lit or toon surface with an albedo texture tinted by a colour,
/// with an optional normal map. Create it through <see cref="Renderer.CreateMaterial"/>; dispose it to give its
/// descriptor set back once nothing draws with it any more (the renderer waits for frames in flight).
/// </summary>
public class Material : IDisposable
{
    private readonly Action<DescriptorSet>? _release;
    private bool _disposed;

    private float _metallic;
    private float _roughness = 0.5f;

    public Texture Albedo { get; private set; }
    public Texture? NormalMap { get; }
    public Vector4 BaseColor { get; set; }
    public Texture? HeightMap { get; internal init; }
    public DisplacementSettings Displacement { get; set; } = DisplacementSettings.Default;
    /// <summary>Tiling, offset, rotation and scroll of every map's texture coordinates, or of the triplanar planes'.</summary>
    public UvTransform Uv { get; set; } = UvTransform.Identity;
    /// <summary>A separate transform for the normal map, applied to the mesh's UVs instead of <see cref="Uv"/>; null shares <see cref="Uv"/>.</summary>
    public UvTransform? NormalUv { get; set; }
    /// <summary>
    /// Reads the maps at the mesh's UVs or projects them from three sides. A triplanar material takes no height relief,
    /// and custom shaders and surface graphs keep the mesh's UVs.
    /// </summary>
    public TextureProjection Projection { get; set; }
    /// <summary>Size in metres of one tile of a triplanar projection.</summary>
    public float TriplanarScale { get; set; } = TextureMapping.DefaultScale;
    /// <summary>How narrow the blend between the triplanar planes is, from 1 (wide) to 64 (almost a hard edge).</summary>
    public float TriplanarSharpness { get; set; } = TextureMapping.DefaultSharpness;
    public MaterialLayers Layers { get; set; } = MaterialLayers.Default;
    public MaterialLayerMaps? LayerMaps { get; internal init; }
    public ShadingModel ShadingModel { get; set; }
    public int ToonBands { get; set; } = 3;
    public Texture? ToonRamp { get; internal init; }
    public float ToonShadowThreshold { get; set; } = 0.5f;
    public float ToonSpecularStrength { get; set; } = 0.25f;
    public float ToonRimStrength { get; set; } = 0.3f;
    public Vector3 OutlineColor { get; set; } = new(0.009f, 0.006f, 0.02f);
    public float OutlineWidth { get; set; }

    /// <summary>0 for dielectrics such as plastic or stone, 1 for metals.</summary>
    public float Metallic
    {
        get => _metallic;
        set => _metallic = Math.Clamp(value, 0f, 1f);
    }

    /// <summary>0 for a mirror-like surface, 1 for a fully matte one.</summary>
    public float Roughness
    {
        get => _roughness;
        set => _roughness = Math.Clamp(value, 0f, 1f);
    }

    /// <summary>How the alpha of the albedo texture and base colour is used.</summary>
    public AlphaMode AlphaMode { get; set; } = AlphaMode.Opaque;

    /// <summary>With <see cref="AlphaMode.Mask"/>, pixels whose alpha is below this are not drawn.</summary>
    public float AlphaCutoff { get; set; } = 0.5f;

    /// <summary>Scales the normal map's bumps. Ignored without a normal map.</summary>
    public float NormalStrength { get; set; } = 1f;

    /// <summary>Linear light the surface emits, multiplied by the emissive texture. Zero means no glow; values above 1 feed bloom.</summary>
    public Vector3 EmissiveColor { get; set; }

    /// <summary>0 ignores the occlusion texture, 1 applies it fully. It darkens ambient light only.</summary>
    public float OcclusionStrength { get; set; } = 1f;

    internal DescriptorSet DescriptorSet { get; private set; }
    internal Func<DescriptorSet, Texture, DescriptorSet>? ReplaceAlbedo { get; init; }
    internal Texture? MetallicRoughnessMap { get; init; }
    internal Texture? EmissiveMap { get; init; }
    internal ViewBinding? ViewImage { get; init; }
    internal ulong SortKey => DescriptorSet.Handle;

    internal sealed class ViewBinding(ViewTexture texture, DescriptorSet[] sets)
    {
        public ViewTexture Texture { get; } = texture;
        public DescriptorSet[] Sets { get; } = sets;
        public uint?[] Generations { get; } = new uint?[sets.Length];
    }

    internal Material(Texture albedo, Texture? normalMap, Vector4 baseColor, DescriptorSet descriptorSet,
        Action<DescriptorSet>? release = null)
    {
        Albedo = albedo;
        NormalMap = normalMap;
        BaseColor = baseColor;
        DescriptorSet = descriptorSet;
        _release = release;
    }

    internal void SetAlbedo(Texture texture)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(texture);
        if (ReferenceEquals(Albedo, texture)) return;
        var replace = ReplaceAlbedo ?? throw new InvalidOperationException("This material does not support albedo replacement.");
        var previous = DescriptorSet;
        DescriptorSet = replace(previous, texture);
        Albedo = texture;
        _release?.Invoke(previous);
    }

    public virtual void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (ViewImage is { } view)
        {
            foreach (var set in view.Sets) _release?.Invoke(set);
        }
        else _release?.Invoke(DescriptorSet);
    }
}

public readonly record struct RenderItem(Mesh Mesh, Material Material, Matrix4x4 Transform)
{
    internal Scene? BakeScene { get; init; }
    internal BakedLightmapDraw? Lightmap { get; init; }
    /// <summary>The node's Dynamic layers, which the renderer turns into <see cref="Layers"/>.</summary>
    internal DynamicLayerSurface? LayerSurface { get; init; }
    internal DynamicLayersDraw? Layers { get; init; }
    internal Node? MirrorNode => MotionKey is Node { Mirror.Enabled: true } node ? node : null;
    /// <summary>A stable, unique reference used to track motion across frames. Scene nodes set it automatically.</summary>
    public object? MotionKey { get; init; }

    /// <summary>Optional pose that deforms the mesh before the item transform is applied.</summary>
    public SkinPose? Skin { get; init; }

    internal BoundingSphere WorldBounds =>
        Skin is null ? Mesh.Bounds.Transform(Transform)
            : (Mesh.Skin ?? throw new InvalidOperationException("The mesh has no skin weights."))
                .Bounds.Evaluate(Skin.JointMatrices, Transform);
    public uint LayerMask { get; init; } = 1;
    /// <summary>Vulkan ray-query visibility bits. Zero excludes the instance.</summary>
    public byte RayMask { get; init; } = byte.MaxValue;
}
