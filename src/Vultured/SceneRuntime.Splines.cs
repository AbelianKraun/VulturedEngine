using Vultured.Physics;
using Vultured.Splines;

namespace Vultured;

public sealed partial class SceneRuntime
{
    private void ConnectSplines()
    {
        _services.SplineChanged = FollowSpline;
        _services.SplineMoved = PlacePathCollision;
        _services.SplineRemoved = DropPathCollision;
        if (_assets.ReadModel is { } read)
            _services.ModuleReader = key => read(key).Meshes.SelectMany(mesh => mesh.Primitives).FirstOrDefault()?.Data;
    }

    private void PlacePathCollision(Node node)
    {
        var (_, rotation, position) = PhysicsAuthoring.Pose(node);
        foreach (var (owner, body) in _pathBodies) if (owner == node) body.SetPose(position, rotation);
    }

    private void DropPathCollision(Node node) => _pathBodies.RemoveAll(item => Take(item.Node == node, item.Body.Destroy));

    /// <summary>Gives a spline that changed its new collision, and the nodes on it the new curve at the distance they had reached.</summary>
    private void FollowSpline(Node node)
    {
        DropPathCollision(node);
        if (node.Components!.Path!.Collision && node.MeshRenderer?.Mesh is not null) AddPathCollision(node);
        for (var i = 0; i < _followers.Count; i++)
        {
            if (_followers[i].Path != node) continue;
            var curve = ScenePaths.Curve(node.Components.Path);
            _followers[i].Follower.Spline = curve;
            _followers[i].Follower.Distance = Math.Clamp(_followers[i].Follower.Distance, 0, curve.Length);
        }
    }
}
