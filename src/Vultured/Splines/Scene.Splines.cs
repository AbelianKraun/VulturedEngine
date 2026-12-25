using System.Numerics;
using Vultured.Splines;

namespace Vultured;

public sealed partial class Scene
{
    /// <summary>
    /// Adds a node with a Spline path under <see cref="Root"/>, at its first point. <c>App.GetSpline(node)</c> moves its points
    /// and samples it, and <see cref="TerrainEditLayer.Road"/> and <see cref="TerrainEditLayer.River"/> shape the terrain along it.
    /// </summary>
    /// <param name="points">Two or more places in the world.</param>
    /// <param name="settings">The width, geometry and the rest; its points are replaced. Null makes an upright curve without a mesh.</param>
    /// <param name="material">What the mesh is drawn with, when the settings make one.</param>
    public Node CreateSpline(string name, IReadOnlyList<Vector3> points, PathSettings? settings = null, Material? material = null)
    {
        ArgumentNullException.ThrowIfNull(points);
        settings = (settings ?? new() { Level = true }) with { Points = [.. points.Select(point => new SplinePoint(point - points[0]))] };
        settings.Validate();
        var node = Root.Add(Placed(name, points[0], Quaternion.Identity, new() { Path = settings }));
        if (settings.Geometry != PathGeometry.None) node.AddMeshRenderer(null, material);
        return node;
    }
}
