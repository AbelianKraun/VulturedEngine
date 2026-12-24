namespace Vultured;

public sealed partial class SceneRuntime
{
    /// <summary>Lets the breakable objects of the scene come apart into bodies of its physics.</summary>
    private void ConnectBreakables()
    {
        var breakables = _scene.Breakables;
        breakables.ResolveMaterial = key => key.StartsWith(MaterialAssets.Prefix, StringComparison.Ordinal) && _services.Materials.Get(key[MaterialAssets.Prefix.Length..]) is { } registered
            ? registered : _assets.ResolveMaterialKey?.Invoke(key);
        breakables.Notify = broken => _scripts?.Dispatch(broken);
        breakables.Connect(_services, new RigidFragments(breakables, () => _services.Physics, _services.GetBody,
            (node, body) => _bodies.Add((node, body, BodyMotion.Dynamic)),
            node => _bodies.RemoveAll(item =>
            {
                if (item.Node != node) return false;
                _splashes.Forget(item.Body);
                item.Body.Destroy();
                return true;
            })));
    }
}
