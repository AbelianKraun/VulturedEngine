namespace Vultured;

/// <summary>
/// The runtime halves of a node's components: objects that exist while the matching settings do and hold what settings
/// cannot, such as GPU resources, textures resolved from keys and simulation state. Scripts reach each one through
/// <c>App</c> (<c>GetMeshRenderer</c>, <c>GetSprite</c>, <c>GetTilemap</c>, <c>GetSpriteAnimator</c>, <c>GetSpriteRig</c>, <c>GetLight2D</c>, <c>GetShadowCaster2D</c>, <c>GetLight</c>, <c>GetCamera</c>, <c>GetVirtualCamera</c>, <c>GetShakeSource</c>, <c>GetCamera2D</c>, <c>GetDecal</c>, <c>GetProjector</c>, <c>GetWater</c>, <c>GetForceZone</c>, <c>GetWindZone</c>, <c>GetWorldCanvas</c>, <c>GetCable</c>, <c>GetBreakable</c>, <c>GetCharacterRagdoll</c>, <c>GetSpringBones</c>, <c>GetMorphTargets</c>, <c>GetPostVolume</c>, <c>GetWeatherRegion</c>, <c>GetReflectionProbe</c>, <c>GetAcousticZone</c>, <c>GetFluid</c>, <c>GetDynamicLayers</c>, <c>GetSpline</c>).
/// </summary>
internal sealed class NodeRuntime(Node node)
{
    private MeshRenderer? _meshRenderer;
    private Sprite? _sprite;
    private SpriteAnimator? _spriteAnimator;
    private SpriteRig? _spriteRig;
    private Tilemap? _tilemap;
    private Light2D? _light2D;
    private ShadowCaster2D? _shadowCaster2D;
    private Decal? _decal;
#if !VULTURED_BROWSER
    private Projector? _projector;
#endif
    private WaterBody? _water;
    private SpringBones? _springBones;
    private MorphTargets? _morphTargets;
    private ForceZone? _forceZone;
    private WindZone? _windZone;
    private AcousticZone? _acousticZone;
    private PostVolume? _postVolume;
    private WeatherRegion? _weatherRegion;
    private ReflectionProbe? _reflectionProbe;
    private FluidVolume? _fluid;
    private DynamicLayerSurface? _layers;
    private Light? _light;
    private Camera? _camera;
    private VirtualCamera? _virtualCamera;
    private CameraShakeSource? _shakeSource;
    private Camera2D? _camera2D;
    private ElectricArcState? _electricArc;
    private Cable? _cable;
    private Breakable? _breakable;
    private CharacterRagdoll? _characterRagdoll;
    private WorldCanvas? _worldCanvas;
    private Splines.SceneSpline? _spline;

    public MeshRenderer? MeshRenderer => node.Components?.MeshRenderer is null ? null : _meshRenderer ??= new(node);
    public Sprite? Sprite => node.Components?.Sprite is null ? null : _sprite ??= new(node);
    public SpriteAnimator? SpriteAnimator => node.Components?.SpriteAnimator is null ? null : _spriteAnimator ??= new(node);
    public SpriteRig? SpriteRig => node.Components?.SpriteRig is null ? null : _spriteRig ??= new(node);
    public Tilemap? Tilemap => node.Components?.Tilemap is null ? null : _tilemap ??= new(node);
    public Light2D? Light2D => node.Components?.Light2D is null ? null : _light2D ??= new(node);
    public ShadowCaster2D? ShadowCaster2D => node.Components?.ShadowCaster2D is null ? null : _shadowCaster2D ??= new(node);
    public Decal? Decal => node.Components?.Decal is null ? null : _decal ??= new();
#if !VULTURED_BROWSER
    public Projector? Projector => node.Components?.Projector is null ? null : _projector ??= new();
#endif
    public WaterBody? Water => node.Components?.Water is null ? null : _water ??= new(node);
    public VirtualCamera? VirtualCamera => node.Components?.VirtualCamera is null ? null : _virtualCamera ??= new(node);
    public CameraShakeSource? CameraShakeSource => node.Components?.CameraShakeSource is null ? null : _shakeSource ??= new(node);
    public SpringBones? SpringBones => node.Components?.SpringBones is null ? null : _springBones ??= new(node);
    /// <summary>Needs no component: the targets are the meshes', and scripts may play with them on any node.</summary>
    public MorphTargets MorphTargets => _morphTargets ??= new(node);
    /// <summary>The control over the morph targets where the scene or a script made use of it.</summary>
    public MorphTargets? UsedMorphTargets => node.Components?.MorphTargets is null ? _morphTargets : MorphTargets;
    public ForceZone? ForceZone => node.Components?.ForceZone is null ? null : _forceZone ??= new(node);
    public WindZone? WindZone => node.Components?.WindZone is null ? null : _windZone ??= new(node);
    public AcousticZone? AcousticZone => node.Components?.AcousticZone is null ? null : _acousticZone ??= new(node);
    public PostVolume? PostVolume => node.Components?.PostVolume is null ? null : _postVolume ??= new(node);
    public WeatherRegion? WeatherRegion => node.Components?.WeatherRegion is null ? null : _weatherRegion ??= new(node);
    public ReflectionProbe? ReflectionProbe => node.Components?.ReflectionProbe is null ? null : _reflectionProbe ??= new(node);
    public FluidVolume? Fluid => node.Components?.Fluid is null ? null : _fluid ??= new(node);
    /// <summary>The layers over the node's mesh; null without the component or a mesh. Rebuilt when either changes.</summary>
    public DynamicLayerSurface? DynamicLayers => node.Components?.DynamicLayers is not null && (_layers ??= new(node)).Refresh() ? _layers : null;
    public Light? Light => HasLight(node.Components) ? _light ??= new(node) : null;
    public Camera? Camera => node.Components?.Camera is null ? null : _camera ??= new(node);
    public Camera2D? Camera2D => node.Components?.Camera2D is null ? null : _camera2D ??= new(node);
    public ElectricArcState? ElectricArc => node.Components?.ElectricArc is null ? null : _electricArc ??= new();
    public Cable? Cable => node.Components?.Cable is null ? null : _cable ??= new(node);
    public Breakable? Breakable => node.Components?.Breakable is null ? null : _breakable ??= new(node);
    public CharacterRagdoll? CharacterRagdoll => node.Components?.CharacterRagdoll is null ? null : _characterRagdoll ??= new(node);
    public WorldCanvas? WorldCanvas => node.Components?.WorldCanvas is null ? null : _worldCanvas ??= new(node);
    public Splines.SceneSpline? Spline => node.Components?.Path is null ? null : _spline ??= new(node);

    /// <summary>Drops the halves whose settings are gone, so a component added again starts fresh.</summary>
    public void Prune(NodeComponents? components)
    {
        if (components?.MeshRenderer is null) _meshRenderer = null;
        if (components?.Sprite is null) _sprite = null;
        if (components?.SpriteAnimator is null) _spriteAnimator = null;
        if (components?.SpriteRig is null) _spriteRig = null;
        if (components?.Tilemap is null) _tilemap = null;
        if (components?.Light2D is null) _light2D = null;
        if (components?.ShadowCaster2D is null) _shadowCaster2D = null;
        if (components?.Decal is null) _decal = null;
#if !VULTURED_BROWSER
        if (components?.Projector is null) _projector = null;
#endif
        if (components?.Water is null) _water = null;
        if (components?.SpringBones is null) _springBones = null;
        if (components?.ForceZone is null) _forceZone = null;
        if (components?.WindZone is null) _windZone = null;
        if (components?.AcousticZone is null) _acousticZone = null;
        if (components?.PostVolume is null) _postVolume = null;
        if (components?.WeatherRegion is null) _weatherRegion = null;
        if (components?.ReflectionProbe is null) _reflectionProbe = null;
        if (components?.Fluid is null) _fluid = null;
        if (components?.DynamicLayers is null)
        {
            _layers?.Dispose();
            _layers = null;
        }
        if (components?.Path is null) _spline = null;
        if (!HasLight(components)) _light = null;
        if (components?.Camera is null) _camera = null;
        if (components?.VirtualCamera is null) _virtualCamera = null;
        if (components?.CameraShakeSource is null) _shakeSource = null;
        if (components?.Camera2D is null) _camera2D = null;
        if (components?.ElectricArc is null) _electricArc = null;
        if (components?.Cable is null)
        {
            _cable?.Release();
            _cable = null;
        }
        if (components?.Breakable is null)
        {
            _breakable?.Scene?.Leave(_breakable);
            _breakable = null;
        }
        if (components?.CharacterRagdoll is null)
        {
            if (_characterRagdoll is { Scene: { } ragdolls } ragdoll) ragdolls.Leave(ragdoll);
            _characterRagdoll = null;
        }
        if (components?.WorldCanvas is null)
        {
            _worldCanvas?.Disconnect();
            _worldCanvas = null;
        }
    }

    private static bool HasLight(NodeComponents? components) =>
        components is { PointLight: not null } or { SpotLight: not null } or { AreaLight: not null } or { DirectionalLight: not null };
}

/// <summary>The runtime half of the Decal component: textures a script assigns in place of the authored texture keys.</summary>
public sealed class Decal
{
    internal Decal() { }

    /// <summary>Runtime textures for this decal; they override the settings' texture keys while set.</summary>
    public DecalMaterial? Material { get; set; }
}

#if !VULTURED_BROWSER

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
