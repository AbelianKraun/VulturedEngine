using Vultured.Physics;

namespace Vultured;

public sealed partial class SceneRuntime
{
    private Func<string, RagdollProfile?>? _ragdollResolver;

    /// <summary>Lets the characters of the scene fall into bodies of its physics and play each other's clips.</summary>
    private void ConnectRagdolls(SceneRuntimeResources assets)
    {
        if (_scene.ResolveRagdoll is null && assets.OpenAsset is { } open)
            _scene.ResolveRagdoll = _ragdollResolver = key =>
            {
                using var reader = new StreamReader(open(key));
                return RagdollProfile.Parse(reader.ReadToEnd());
            };
        ConnectAnimationLibrary(assets);
        _scene.Ragdolls.Connect(_animators, new RagdollWorld(() => _services.Physics), _services.CharacterOver);
    }

    private void DisconnectRagdolls()
    {
        _scene.Ragdolls.Disconnect();
        DisconnectAnimationLibrary();
        if (ReferenceEquals(_scene.ResolveRagdoll, _ragdollResolver)) _scene.ResolveRagdoll = null;
    }
}
