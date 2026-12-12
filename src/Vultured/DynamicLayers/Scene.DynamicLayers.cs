using System.Numerics;

namespace Vultured;

public sealed partial class Scene
{
    /// <summary>
    /// Every Dynamic layers surface under <paramref name="root"/> (the whole scene by default), depth first. A script
    /// can stamp an object made of many parts by looping over them.
    /// </summary>
    public IEnumerable<DynamicLayerSurface> DynamicLayerSurfaces(Node? root = null)
    {
        var stack = new Stack<Node>();
        stack.Push(root ?? Root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node.Components?.DynamicLayers is not null && node.Runtime.DynamicLayers is { } surface) yield return surface;
            for (var i = node.Children.Count - 1; i >= 0; i--) stack.Push(node.Children[i]);
        }
    }

    /// <summary>The Dynamic layers surfaces under <paramref name="root"/> whose world bounds reach the sphere at <paramref name="center"/>.</summary>
    public IEnumerable<DynamicLayerSurface> DynamicLayerSurfaces(Vector3 center, float radius, Node? root = null)
    {
        foreach (var surface in DynamicLayerSurfaces(root))
        {
            var bounds = surface.WorldBounds;
            var nearest = Vector3.Clamp(center, bounds.Min, bounds.Max);
            if (Vector3.DistanceSquared(nearest, center) <= radius * radius) yield return surface;
        }
    }
}
