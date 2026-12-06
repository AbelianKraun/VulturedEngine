namespace Vultured;

public sealed partial class AppServices
{
    private readonly Action<string, float> _playEffect;
    private readonly Func<string, Stream> _openAsset;

    internal AppServices(Scene scene, AssetManager assets, Action<IDisposable> own, Func<ScriptSession> scripts,
        Action<string, float> playEffect, Func<string, Stream> openAsset)
    {
        _scene = scene;
        Assets = assets;
        _own = own;
        _scripts = scripts;
        _playEffect = playEffect;
        _openAsset = openAsset;
    }

    public SceneLoading Scenes { get; internal init; } = null!;
    public WebPhysics Physics { get; internal init; } = null!;
    public System.Numerics.Vector2 ViewportSize { get; internal set; }
    internal Func<Node, WebModelPose?> Animator { get; init; } = _ => null;
    public WebModelPose? GetAnimator(Node node) => Animator(node);

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Node, WebCharacter> _characters = new();
    public WebCharacter? GetCharacter(Node node) => node.Components?.Character is null
        ? null : _characters.GetValue(node, target => new(target, Physics));

    public bool SupportsTessellation => false;
    public Stream OpenAsset(string relativePath) => _openAsset(relativePath);
    public string AssetPath(string relativePath) => throw new PlatformNotSupportedException("Browser assets are stored in the game package.");

    private void PlayEffect(string key, float gain) => _playEffect(key, gain);
}
