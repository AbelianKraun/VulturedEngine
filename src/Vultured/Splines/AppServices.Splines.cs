using Vultured.Splines;

namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>
    /// The Spline path component of <paramref name="node"/> at run time, or null when it has none: moves its points and samples
    /// the curve in the world. Add one with <see cref="Scene.CreateSpline"/>. A change reaches its mesh, its collision, the
    /// nodes that follow it and the roads and rivers it shapes in the same frame.
    /// </summary>
    public SceneSpline? GetSpline(Node node) => node.Runtime.Spline;

    /// <summary>Told of a spline that changed, once its mesh has.</summary>
    internal Action<Node>? SplineChanged { get; set; }
    internal Action<Node>? SplineMoved { get; set; }
    internal Action<Node>? SplineRemoved { get; set; }
    internal Func<string, MeshData?>? ModuleReader { get; set; }

    /// <summary>What follows the splines of the scene; the host updates it after the scripts and before the terrain.</summary>
    internal SceneSplines Splines => field ??= Own(new SceneSplines(_scene, data => new Mesh(SplineDevice, data, MeshUsage.Dynamic),
        key => ModuleReader?.Invoke(key), node => SplineChanged?.Invoke(node), node => SplineMoved?.Invoke(node), node => SplineRemoved?.Invoke(node)));

#if VULTURED_BROWSER
    private static GraphicsDevice SplineDevice => GraphicsDevice.Browser;

    /// <summary>Colliders are looked up from what the nodes show here.</summary>
    private static void ClearBodies(Node node, bool cleared) { }

    /// <summary>The browser draws a Surface component from its settings.</summary>
    private static Material? PaveRoad(SurfaceSettings surface) => null;
#else
    private GraphicsDevice? SplineDevice => _application?.Device;
    private Material? _asphalt;

    private Material? PaveRoad(SurfaceSettings surface)
    {
        if (_application is null) return null;
        if (_asphalt is not null) return _asphalt;
        _asphalt = CreateMaterial(surface.BaseColor);
        _asphalt.Roughness = surface.Roughness;
        return _asphalt;
    }

    /// <summary>Takes the colliders of a placed object out of the way while a road or river clears it.</summary>
    private void ClearBodies(Node node, bool cleared)
    {
        if (node.Components?.Body is not null && _body(node) is { IsDestroyed: false } body)
            foreach (var collider in body.Colliders) collider.Enabled = !cleared;
        foreach (var child in node.Children) ClearBodies(child, cleared);
    }
#endif
}
