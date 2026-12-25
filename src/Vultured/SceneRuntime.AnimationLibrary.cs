namespace Vultured;

public sealed partial class SceneRuntime
{
    private Func<string, ImportedModel>? _animationModels;
    private Func<string, HumanoidAvatar?>? _avatarResolver;

    /// <summary>Lets the animators of the scene name clips of other models.</summary>
    private void ConnectAnimationLibrary(SceneRuntimeResources assets)
    {
        _scene.ResolveAnimationModel ??= _animationModels = key => ReadModel(key, assets);
        if (_scene.ResolveAvatar is null && assets.OpenAsset is { } open)
            _scene.ResolveAvatar = _avatarResolver = key =>
            {
                using var reader = new StreamReader(open(key));
                return HumanoidAvatar.Parse(reader.ReadToEnd());
            };
    }

    private void DisconnectAnimationLibrary()
    {
        if (ReferenceEquals(_scene.ResolveAnimationModel, _animationModels)) _scene.ResolveAnimationModel = null;
        if (ReferenceEquals(_scene.ResolveAvatar, _avatarResolver)) _scene.ResolveAvatar = null;
    }
}
