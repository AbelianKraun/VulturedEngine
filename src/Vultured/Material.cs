using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// Lit or toon surface with an albedo texture tinted by a colour,
/// with an optional normal map. Create it through <see cref="Renderer.CreateMaterial"/>; dispose it to give its
/// descriptor set back once nothing draws with it any more (the renderer waits for frames in flight).
/// An instance from <c>App.CreateMaterialInstance</c> follows its <see cref="Parent"/> in every property it has not set.
/// </summary>
public class Material : IDisposable
{
    /// <summary>What the instance buffer carries per object, so materials that differ only here share a draw call.</summary>
    private const MaterialProperties PerObject = MaterialProperties.BaseColor | MaterialProperties.EmissiveColor
        | MaterialProperties.Metallic | MaterialProperties.Roughness | MaterialProperties.NormalStrength
        | MaterialProperties.OcclusionStrength | MaterialProperties.AlphaCutoff | MaterialProperties.Uv | MaterialProperties.NormalUv
        | MaterialProperties.TriplanarScale | MaterialProperties.TriplanarSharpness | MaterialProperties.VertexColors
        | MaterialProperties.Albedo | MaterialProperties.NormalMap | MaterialProperties.MetallicRoughnessMap
        | MaterialProperties.OcclusionMap | MaterialProperties.EmissiveMap;

    private static int _instances;

    private readonly Action<DescriptorSet>? _release;
    private DescriptorSet _set;
    private MaterialMaps _maps;
    private int _textureVersion;
    private bool _disposed;

    /// <summary>The material this one is an instance of, or null.</summary>
    public Material? Parent { get; }
    /// <summary>The properties an instance has set for itself; always none for a material without a <see cref="Parent"/>.</summary>
    public MaterialProperties Overridden { get; private set; }

    /// <summary>Makes an instance follow its parent again in <paramref name="properties"/>.</summary>
    /// <exception cref="InvalidOperationException">The material has no parent.</exception>
    public void Revert(MaterialProperties properties = MaterialProperties.All)
    {
        if (Parent is null) throw new InvalidOperationException("Only a material instance has a parent to follow.");
        Overridden &= ~properties;
        _maps = _maps.Without(properties);
    }

    private Material? Follows(MaterialProperties property) => (Overridden & property) == 0 ? Parent : null;

    private void Own(MaterialProperties property)
    {
        if (Parent is not null) Overridden |= property;
    }

    public Texture Albedo { get => Follows(MaterialProperties.Albedo)?.Albedo ?? field; private set; }
    public Texture? NormalMap { get => Follows(MaterialProperties.NormalMap) is { } parent ? parent.NormalMap : field; private set; }
    public Vector4 BaseColor
    {
        get => Follows(MaterialProperties.BaseColor)?.BaseColor ?? field;
        set { field = value; Own(MaterialProperties.BaseColor); }
    }
    public Texture? HeightMap { get => Follows(MaterialProperties.HeightMap) is { } parent ? parent.HeightMap : field; internal set; }
    public DisplacementSettings Displacement
    {
        get => Follows(MaterialProperties.Displacement) is { } parent ? parent.Displacement : field;
        set { field = value; Own(MaterialProperties.Displacement); }
    } = DisplacementSettings.Default;
    /// <summary>Tiling, offset, rotation and scroll of every map's texture coordinates, or of the triplanar planes'.</summary>
    public UvTransform Uv
    {
        get => Parent is null || (Overridden & MaterialProperties.Uv) == MaterialProperties.Uv ? field
            : Follows(MaterialProperties.Uv) is { } parent ? parent.Uv : Over(field, Parent.Uv);
        set { field = value; Own(MaterialProperties.Uv); }
    } = UvTransform.Identity;
    /// <summary>A separate transform for the normal map, applied to the mesh's UVs instead of <see cref="Uv"/>; null shares <see cref="Uv"/>.</summary>
    public UvTransform? NormalUv
    {
        get => Follows(MaterialProperties.NormalUv) is { } parent ? parent.NormalUv : field;
        set { field = value; Own(MaterialProperties.NormalUv); }
    }
    /// <summary>
    /// Reads the maps at the mesh's UVs or projects them from three sides. A triplanar material takes no height relief,
    /// and custom shaders and surface graphs keep the mesh's UVs.
    /// </summary>
    public TextureProjection Projection
    {
        get => Follows(MaterialProperties.Projection)?.Projection ?? field;
        set { field = value; Own(MaterialProperties.Projection); }
    }
    /// <summary>Size in metres of one tile of a triplanar projection.</summary>
    public float TriplanarScale
    {
        get => Follows(MaterialProperties.TriplanarScale)?.TriplanarScale ?? field;
        set { field = value; Own(MaterialProperties.TriplanarScale); }
    } = TextureMapping.DefaultScale;
    /// <summary>How narrow the blend between the triplanar planes is, from 1 (wide) to 64 (almost a hard edge).</summary>
    public float TriplanarSharpness
    {
        get => Follows(MaterialProperties.TriplanarSharpness)?.TriplanarSharpness ?? field;
        set { field = value; Own(MaterialProperties.TriplanarSharpness); }
    } = TextureMapping.DefaultSharpness;
    /// <summary>
    /// Multiplies the mesh's vertex colours and alpha into the albedo. Turn it off for a mesh whose colours hold other data.
    /// Custom shaders and surface graphs do not read them.
    /// </summary>
    public bool VertexColors
    {
        get => Follows(MaterialProperties.VertexColors)?.VertexColors ?? field;
        set { field = value; Own(MaterialProperties.VertexColors); }
    } = true;
    public MaterialLayers Layers
    {
        get => Follows(MaterialProperties.Layers)?.Layers ?? field;
        set { field = value; Own(MaterialProperties.Layers); }
    } = MaterialLayers.Default;
    public MaterialLayerMaps? LayerMaps
    {
        get => Follows(MaterialProperties.ClearCoatNormalMap) is { } parent ? parent.LayerMaps : field;
        internal set;
    }
    public ShadingModel ShadingModel
    {
        get => Follows(MaterialProperties.ShadingModel)?.ShadingModel ?? field;
        set { field = value; Own(MaterialProperties.ShadingModel); }
    }
    public int ToonBands
    {
        get => Follows(MaterialProperties.ToonBands)?.ToonBands ?? field;
        set { field = value; Own(MaterialProperties.ToonBands); }
    } = 3;
    public Texture? ToonRamp { get => Follows(MaterialProperties.ToonRamp) is { } parent ? parent.ToonRamp : field; internal set; }
    public float ToonShadowThreshold
    {
        get => Follows(MaterialProperties.ToonShadowThreshold)?.ToonShadowThreshold ?? field;
        set { field = value; Own(MaterialProperties.ToonShadowThreshold); }
    } = 0.5f;
    public float ToonSpecularStrength
    {
        get => Follows(MaterialProperties.ToonSpecularStrength)?.ToonSpecularStrength ?? field;
        set { field = value; Own(MaterialProperties.ToonSpecularStrength); }
    } = 0.25f;
    public float ToonRimStrength
    {
        get => Follows(MaterialProperties.ToonRimStrength)?.ToonRimStrength ?? field;
        set { field = value; Own(MaterialProperties.ToonRimStrength); }
    } = 0.3f;
    public Vector3 OutlineColor
    {
        get => Follows(MaterialProperties.OutlineColor)?.OutlineColor ?? field;
        set { field = value; Own(MaterialProperties.OutlineColor); }
    } = new(0.009f, 0.006f, 0.02f);
    public float OutlineWidth
    {
        get => Follows(MaterialProperties.OutlineWidth)?.OutlineWidth ?? field;
        set { field = value; Own(MaterialProperties.OutlineWidth); }
    }

    /// <summary>
    /// The values of the material's custom shader, by the names it declares; null for a material without one. Setting one on
    /// an instance overrides its parent's until <see cref="ShaderParameters.Reset"/>.
    /// </summary>
    public virtual ShaderParameters? Parameters => Parent?.Parameters is { } parent ? field ??= new(parent) : null;

    /// <summary>0 for dielectrics such as plastic or stone, 1 for metals.</summary>
    public float Metallic
    {
        get => Follows(MaterialProperties.Metallic)?.Metallic ?? field;
        set { field = Math.Clamp(value, 0f, 1f); Own(MaterialProperties.Metallic); }
    }

    /// <summary>0 for a mirror-like surface, 1 for a fully matte one.</summary>
    public float Roughness
    {
        get => Follows(MaterialProperties.Roughness)?.Roughness ?? field;
        set { field = Math.Clamp(value, 0f, 1f); Own(MaterialProperties.Roughness); }
    } = 0.5f;

    /// <summary>
    /// How the alpha of the albedo texture and base colour is used. An instance of a custom shader or surface graph
    /// keeps its parent's.
    /// </summary>
    public AlphaMode AlphaMode
    {
        get => Follows(MaterialProperties.AlphaMode)?.AlphaMode ?? field;
        set { field = value; Own(MaterialProperties.AlphaMode); }
    } = AlphaMode.Opaque;

    /// <summary>With <see cref="AlphaMode.Mask"/>, pixels whose alpha is below this are not drawn.</summary>
    public float AlphaCutoff
    {
        get => Follows(MaterialProperties.AlphaCutoff)?.AlphaCutoff ?? field;
        set { field = value; Own(MaterialProperties.AlphaCutoff); }
    } = 0.5f;

    /// <summary>Scales the normal map's bumps. Ignored without a normal map.</summary>
    public float NormalStrength
    {
        get => Follows(MaterialProperties.NormalStrength)?.NormalStrength ?? field;
        set { field = value; Own(MaterialProperties.NormalStrength); }
    } = 1f;

    /// <summary>Linear light the surface emits, multiplied by the emissive texture. Zero means no glow; values above 1 feed bloom.</summary>
    public Vector3 EmissiveColor
    {
        get => Follows(MaterialProperties.EmissiveColor)?.EmissiveColor ?? field;
        set { field = value; Own(MaterialProperties.EmissiveColor); }
    }

    /// <summary>0 ignores the occlusion texture, 1 applies it fully. It darkens ambient light only.</summary>
    public float OcclusionStrength
    {
        get => Follows(MaterialProperties.OcclusionStrength)?.OcclusionStrength ?? field;
        set { field = value; Own(MaterialProperties.OcclusionStrength); }
    } = 1f;

    internal Texture? MetallicRoughnessMap
    {
        get => Follows(MaterialProperties.MetallicRoughnessMap) is { } parent ? parent.MetallicRoughnessMap : field;
        set;
    }
    internal Texture? EmissiveMap { get => Follows(MaterialProperties.EmissiveMap) is { } parent ? parent.EmissiveMap : field; set; }

    /// <summary>The maps the material was made with that have no property every kind of material fills in, for an export.</summary>
    internal (Texture? MetallicRoughness, Texture? Occlusion, Texture? Emissive) GivenMaps { get; init; }

    internal Material Root => Parent?.Root ?? this;
    internal DescriptorSet DescriptorSet => Root._set;
    /// <summary>Grows when <see cref="DescriptorSet"/> is replaced, so what was copied from it is copied again.</summary>
    internal int TextureVersion => Root._textureVersion;
    /// <summary>The textures drawn in place of those in <see cref="DescriptorSet"/>, from this material and its parents.</summary>
    internal MaterialMaps Maps => Parent is null ? _maps : _maps.Over(Parent.Maps);
    /// <summary>
    /// The material whose pipeline, draw order and constants this one uses: an instance that sets only per-object values
    /// draws with its parent's, in the same instanced call.
    /// </summary>
    internal Material DrawMaterial => Parent is null || (Overridden & ~PerObject) != 0 && Root is not CustomMaterial ? this : Parent.DrawMaterial;
    internal Func<DescriptorSet, Texture, DescriptorSet>? ReplaceAlbedo { get; init; }
    internal ViewBinding? ViewImage { get => Parent is null ? field : Parent.ViewImage; init; }
    internal ulong SortKey => DescriptorSet.Handle;
    /// <summary>Tells the instances of one material apart in the draw order; 0 without a parent.</summary>
    internal int InstanceId { get; }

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
        _set = descriptorSet;
        _release = release;
    }

    /// <summary>An instance of <paramref name="parent"/>, which has to outlive it.</summary>
    internal Material(Material parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ObjectDisposedException.ThrowIf(parent._disposed, parent);
        Parent = parent;
        InstanceId = Interlocked.Increment(ref _instances);
        Albedo = null!; // Read only once the instance owns it.
    }

    internal void SetAlbedo(Texture texture)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(texture);
        if (Parent is not null)
        {
            SetMap(MaterialProperties.Albedo, texture);
            return;
        }
        if (ReferenceEquals(Albedo, texture)) return;
        var replace = ReplaceAlbedo ?? throw new InvalidOperationException("This material does not support albedo replacement.");
        var previous = DescriptorSet;
        _set = replace(previous, texture);
        _textureVersion++;
        Albedo = texture;
        _release?.Invoke(previous);
    }

    /// <summary>Draws with another descriptor set of the same textures and gives the old one back.</summary>
    internal void ReplaceSet(DescriptorSet set)
    {
        var previous = _set;
        _set = set;
        _textureVersion++;
        _release?.Invoke(previous);
    }

    /// <summary>Draws <paramref name="texture"/> in <paramref name="map"/>; null draws the slot's neutral texture.</summary>
    internal void SetMap(MaterialProperties map, Texture? texture)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        switch (map)
        {
            case MaterialProperties.Albedo: Albedo = texture ?? throw new ArgumentNullException(nameof(texture)); break;
            case MaterialProperties.NormalMap: NormalMap = texture; break;
            case MaterialProperties.MetallicRoughnessMap: MetallicRoughnessMap = texture; break;
            case MaterialProperties.OcclusionMap: break;
            case MaterialProperties.EmissiveMap: EmissiveMap = texture; break;
            case MaterialProperties.HeightMap: HeightMap = texture; break;
            case MaterialProperties.ToonRamp: ToonRamp = texture; break;
            case MaterialProperties.ClearCoatNormalMap: LayerMaps = (Root.LayerMaps ?? new()) with { ClearCoatNormal = texture }; break;
            default: throw new ArgumentOutOfRangeException(nameof(map));
        }
        _maps = _maps.With(map, texture);
        Own(map);
    }

    /// <summary>Sets only the <paramref name="parts"/> of <see cref="Uv"/>, leaving the others to the parent.</summary>
    internal void SetUv(in UvTransform uv, MaterialProperties parts)
    {
        var owned = Overridden;
        Uv = uv;
        if (Parent is not null) Overridden = owned | parts & MaterialProperties.Uv;
    }

    private UvTransform Over(in UvTransform own, in UvTransform parent) => new()
    {
        Tiling = (Overridden & MaterialProperties.UvTiling) != 0 ? own.Tiling : parent.Tiling,
        Offset = (Overridden & MaterialProperties.UvOffset) != 0 ? own.Offset : parent.Offset,
        Rotation = (Overridden & MaterialProperties.UvRotation) != 0 ? own.Rotation : parent.Rotation,
        Scroll = (Overridden & MaterialProperties.UvScroll) != 0 ? own.Scroll : parent.Scroll,
    };

    public virtual void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (Parent is not null) return;
        if (ViewImage is { } view)
        {
            foreach (var set in view.Sets) _release?.Invoke(set);
        }
        else _release?.Invoke(DescriptorSet);
    }
}

/// <summary>
/// The texture slots drawn from something other than a material's own descriptor set. A slot in <paramref name="Replaced"/>
/// without a texture draws the neutral one.
/// </summary>
internal readonly record struct MaterialMaps(MaterialProperties Replaced, Texture? Albedo, Texture? Normal, Texture? MetallicRoughness,
    Texture? Occlusion, Texture? Emissive, Texture? Height, Texture? ToonRamp, Texture? ClearCoatNormal)
{
    public bool Replaces(MaterialProperties map) => (Replaced & map) != 0;

    public MaterialMaps With(MaterialProperties map, Texture? texture)
    {
        var maps = map switch
        {
            MaterialProperties.Albedo => this with { Albedo = texture },
            MaterialProperties.NormalMap => this with { Normal = texture },
            MaterialProperties.MetallicRoughnessMap => this with { MetallicRoughness = texture },
            MaterialProperties.OcclusionMap => this with { Occlusion = texture },
            MaterialProperties.EmissiveMap => this with { Emissive = texture },
            MaterialProperties.HeightMap => this with { Height = texture },
            MaterialProperties.ToonRamp => this with { ToonRamp = texture },
            MaterialProperties.ClearCoatNormalMap => this with { ClearCoatNormal = texture },
            _ => throw new ArgumentOutOfRangeException(nameof(map)),
        };
        return maps with { Replaced = Replaced | map };
    }

    /// <summary>These maps, and those of <paramref name="under"/> in the slots left.</summary>
    public MaterialMaps Over(in MaterialMaps under) => Replaced == 0 ? under : new(Replaced | under.Replaced,
        Replaces(MaterialProperties.Albedo) ? Albedo : under.Albedo,
        Replaces(MaterialProperties.NormalMap) ? Normal : under.Normal,
        Replaces(MaterialProperties.MetallicRoughnessMap) ? MetallicRoughness : under.MetallicRoughness,
        Replaces(MaterialProperties.OcclusionMap) ? Occlusion : under.Occlusion,
        Replaces(MaterialProperties.EmissiveMap) ? Emissive : under.Emissive,
        Replaces(MaterialProperties.HeightMap) ? Height : under.Height,
        Replaces(MaterialProperties.ToonRamp) ? ToonRamp : under.ToonRamp,
        Replaces(MaterialProperties.ClearCoatNormalMap) ? ClearCoatNormal : under.ClearCoatNormal);

    public MaterialMaps Without(MaterialProperties maps) => this with { Replaced = Replaced & ~maps };
}

/// <summary>A node's swapped textures, kept by its Mesh Renderer from frame to frame.</summary>
internal sealed class SwappedMaps(in MaterialMaps maps)
{
    public MaterialMaps Maps { get; } = maps;
}

/// <summary>The descriptor set of a material with some of its textures swapped, owned by the renderer.</summary>
internal sealed class SwappedTextures(DescriptorSet set, int version)
{
    public DescriptorSet Set { get; } = set;
    public int Version { get; } = version;
}

public readonly record struct RenderItem(Mesh Mesh, Material Material, Matrix4x4 Transform)
{
    internal Scene? BakeScene { get; init; }
    internal BakedLightmapDraw? Lightmap { get; init; }
    /// <summary>The node's Dynamic layers, which the renderer turns into <see cref="Layers"/>.</summary>
    internal DynamicLayerSurface? LayerSurface { get; init; }
    internal DynamicLayersDraw? Layers { get; init; }
    /// <summary>The material instance the values come from, when <see cref="Material"/> is the parent it draws with.</summary>
    internal Material? Source { get; init; }
    /// <summary>The node's own values over the material's.</summary>
    internal MaterialOverrides? Overrides { get; init; }
    /// <summary>The textures drawn in place of the material's, which the renderer turns into <see cref="Textures"/>.</summary>
    internal SwappedMaps? Swapped { get; init; }
    internal SwappedTextures? Textures { get; init; }
    /// <summary>The level of detail of <see cref="Mesh"/> to draw; 0 is the full mesh.</summary>
    internal int Lod { get; init; }
    internal int ShadowLod { get; init; }
    /// <summary>The item as the shadow maps draw it.</summary>
    internal RenderItem Shadow => ShadowLod == Lod ? this : this with { Lod = ShadowLod };
    /// <summary>The values of a custom shader that this item draws with; null for the engine's own shading.</summary>
    internal ShaderParameters? Parameters { get => field ?? Look.Parameters?.Drawn; init; }

    /// <summary>Where the values come from.</summary>
    private Material Look => Source ?? Material;
    internal MaterialValues Values => MaterialValues.Of(Look, Overrides);
    /// <summary>The toon shading as the shaders read it. An instance of a custom shader draws with its parent but has its own.</summary>
    internal Vector4 Toon => new(ToonMath.Ramp(Look.ShadingModel, Look.ToonRamp is not null, Look.ToonBands),
        Math.Clamp(Look.ToonShadowThreshold, 0, 1), Math.Max(0, Look.ToonSpecularStrength), Math.Max(0, Look.ToonRimStrength));
    /// <summary>The colour of the outline, and its width in pixels.</summary>
    internal Vector4 Outline => new(Look.OutlineColor, ToonMath.Width(Look.OutlineWidth));
    internal Texture Albedo => Textures is not null && Swapped is { Maps: { Albedo: { } own } } ? own : Material.Albedo;
    internal Texture? NormalMap => Textures is not null && Swapped!.Maps.Replaces(MaterialProperties.NormalMap) ? Swapped.Maps.Normal : Material.NormalMap;
    internal Texture? MetallicRoughnessMap => Textures is not null && Swapped!.Maps.Replaces(MaterialProperties.MetallicRoughnessMap)
        ? Swapped.Maps.MetallicRoughness : Material.MetallicRoughnessMap;
    internal Texture? EmissiveMap => Textures is not null && Swapped!.Maps.Replaces(MaterialProperties.EmissiveMap) ? Swapped.Maps.Emissive : Material.EmissiveMap;
    internal DescriptorSet TextureSet => Textures?.Set ?? Material.DescriptorSet;
    /// <summary>Changes whenever <see cref="TextureSet"/> holds other textures, which its handle alone does not tell.</summary>
    internal (object, int) TextureSource => Textures is { } swapped ? (swapped, 0) : (Material.Root, Material.TextureVersion);
    internal TextureMapping Mapping(double seconds) => Renderer.Mapping(Source ?? Material, seconds, Overrides);
    internal Node? MirrorNode => MotionKey is Node { Mirror.Enabled: true } node ? node : null;
    /// <summary>A stable, unique reference used to track motion across frames. Scene nodes set it automatically.</summary>
    public object? MotionKey { get; init; }

    /// <summary>Optional pose that deforms the mesh before the item transform is applied.</summary>
    public SkinPose? Skin { get; init; }

    /// <summary>The weights of the mesh's morph targets, or null where the mesh keeps its own shape.</summary>
    internal MorphState? Morph { get; init; }

    /// <summary>Whether the frame makes vertices of its own for the item, posed by <see cref="Skin"/> and shaped by <see cref="Morph"/>.</summary>
    internal bool IsDeformed => Skin is not null || Morph is not null;
    internal DeformedMesh Deformed => new(Mesh, Skin, Morph);

    internal BoundingSphere WorldBounds
    {
        get
        {
            var reach = Morph?.Reach ?? 0;
            return Skin is null ? (Mesh.Bounds with { Radius = Mesh.Bounds.Radius + reach }).Transform(Transform)
                : (Mesh.Skin ?? throw new InvalidOperationException("The mesh has no skin weights."))
                    .Bounds.Evaluate(Skin.JointMatrices, Transform, reach);
        }
    }
    public uint LayerMask { get; init; } = 1;
    /// <summary>Light channels it is on; see <see cref="MeshRendererSettings.LightChannels"/>.</summary>
    public uint LightChannels { get; init; } = Vultured.LightChannels.All;
    /// <summary>Vulkan ray-query visibility bits. Zero excludes the instance.</summary>
    public byte RayMask { get; init; } = byte.MaxValue;
    /// <summary>Whether it shows the marks in the ground; see <see cref="MeshRendererSettings.GroundMarks"/>.</summary>
    public bool GroundMarks { get; init; }
}
