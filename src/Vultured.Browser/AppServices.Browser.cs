using Vultured.Physics;

namespace Vultured;

public sealed partial class AppServices
{
    private readonly Func<string, Stream> _openAsset;
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Node, CharacterController> _characters = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Node, PhysicsBody> _bodies = new();

    internal AppServices(Scene scene, AssetManager assets, Action<IDisposable> own, Func<ScriptSession> scripts,
        AudioDevice audio, Canvas2D canvas, Func<string, Material?> resolveMaterialAsset, Func<string, Stream> openAsset)
    {
        _scene = scene;
        Assets = assets;
        _own = own;
        _scripts = scripts;
        Audio = audio;
        Canvas = canvas;
        Materials = new(resolveMaterialAsset);
        _openAsset = openAsset;
    }

    public SceneLoading Scenes { get; internal init; } = null!;
    public WebPhysics Physics { get; internal init; } = null!;
    public AudioDevice Audio { get; }
    public Canvas2D Canvas { get; }
    public MaterialAssets Materials { get; }
    public System.Numerics.Vector2 ViewportSize { get; internal set; }
    internal Func<Node, WebModelPose?> Animator { get; init; } = _ => null;
    public WebModelPose? GetAnimator(Node node) => Animator(node);

    /// <summary>The node's Character component as a walking controller, or null when it has none.</summary>
    public CharacterController? GetCharacter(Node node) => node.Components?.Character is null
        ? null : _characters.GetValue(node, target => new(target, Physics));

    /// <summary>The node's Body component, or null when it has none.</summary>
    public PhysicsBody? GetBody(Node node) => node.Components?.Body is null ? null : _bodies.GetValue(node, target => new(target));

    /// <summary>The browser player runs on the display's clock; fixed-step captures are desktop only.</summary>
    public bool IsDeterministic => false;
    public bool SupportsTessellation => false;
    public Stream OpenAsset(string relativePath) => _openAsset(relativePath);
    public string AssetPath(string relativePath) => throw new PlatformNotSupportedException("Browser assets are stored in the game package.");

    /// <summary>A paintable texture released with the scene, as on desktop.</summary>
    public DynamicTexture CreateDynamicTexture(int width, int height, ReadOnlySpan<byte> rgba = default, bool srgb = true, string? name = null) =>
        Own(new DynamicTexture(width, height, rgba, srgb, name));

    /// <summary>
    /// A plain PBR material of <paramref name="color"/>, or of <paramref name="albedo"/> tinted by it, as on desktop.
    /// Register it with <see cref="MaterialAssets.Register"/> and assign it to nodes to draw it.
    /// </summary>
    public Material CreateMaterial(System.Numerics.Vector4 color, DynamicTexture? albedo = null) =>
        new(new SurfaceSettings { BaseColor = color }) { AlbedoTexture = albedo };

    /// <summary>Changes the albedo of a material for every node that uses it.</summary>
    public void SetMaterialAlbedo(Material material, DynamicTexture texture)
    {
        ArgumentNullException.ThrowIfNull(material);
        material.AlbedoTexture = texture ?? throw new ArgumentNullException(nameof(texture));
    }
}
