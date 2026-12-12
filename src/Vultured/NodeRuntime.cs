namespace Vultured;

/// <summary>
/// The runtime halves of a node's components: objects that exist while the matching settings do and hold what settings
/// cannot, such as GPU resources, textures resolved from keys and simulation state. Scripts reach each one through
/// <c>App</c> (<c>GetMeshRenderer</c>, <c>GetLight</c>, <c>GetCamera</c>, <c>GetDecal</c>, <c>GetProjector</c>, <c>GetWater</c>, <c>GetFluid</c>, <c>GetDynamicLayers</c>).
/// </summary>
internal sealed class NodeRuntime(Node node)
{
#if !VULTURED_BROWSER
    private MeshRenderer? _meshRenderer;
    private Decal? _decal;
    private Projector? _projector;
#endif
    private WaterBody? _water;
    private FluidVolume? _fluid;
    private DynamicLayerSurface? _layers;
    private Light? _light;
    private Camera? _camera;
    private ElectricArcState? _electricArc;

#if !VULTURED_BROWSER
    public MeshRenderer? MeshRenderer => node.Components?.MeshRenderer is null ? null : _meshRenderer ??= new(node);
    public Decal? Decal => node.Components?.Decal is null ? null : _decal ??= new();
    public Projector? Projector => node.Components?.Projector is null ? null : _projector ??= new();
#endif
    public WaterBody? Water => node.Components?.Water is null ? null : _water ??= new(node);
    public FluidVolume? Fluid => node.Components?.Fluid is null ? null : _fluid ??= new(node);
    /// <summary>The layers over the node's mesh; null without the component or a mesh. Rebuilt when either changes.</summary>
    public DynamicLayerSurface? DynamicLayers => node.Components?.DynamicLayers is not null && (_layers ??= new(node)).Refresh() ? _layers : null;
    public Light? Light => HasLight(node.Components) ? _light ??= new(node) : null;
    public Camera? Camera => node.Components?.Camera is null ? null : _camera ??= new(node);
    public ElectricArcState? ElectricArc => node.Components?.ElectricArc is null ? null : _electricArc ??= new();
#if VULTURED_BROWSER
    /// <summary>The skin pose a <see cref="ModelInstance"/> bound to the Mesh Renderer, as <c>MeshRenderer.Skin</c> on desktop.</summary>
    public SkinPose? Skin { get; set; }
    /// <summary>The node whose space the skin's joint matrices are measured in, as <c>MeshRenderer.SkinSpace</c> on desktop.</summary>
    public Node? SkinSpace { get; set; }
#endif

    /// <summary>Drops the halves whose settings are gone, so a component added again starts fresh.</summary>
    public void Prune(NodeComponents? components)
    {
#if VULTURED_BROWSER
        if (components?.MeshRenderer is null) (Skin, SkinSpace) = (null, null);
#else
        if (components?.MeshRenderer is null) _meshRenderer = null;
        if (components?.Decal is null) _decal = null;
        if (components?.Projector is null) _projector = null;
#endif
        if (components?.Water is null) _water = null;
        if (components?.Fluid is null) _fluid = null;
        if (components?.DynamicLayers is null)
        {
            _layers?.Dispose();
            _layers = null;
        }
        if (!HasLight(components)) _light = null;
        if (components?.Camera is null) _camera = null;
        if (components?.ElectricArc is null) _electricArc = null;
    }

    private static bool HasLight(NodeComponents? components) =>
        components is { PointLight: not null } or { SpotLight: not null } or { AreaLight: not null } or { DirectionalLight: not null };
}

#if !VULTURED_BROWSER
/// <summary>The runtime half of the Decal component: textures a script assigns in place of the authored texture keys.</summary>
public sealed class Decal
{
    internal Decal() { }

    /// <summary>Runtime textures for this decal; they override the settings' texture keys while set.</summary>
    public DecalMaterial? Material { get; set; }
}

/// <summary>The runtime half of the Projector component: a caller-owned image or a playing video in place of the image key.</summary>
public sealed class Projector
{
    internal Projector() { }

    /// <summary>A caller-owned image that overrides the settings' image key.</summary>
    public Texture? Image { get; set; }

    /// <summary>A player opened through App.Videos. While bound, its presented frame takes precedence over the still image.</summary>
    public VideoPlayer? Video { get; set; }
}
#endif
