using Vultured.Animation;
using Vultured.Ecs;

namespace Vultured;

/// <summary>Vultured services shared by the C# behaviours of a running scene.</summary>
public sealed partial class AppServices
{
    private readonly Scene _scene;
    private readonly Action<IDisposable> _own;
    private readonly Func<ScriptSession> _scripts;

    public NavigationService Navigation => _scene.Navigation;
#if !VULTURED_BROWSER
    public DecalPool Decals => _scene.Decals;
#endif
    public World Entities { get; } = new();
    public SystemRunner Systems { get; } = new();
    public TweenManager Tweens { get; } = new();
    public AssetManager Assets { get; }
    public InputBindings InputBindings { get; internal init; } = new(_ => false);
    public View? GetView(Node node) => _scene.Views.Find(view => view.Owner == node);

    /// <summary>
    /// The light component of <paramref name="node"/> (point, spot, area or directional), or null when it has none.
    /// Move or rotate the node to move or aim the light; change colour and intensity here or in the node's settings.
    /// </summary>
    public Light? GetLight(Node node) => node.Runtime.Light;

    /// <summary>
    /// The camera of <paramref name="node"/>'s Camera component, or null when it has none. It reads and writes the node:
    /// its pose is the node's transform and its lens the component settings. <c>Scene.MainCamera</c> is the main one.
    /// </summary>
    public Camera? GetCamera(Node node) => node.Runtime.Camera;

    /// <summary>Plays an imported PCM WAV as a non-spatial effect. Retriggering restarts that clip.</summary>
    public void PlaySoundEffect(string key, float gain = 1) => PlayEffect(key, gain);

    public T AddBehaviour<T>(Node node) where T : Behaviour, new() => _scripts().Add(node, new T());
    public T? GetBehaviour<T>(Node node) where T : Behaviour => _scripts().Find<T>(node);
    public bool RemoveBehaviour(Behaviour behaviour) => _scripts().Remove(behaviour);

    /// <summary>Dispose a runtime resource when the player exits or the editor leaves Play mode.</summary>
    public T Own<T>(T resource) where T : IDisposable
    {
        _own(resource);
        return resource;
    }
}
