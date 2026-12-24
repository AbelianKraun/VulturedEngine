namespace Vultured;

/// <summary>The serialized half of the Mesh Renderer component: what a node draws, by asset key.</summary>
public sealed record MeshRendererSettings
{
    /// <summary>Mesh asset key, such as <c>builtin:Cube</c> or <c>glb:Models/crate.glb#0</c>. Loading resolves it.</summary>
    public string? Mesh { get; init; }

    /// <summary>Material asset key, such as <c>builtin:Default</c> or <c>material:Materials/rust.material.json</c>.</summary>
    public string? Material { get; init; }

    /// <summary>Visibility bits for hardware ray queries. Zero leaves the mesh out of ray-traced effects.</summary>
    public byte RayMask { get; init; } = byte.MaxValue;

    /// <summary>
    /// Light channels the mesh is on, one bit per layer: only lights that share one shine on it, and it casts shadows
    /// from the lights whose shadow channels share one. Null follows the node's layers.
    /// </summary>
    public uint? LightChannels { get; init; }

    /// <summary>
    /// Whether the mesh is ground that feet, wheels and bodies leave marks in, with <see cref="Scene.GroundMarks"/>: as deep
    /// as the <see cref="SurfaceType.Marks"/> of its collider's surface and the snow on it.
    /// </summary>
    public bool GroundMarks { get; init; }

    /// <summary>Values this node draws in place of its material's; null for none.</summary>
    public MaterialOverrides? Overrides { get; init; }

    /// <summary>
    /// How large the mesh counts when its level of detail is chosen: 2 keeps each level up to twice the distance, and 0.5 goes
    /// to a simpler one at half of it. Multiplies <see cref="SceneRendering.LodBias"/>.
    /// </summary>
    public float LodBias { get; init; } = 1;

    /// <summary>The level of detail always drawn: 0 is the full mesh, and a number past the last level is the last. Null follows the size in the picture.</summary>
    public int? ForcedLod { get; init; }
}

/// <summary>A component that replaces the authored mesh with a simulated surface while it runs.</summary>
public enum SimulatedSurface { Cloth, SoftBody, Water, Cable }

/// <summary>
/// The runtime half of the Mesh Renderer component: the GPU mesh and material a node draws. It exists while the node's
/// <see cref="NodeComponents.MeshRenderer"/> settings do. Loading resolves the setting keys into <see cref="Mesh"/> and
/// <see cref="Material"/>; a script can assign either at any time.
/// </summary>
public sealed class MeshRenderer
{
    private readonly Node _node;

    internal MeshRenderer(Node node) => _node = node;

#if VULTURED_BROWSER
    private Mesh? _mesh;
    private Material? _material;
    private string? _meshKey, _materialKey;
    private bool _meshResolved, _materialResolved;

    /// <summary>Resolves a mesh key of the game package for a node; set by the browser player.</summary>
    internal static Func<Node, string, Mesh?>? ResolveMesh { get; set; }

    /// <summary>Resolves a material key of the game package, or a material a script of the node's scene registered; set by the browser player.</summary>
    internal static Func<Node, string, Material?>? ResolveMaterial { get; set; }

    /// <summary>
    /// The mesh this node draws. The browser resolves the settings' key when it is first read, and again whenever the
    /// key changes, so a key a script writes into the settings also draws; an assigned mesh holds until then.
    /// </summary>
    public Mesh? Mesh
    {
        get => Resolve(Settings.Mesh, ref _mesh, ref _meshKey, ref _meshResolved, ResolveMesh);
        set => (_mesh, _meshKey, _meshResolved) = (value, Settings.Mesh, true);
    }

    /// <summary>The material this node draws, resolved from the settings' key as <see cref="Mesh"/> is.</summary>
    public Material? Material
    {
        get => Resolve(Settings.Material, ref _material, ref _materialKey, ref _materialResolved, ResolveMaterial);
        set => (_material, _materialKey, _materialResolved) = (value, Settings.Material, true);
    }

    private T? Resolve<T>(string? key, ref T? value, ref string? resolvedKey, ref bool resolved, Func<Node, string, T?>? resolve)
        where T : class
    {
        if (resolved && key == resolvedKey) return value;
        (value, resolvedKey, resolved) = (key is null ? null : resolve?.Invoke(_node, key), key, true);
        return value;
    }
#else
    public Mesh? Mesh { get; set; }
    public Material? Material { get; set; }
#endif

    /// <summary>Whether the node draws the material its key names, and not one of a Surface component or of a script.</summary>
    /// <param name="resolve">The material of a key; the browser has its own.</param>
    internal bool DrawsKey(Func<string, Material?>? resolve)
    {
#if VULTURED_BROWSER
        resolve = key => ResolveMaterial?.Invoke(_node, key);
#endif
        return _node.Components?.Surface is null
            && (Material is not { } drawn || Settings.Material is not { } key || resolve?.Invoke(key) is not { } own || ReferenceEquals(drawn, own));
    }

    /// <summary>Takes the mesh and material of another node's renderer, with the same settings on both.</summary>
    internal void CopyFrom(MeshRenderer source)
    {
#if VULTURED_BROWSER
        (_mesh, _meshKey, _meshResolved) = (source._mesh, source._meshKey, source._meshResolved);
        (_material, _materialKey, _materialResolved) = (source._material, source._materialKey, source._materialResolved);
#else
        (Mesh, Material) = (source.Mesh, source.Material);
#endif
    }

    /// <summary>The component's serialized settings on the owning node.</summary>
    public MeshRendererSettings Settings
    {
        get => _node.Components?.MeshRenderer ?? new();
        set => _node.Components = (_node.Components ?? new()) with { MeshRenderer = value };
    }

    /// <summary>
    /// Values this node draws in place of its <see cref="Material"/>'s, saved with the component; null for none.
    /// Other nodes with the same material keep its values.
    /// </summary>
    public MaterialOverrides? Overrides
    {
        get => _node.Components?.MeshRenderer?.Overrides;
        set => Settings = Settings with { Overrides = value is { IsEmpty: false } ? value : null };
    }

    /// <summary>
    /// Light channels the node is on; see <see cref="MeshRendererSettings.LightChannels"/>. Null follows the node's
    /// <see cref="Node.LayerMask"/>.
    /// </summary>
    public uint? LightChannels
    {
        get => _node.Components?.MeshRenderer?.LightChannels;
        set => Settings = Settings with { LightChannels = value };
    }

    /// <summary>Whether the mesh takes ground marks; see <see cref="MeshRendererSettings.GroundMarks"/>.</summary>
    public bool GroundMarks
    {
        get => _node.Components?.MeshRenderer?.GroundMarks == true;
        set => Settings = Settings with { GroundMarks = value };
    }

    /// <summary>
    /// How large the mesh counts when its level of detail is chosen; see <see cref="MeshRendererSettings.LodBias"/>. Saved with
    /// the component.
    /// </summary>
    public float LodBias
    {
        get => _node.Components?.MeshRenderer?.LodBias ?? 1;
        set => Settings = Settings with { LodBias = value };
    }

    /// <summary>
    /// The level of detail always drawn, or null to follow the size in the picture; see <see cref="MeshRendererSettings.ForcedLod"/>.
    /// Saved with the component.
    /// </summary>
    public int? ForcedLod
    {
        get => _node.Components?.MeshRenderer?.ForcedLod;
        set => Settings = Settings with { ForcedLod = value };
    }

    /// <summary>
    /// The level of detail drawn in the last frame: 0 is the full mesh, and 1 the first of the mesh's <see cref="Mesh.Lods"/>.
    /// Ray casts, colliders and baking use the full mesh whatever this is.
    /// </summary>
    public int Lod => _lod <= 0 ? 0 : Math.Min(_lod, Mesh?.Lods.Count ?? 0);

    // -1 until a frame chooses, so that the first choice does not lean on an earlier one.
    private int _lod = -1;

    /// <summary>The level drawn into shadow maps, which <see cref="SceneRendering.ShadowLodOffset"/> can make simpler.</summary>
    internal int ShadowLod { get; private set; }

    /// <param name="share">The biased height of the mesh as a share of the picture's.</param>
    internal void ChooseLod(IReadOnlyList<MeshLod> lods, float share, int shadowOffset)
    {
        // A level lacks vertices that a shader or a morph target moves, and a simulated surface is another mesh.
        var full = DrivenBy is not null || ForcedLod is null && (MovesVertices || RefreshMorphs() is not null);
        _lod = full ? 0 : ForcedLod is { } forced ? Math.Clamp(forced, 0, lods.Count) : MeshLods.Choose(lods, share, _lod);
        ShadowLod = full ? 0 : Math.Clamp(_lod + Math.Max(0, shadowOffset), 0, lods.Count);
    }

    /// <summary>The frame draws a copy of the mesh that has no levels, such as one with baked light.</summary>
    internal void DrawFull() => (_lod, ShadowLod) = (0, 0);

    /// <summary>
    /// What the node draws: the material's values, those of its parents where it is an instance, under this node's
    /// <see cref="Overrides"/>. Null without a material.
    /// </summary>
    public MaterialValues? Values => DrawnMaterial is { } material ? MaterialValues.Of(material, Overrides) : null;

    private ShaderParameters? _parameters;
    private ShaderValues? _parametersFrom;
    private Func<string, Texture?>? _parametersResolver;

    /// <summary>The values this node's custom shader draws with: its overrides over the material's. Null for the engine's own shading.</summary>
    internal ShaderParameters? ParametersFor(Scene scene)
    {
        if (SharedParameters is not { } shared) return null;
        if (Overrides?.ShaderParameters is not { } values)
        {
            _parameters = null;
            return shared.Drawn;
        }
        if (_parameters?.Parent != shared) (_parameters, _parametersFrom) = (new(shared), null);
        if (!ReferenceEquals(values, _parametersFrom) || scene.ResolveShaderTexture != _parametersResolver)
        {
            (_parametersFrom, _parametersResolver) = (values, scene.ResolveShaderTexture);
            _parameters!.Apply(values, scene.ResolveShaderTexture);
        }
        return _parameters;
    }

#if VULTURED_BROWSER
    private SurfaceSettings? _surfaceFrom;
    private Material? _surface;

    /// <summary>The values of the custom shader of what the node draws, before its overrides.</summary>
    internal ShaderParameters? SharedParameters
    {
        get
        {
            if (_node.Components?.Surface is not { } own) return Material?.Parameters;
            if (own.Shader is null) return null;
            if (!ReferenceEquals(_surfaceFrom, own)) (_surfaceFrom, _surface) = (own, new Material(own));
            return _surface!.Parameters;
        }
    }

    /// <summary>Whether the material's shader or height map moves vertices.</summary>
    private bool MovesVertices => (_node.Components?.Surface ?? Material?.Surface)?.Shader is { } key
        && Vultured.Material.ResolveShader?.Invoke(key) is { MovesVertices: true };

    // The browser draws a Surface component from its settings; the desktop assigns the material made from them.
    private Material? DrawnMaterial => _node.Components?.Surface is { } own ? new Material(own) : Material;

    private SurfaceSettings? _overriddenFrom, _overridden;
    private MaterialOverrides? _overriddenBy;

    /// <summary><paramref name="surface"/> under the node's overrides, made again only when either changes.</summary>
    internal SurfaceSettings Override(SurfaceSettings surface)
    {
        if (Overrides is not { } overrides) return surface;
        if (_overridden is null || !ReferenceEquals(_overriddenFrom, surface) || !ReferenceEquals(_overriddenBy, overrides))
            (_overriddenFrom, _overriddenBy, _overridden) = (surface, overrides, overrides.Over(surface));
        return _overridden;
    }
#else
    internal ShaderParameters? SharedParameters => Material?.Parameters;

    private Material? DrawnMaterial => Material;

    /// <summary>Whether the material's shader or height map moves vertices.</summary>
    private bool MovesVertices => Material is { } material
        && (material.DrawMaterial is CustomMaterial { MovesVertices: true } || material is { HeightMap: not null, Displacement.Mode: DisplacementMode.Tessellation });

    private MaterialOverrides? _mapsFrom;
    private Func<string, bool, Texture?>? _mapsResolver;
    private MaterialMaps _nodeMaps;
    private SwappedMaps? _swapped;

    /// <summary>The textures this node draws in place of those in the descriptor set of <paramref name="material"/>; null for none.</summary>
    internal SwappedMaps? SwappedFor(Material material, Scene scene)
    {
        var overrides = Overrides;
        // A script may change the numbers every frame, and the textures stay as they were resolved.
        if (!(overrides ?? MaterialOverrides.Empty).HasMapsOf(_mapsFrom ?? MaterialOverrides.Empty) || scene.ResolveSceneTexture != _mapsResolver)
            (_mapsResolver, _nodeMaps) = (scene.ResolveSceneTexture, Resolve(overrides, scene));
        _mapsFrom = overrides;
        var maps = _nodeMaps.Over(material.Maps);
        if (maps.Replaced == 0) return _swapped = null;
        return _swapped?.Maps == maps ? _swapped : _swapped = new(maps);
    }

    private MaterialMaps Resolve(MaterialOverrides? overrides, Scene scene)
    {
        var maps = default(MaterialMaps);
        if (overrides is not { HasMaps: true }) return maps;
        Add(MaterialProperties.Albedo, overrides.AlbedoTexture, overrides.Albedo, key => scene.ResolveSceneTexture?.Invoke(key, false));
        Add(MaterialProperties.NormalMap, overrides.NormalTexture, overrides.NormalMap, key => scene.ResolveSceneTexture?.Invoke(key, true));
        Add(MaterialProperties.MetallicRoughnessMap, overrides.MetallicRoughnessTexture, overrides.MetallicRoughnessMap, scene.ResolveLinearSceneTexture);
        Add(MaterialProperties.OcclusionMap, overrides.OcclusionTexture, overrides.OcclusionMap, scene.ResolveLinearSceneTexture);
        Add(MaterialProperties.EmissiveMap, overrides.EmissiveTexture, overrides.EmissiveMap, key => scene.ResolveSceneTexture?.Invoke(key, false));
        return maps;

        void Add(MaterialProperties map, Texture? texture, string? key, Func<string, Texture?>? resolve)
        {
            try
            {
                if (texture is null && key is { Length: > 0 }) texture = resolve?.Invoke(key);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException)
            {
                Log.Warning($"'{_node.Name}' keeps its material's {map}: {error.Message}");
            }
            if (texture is not null) maps = maps.With(map, texture);
        }
    }
#endif

    /// <summary>
    /// The cloth or soft body that draws its simulated surface in place of <see cref="Mesh"/> in Play mode, or Water
    /// when a Water component with the Mesh shape draws this mesh as water, or Cable when a Cable component draws its tube
    /// here; null when the mesh is drawn as authored.
    /// <see cref="Mesh"/> and <see cref="Material"/> keep their authored values meanwhile. The browser has no cloth or
    /// soft bodies, so there it is Water, Cable or null.
    /// </summary>
    public SimulatedSurface? DrivenBy =>
#if !VULTURED_BROWSER
        Simulation?.Kind ??
#endif
        (_node.Components?.Water is { Shape: WaterShape.Mesh } ? SimulatedSurface.Water
            : _node.Components?.Cable is not null ? SimulatedSurface.Cable : null);

    private MorphState? _morphState;

    /// <summary>The weights of the mesh's morph targets on this node; null for a mesh without targets.</summary>
    internal MorphState? MorphState => Mesh?.Morphs is not { } morphs ? _morphState = null
        : ReferenceEquals(_morphState?.Geometry, morphs) ? _morphState : _morphState = new(morphs);

    /// <summary>The weights to draw with now; null where the mesh keeps the shape it was modelled in.</summary>
    internal MorphState? RefreshMorphs()
    {
        if (IsSimulated || MorphState is not { } state) return null;
        state.Refresh(_node);
        return state.Active.IsEmpty ? null : state;
    }

    internal SkinPose? Skin { get; set; }
    internal Node? SkinSpace { get; set; }
#if VULTURED_BROWSER
    internal bool IsSimulated => false;
#else
    internal SurfaceSimulation? Simulation { get; set; }
    /// <summary>Cloth, liquid or a soft body moves the vertices, so no skin does.</summary>
    internal bool IsSimulated => Simulation is not null;
#endif
}
#if !VULTURED_BROWSER

/// <param name="WorldMesh">The simulated surface in world space, or null to draw nothing.</param>
/// <param name="Fallback">The material drawn when the renderer has none.</param>
internal sealed record SurfaceSimulation(SimulatedSurface Kind, Mesh? WorldMesh, Material? Fallback);
#endif
