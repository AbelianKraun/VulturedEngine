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
}
