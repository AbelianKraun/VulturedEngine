namespace Vultured.Splines;

internal static class ScenePaths
{
    public static Spline Curve(PathSettings path)
    {
        var spline = new Spline(path.Type, path.Closed) { Level = path.Level };
        foreach (var point in path.Points) spline.AddPoint(point);
        if (path.Type == SplineType.Bezier && path.AutoHandles) spline.AutoSmoothHandles();
        return spline;
    }

    public static Node FollowedPath(Node follower, PathFollowerSettings settings)
    {
        var root = follower;
        while (root.Parent is { } parent) root = parent;
        if (!Guid.TryParse(settings.PathNode, out var guid)
            || Scene.AuthoredNodes(root).FirstOrDefault(node => node.Id == guid && node.Components?.Path is not null) is not { } target
            || target == follower)
            throw new ArgumentException("Choose a different node with a spline for pathNode.");
        for (var current = target.Parent; current is not null; current = current.Parent)
            if (current == follower) throw new ArgumentException("A node cannot follow a spline in its own subtree.");
        return target;
    }
}
