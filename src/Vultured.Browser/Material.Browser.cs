using System.Numerics;
using Vultured.Player;

namespace Vultured;

/// <summary>
/// A shared surface material in the browser player. Every node that draws it sees a change on the next frame, as with
/// the desktop material, and an instance from <c>App.CreateMaterialInstance</c> follows its <see cref="Parent"/> in every
/// property it has not set. The maps keep the keys of the material asset; a script <see cref="Texture"/> set as
/// <see cref="AlbedoTexture"/> or <see cref="NormalTexture"/> replaces that map. <see cref="Albedo"/>,
/// <see cref="NormalMap"/> and <see cref="HeightMap"/> return the map as a <see cref="Texture"/>, as on desktop.
/// </summary>
public class Material
{
    private readonly Func<string, BuildAssetKind, Stream?>? _openTexture;
    private SurfaceSettings _surface;
    private SurfaceSettings? _resolved, _resolvedFrom, _resolvedParent;
    private Texture? _albedoMap;
    private Texture? _normalMap;
    private Texture? _heightMap;
    private Texture? _toonRamp;
    private Texture? _white;

    /// <param name="openTexture">Opens an image of the game package, for the getters of the asset's maps.</param>
    internal Material(SurfaceSettings surface, Func<string, BuildAssetKind, Stream?>? openTexture = null)
    {
        _surface = surface;
        _openTexture = openTexture;
    }

    /// <summary>
    /// The built-in or glTF material key this shared material was resolved from, whose glTF images the player draws with
    /// it; null for a material asset or a material a script made.
    /// </summary>
    internal string? Key { get => Parent is null ? field : Parent.Key; init; }

    /// <summary>An instance of <paramref name="parent"/>. <paramref name="surface"/> holds what a material asset overrides.</summary>
    internal Material(Material parent, SurfaceSettings? surface = null, Func<string, BuildAssetKind, Stream?>? openTexture = null)
    {
        ArgumentNullException.ThrowIfNull(parent);
        Parent = parent;
        _surface = surface ?? new();
        _openTexture = openTexture;
    }

    /// <summary>The material this one is an instance of, or null.</summary>
    public Material? Parent { get; }
    /// <summary>The properties an instance has set for itself; always none for a material without a <see cref="Parent"/>.</summary>
    public MaterialProperties Overridden => Parent is null ? MaterialProperties.None : _surface.Overridden;

    /// <summary>Makes an instance follow its parent again in <paramref name="properties"/>.</summary>
    /// <exception cref="InvalidOperationException">The material has no parent.</exception>
    public void Revert(MaterialProperties properties = MaterialProperties.All)
    {
        if (Parent is null) throw new InvalidOperationException("Only a material instance has a parent to follow.");
        _surface = _surface with { Overridden = _surface.Overridden & ~properties };
    }

    internal Material Root => Parent?.Root ?? this;

    /// <summary>The settings the renderer draws, including the map keys of the asset and what an instance takes from its parents.</summary>
    internal SurfaceSettings Surface
    {
        get
        {
            if (Parent is null) return _surface;
            var parent = Parent.Surface;
            if (_resolved is null || !ReferenceEquals(_resolvedFrom, _surface) || !ReferenceEquals(_resolvedParent, parent))
                (_resolvedFrom, _resolvedParent, _resolved) = (_surface, parent, _surface.Over(parent));
            return _resolved;
        }
    }

    /// <summary>Reads a shader asset of the game package; null when it is missing. Set by the browser player.</summary>
    internal static Func<string, ShaderAsset?>? ResolveShader { get; set; }
    /// <summary>Loads an image a shader parameter names. Set by the browser player.</summary>
    internal static Func<string, Texture?>? ResolveShaderTexture { get; set; }

    /// <summary>
    /// The values of the material's custom shader, by the names it declares; null for a material without one. Setting one on
    /// an instance overrides its parent's until <see cref="ShaderParameters.Reset"/>. The browser draws the shader with its
    /// WGSL twin.
    /// </summary>
    public ShaderParameters? Parameters
    {
        get
        {
            if (field is not null) return field;
            if (Follows(MaterialProperties.Shader) is { } parent)
            {
                if (parent.Parameters is not { } shared) return null;
                field = new(shared);
                field.Apply(_surface.ShaderParameters, ResolveShaderTexture);
            }
            else if (_surface.Shader is { } key && ResolveShader?.Invoke(key) is { } shader)
            {
                field = new(shader.Layout, editable: true);
                field.Apply(_surface.AllShaderParameters, ResolveShaderTexture);
            }
            return field;
        }
    }

    private void Write(SurfaceSettings surface, MaterialProperties property) =>
        _surface = Parent is null ? surface : surface with { Overridden = _surface.Overridden | property };

    private Material? Follows(MaterialProperties property) => (Overridden & property) == 0 ? Parent : null;

    /// <summary>Draws <paramref name="texture"/> in place of the asset's or the parent's.</summary>
    internal void SetMap(MaterialProperties map, Texture texture)
    {
        switch (map)
        {
            case MaterialProperties.Albedo: AlbedoTexture = texture; break;
            case MaterialProperties.NormalMap: NormalTexture = texture; break;
            case MaterialProperties.MetallicRoughnessMap: MetallicRoughnessTexture = texture; break;
            case MaterialProperties.OcclusionMap: OcclusionTexture = texture; break;
            case MaterialProperties.EmissiveMap: EmissiveTexture = texture; break;
            default: throw new ArgumentOutOfRangeException(nameof(map));
        }
        Write(Surface, map);
    }

    /// <summary>A runtime albedo that replaces the asset's map, set by <c>App.CreateMaterial</c> or <c>App.SetMaterialAlbedo</c>.</summary>
    internal Texture? AlbedoTexture { get => Follows(MaterialProperties.Albedo) is { } parent ? parent.AlbedoTexture : field; set; }

    /// <summary>A runtime normal map that replaces the asset's, set by <c>App.CreateMaterial</c>.</summary>
    internal Texture? NormalTexture { get => Follows(MaterialProperties.NormalMap) is { } parent ? parent.NormalTexture : field; set; }

    internal Texture? MetallicRoughnessTexture { get => Follows(MaterialProperties.MetallicRoughnessMap) is { } parent ? parent.MetallicRoughnessTexture : field; private set; }
    internal Texture? OcclusionTexture { get => Follows(MaterialProperties.OcclusionMap) is { } parent ? parent.OcclusionTexture : field; private set; }
    internal Texture? EmissiveTexture { get => Follows(MaterialProperties.EmissiveMap) is { } parent ? parent.EmissiveTexture : field; private set; }

    /// <summary>The height map given to <c>App.CreateMaterial</c>, which <see cref="Displacement"/> draws as parallax.</summary>
    internal Texture? HeightTexture { get => Follows(MaterialProperties.HeightMap) is { } parent ? parent.HeightTexture : field; init; }

    /// <summary>The view output a monitor material from <c>App.CreateViewMaterial</c> draws as its emission; null otherwise.</summary>
    internal ViewTexture? ViewOutput { get => Parent is null ? field : Parent.ViewOutput; init; }

    /// <summary>
    /// The albedo the material draws: the script's texture, else the asset's image, else a white texture, as on desktop.
    /// The material owns the textures it creates for the asset's images; each getter returns the same object every time.
    /// </summary>
    public Texture Albedo => Follows(MaterialProperties.Albedo)?.Albedo ?? AlbedoTexture ?? Map(Surface.Albedo, BuildAssetKind.Color, ref _albedoMap)
        ?? (_white ??= Texture.SolidColor(GraphicsDevice.Browser, Vector4.One));
    /// <summary>The normal map the material draws, from the script or the asset; null without one.</summary>
    public Texture? NormalMap => Follows(MaterialProperties.NormalMap) is { } parent ? parent.NormalMap
        : NormalTexture ?? Map(Surface.NormalMap, BuildAssetKind.Normal, ref _normalMap);
    /// <summary>The height map of the script or the asset; null without one.</summary>
    public Texture? HeightMap => Follows(MaterialProperties.HeightMap) is { } parent ? parent.HeightMap
        : HeightTexture ?? Map(Surface.HeightMap, BuildAssetKind.Linear, ref _heightMap);

    public Vector4 BaseColor { get => Surface.BaseColor; set => Write(Surface with { BaseColor = value }, MaterialProperties.BaseColor); }
    public float Metallic { get => Surface.Metallic; set => Write(Surface with { Metallic = Math.Clamp(value, 0, 1) }, MaterialProperties.Metallic); }
    public float Roughness { get => Surface.Roughness; set => Write(Surface with { Roughness = Math.Clamp(value, 0, 1) }, MaterialProperties.Roughness); }
    public AlphaMode AlphaMode { get => Surface.AlphaMode; set => Write(Surface with { AlphaMode = value }, MaterialProperties.AlphaMode); }
    public float AlphaCutoff { get => Surface.AlphaCutoff; set => Write(Surface with { AlphaCutoff = value }, MaterialProperties.AlphaCutoff); }
    public float NormalStrength { get => Surface.NormalStrength; set => Write(Surface with { NormalStrength = value }, MaterialProperties.NormalStrength); }
    public Vector3 EmissiveColor { get => Surface.EmissiveColor; set => Write(Surface with { EmissiveColor = value }, MaterialProperties.EmissiveColor); }
    public float OcclusionStrength { get => Surface.OcclusionStrength; set => Write(Surface with { OcclusionStrength = value }, MaterialProperties.OcclusionStrength); }

    /// <summary>
    /// Relief from <see cref="HeightMap"/>, as on desktop. The browser has no tessellation, so
    /// <see cref="DisplacementMode.Tessellation"/> draws as parallax, as on a desktop GPU without tessellation;
    /// <see cref="DisplacementSettings.ParallaxDepthWrite"/> and <see cref="DisplacementSettings.MaxTessellationFactor"/> change nothing.
    /// </summary>
    public DisplacementSettings Displacement
    {
        get => new()
        {
            Mode = Surface.DisplacementMode, HeightScale = Surface.HeightScale, MidLevel = Surface.HeightMidLevel,
            ParallaxDepthWrite = Surface.ParallaxDepthWrite, MaxTessellationFactor = Surface.MaxTessellationFactor,
        };
        set => Write(Surface with
        {
            DisplacementMode = value.Mode, HeightScale = value.HeightScale, HeightMidLevel = value.MidLevel,
            ParallaxDepthWrite = value.ParallaxDepthWrite, MaxTessellationFactor = value.MaxTessellationFactor,
        }, MaterialProperties.Displacement);
    }

    /// <summary>Tiling, offset, rotation and scroll of every map's texture coordinates, or of the triplanar planes'.</summary>
    public UvTransform Uv
    {
        get => Surface.BaseUv;
        set => Write(Surface with { UvTiling = value.Tiling, UvOffset = value.Offset, UvRotation = value.Rotation, UvScroll = value.Scroll }, MaterialProperties.Uv);
    }
    /// <summary>A separate transform for the normal map, applied to the mesh's UVs instead of <see cref="Uv"/>; null shares <see cref="Uv"/>.</summary>
    public UvTransform? NormalUv
    {
        get => Surface.OwnNormalUv;
        set => Write(value is { } own ? Surface with
        {
            SeparateNormalUv = true, NormalUvTiling = own.Tiling, NormalUvOffset = own.Offset,
            NormalUvRotation = own.Rotation, NormalUvScroll = own.Scroll,
        } : Surface with { SeparateNormalUv = false }, MaterialProperties.NormalUv);
    }
    /// <summary>
    /// Reads the maps at the mesh's UVs or projects them from three sides. A triplanar material takes no height relief,
    /// and surface graphs keep the mesh's UVs, as on desktop.
    /// </summary>
    public TextureProjection Projection { get => Surface.Projection; set => Write(Surface with { Projection = value }, MaterialProperties.Projection); }
    /// <summary>Size in metres of one tile of a triplanar projection.</summary>
    public float TriplanarScale { get => Surface.TriplanarScale; set => Write(Surface with { TriplanarScale = value }, MaterialProperties.TriplanarScale); }
    /// <summary>How narrow the blend between the triplanar planes is, from 1 (wide) to 64 (almost a hard edge).</summary>
    public float TriplanarSharpness { get => Surface.TriplanarSharpness; set => Write(Surface with { TriplanarSharpness = value }, MaterialProperties.TriplanarSharpness); }

    /// <summary>Multiplies the mesh's vertex colours and alpha into the albedo. Turn it off for a mesh whose colours hold other data.</summary>
    public bool VertexColors { get => Surface.VertexColors; set => Write(Surface with { VertexColors = value }, MaterialProperties.VertexColors); }

    /// <summary>
    /// The PBR layers. The browser draws the clear coat, the sheen and the index of refraction; anisotropy, transmission,
    /// iridescence, subsurface and double-sided lighting are kept but not drawn.
    /// </summary>
    public MaterialLayers Layers { get => Surface.Layers ?? MaterialLayers.Default; set => Write(Surface with { Layers = value }, MaterialProperties.Layers); }
    /// <summary>The layer maps of a glTF material on desktop; always null in the browser, which draws the layers' factors only.</summary>
    public MaterialLayerMaps? LayerMaps { get; internal init; }
    public ShadingModel ShadingModel { get => Surface.ShadingModel; set => Write(Surface with { ShadingModel = value }, MaterialProperties.ShadingModel); }
    public int ToonBands { get => Surface.ToonBands; set => Write(Surface with { ToonBands = value }, MaterialProperties.ToonBands); }
    /// <summary>The asset's toon ramp, a strip of one colour per band; null without one.</summary>
    public Texture? ToonRamp => Follows(MaterialProperties.ToonRamp) is { } parent ? parent.ToonRamp
        : Map(Surface.ToonRamp, BuildAssetKind.Linear, ref _toonRamp);
    public float ToonShadowThreshold { get => Surface.ToonShadowThreshold; set => Write(Surface with { ToonShadowThreshold = value }, MaterialProperties.ToonShadowThreshold); }
    public float ToonSpecularStrength { get => Surface.ToonSpecularStrength; set => Write(Surface with { ToonSpecularStrength = value }, MaterialProperties.ToonSpecularStrength); }
    public float ToonRimStrength { get => Surface.ToonRimStrength; set => Write(Surface with { ToonRimStrength = value }, MaterialProperties.ToonRimStrength); }
    /// <summary>The inverted hull's colour, drawn while the scene's <c>Rendering.Outlines.InvertedHull</c> is on.</summary>
    public Vector3 OutlineColor { get => Surface.OutlineColor; set => Write(Surface with { OutlineColor = value }, MaterialProperties.OutlineColor); }
    /// <summary>The inverted hull's width in pixels, up to 12; zero draws no hull.</summary>
    public float OutlineWidth { get => Surface.OutlineWidth; set => Write(Surface with { OutlineWidth = value }, MaterialProperties.OutlineWidth); }

    /// <summary>The package image <paramref name="key"/>, read once for its size; null when the key is unset or not in the package.</summary>
    private Texture? Map(string? key, BuildAssetKind kind, ref Texture? cache)
    {
        if (cache is not null || key is null || _openTexture?.Invoke(key, kind) is not { } stream) return cache;
        using (stream) return cache = Texture.FromPackage(key, kind, stream);
    }
}

/// <summary>The project's material assets and the materials scripts register, by name.</summary>
public sealed class MaterialAssets
{
    internal const string Prefix = "material:";
    private readonly Dictionary<string, Material> _registered = new(StringComparer.Ordinal);
    private readonly Func<string, Material?> _resolve;

    internal MaterialAssets(Func<string, Material?> resolve) => _resolve = resolve;

    /// <summary>Looks up a name registered by a script or a project-relative .material.json path.</summary>
    public Material? Get(string name) => _registered.GetValueOrDefault(name) ?? _resolve(name);

    /// <summary>Registers a material under a name. The caller retains ownership.</summary>
    public void Register(string name, Material material)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(material);
        _registered.Add(name, material);
    }

    /// <summary>Removes a registered name. Existing nodes retain the material until reassigned.</summary>
    public bool Remove(string name) => _registered.Remove(name);

    /// <summary>Assigns a shared material to a node. Pass null to clear the assignment.</summary>
    public void Assign(Node node, string? name)
    {
        if (name is not null && Get(name) is null) throw new KeyNotFoundException($"Material asset '{name}' was not found.");
        var components = node.Components ?? new();
        var renderer = components.MeshRenderer ?? new MeshRendererSettings();
        node.Components = components with
        {
            MeshRenderer = renderer with { Material = name is null ? null : Prefix + name },
            Surface = null,
        };
    }

    /// <summary>The material a renderer key names: a registered one or a material asset.</summary>
    internal Material? Resolve(string key) => key.StartsWith(Prefix, StringComparison.Ordinal) ? Get(key[Prefix.Length..]) : null;
}
