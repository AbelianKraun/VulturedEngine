using Vultured.Splines;

namespace Vultured;

public sealed partial class SceneRuntime
{
    private void ConnectSplines()
    {
        _services.SplineChanged = FollowSpline;
        if (_assets.ReadModel is { } read)
            _services.ModuleReader = key => read(key).Meshes.SelectMany(mesh => mesh.Primitives).FirstOrDefault()?.Data;
    }

    /// <summary>Gives a spline that changed its new collision, and the nodes on it the new curve at the distance they had reached.</summary>
    private void FollowSpline(Node node)
    {
        _pathBodies.RemoveAll(item => Destroyed(item.Node, item.Body));
        if (node.Components!.Path!.Collision && node.MeshRenderer?.Mesh is not null) AddPathCollision(node);
        for (var i = 0; i < _followers.Count; i++)
        {
            if (_followers[i].Path != node) continue;
            var curve = ScenePaths.Curve(node.Components.Path);
            _followers[i].Follower.Spline = curve;
            _followers[i].Follower.Distance = Math.Clamp(_followers[i].Follower.Distance, 0, curve.Length);
        }

        bool Destroyed(Node owner, Physics.PhysicsBody body)
        {
            if (owner != node) return false;
            body.Destroy();
            return true;
        }
    }
}
