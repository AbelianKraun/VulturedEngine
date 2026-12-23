using System.Numerics;
using System.Text.Json.Nodes;

namespace Vultured.Player;

/// <summary>
/// A prefab asset as a scene of its own: its root node, with the IDs of the file, is the only node below the scene root.
/// A <see cref="Workspace"/> loads, edits and saves it under its Assets path wherever a scene name goes.
/// </summary>
internal static class PrefabDocument
{
    /// <summary>The ID of the scene root around the prefab. The file does not have it, and undo and recovery compare by ID.</summary>
    private static readonly Guid SceneRoot = new("5c0e9d1b-7a34-4f0e-9c55-0f6b1d8a2e47");

    public static Scene Read(string source)
    {
        var scene = new Scene();
        scene.Root.Id = SceneRoot;
        scene.Root.Add(SceneSerializer.LoadSubtree(JsonNode.Parse(source)!.AsObject()));
        return scene;
    }

    /// <summary>The root node of the prefab. Everything beside it is moved below it, where it stood.</summary>
    /// <param name="root">The ID the prefab's root node has.</param>
    public static Node Adopt(Scene scene, Guid root)
    {
        var nodes = scene.Root.Children.Where(node => !node.Transient).ToArray();
        var prefab = Array.Find(nodes, node => node.Id == root)
            ?? throw new InvalidOperationException("A prefab needs its root node. Delete the asset to remove the whole prefab.");
        foreach (var node in nodes)
        {
            if (node == prefab) continue;
            if (Matrix4x4.Invert(prefab.WorldMatrix, out var inverse)
                && Matrix4x4.Decompose(node.WorldMatrix * inverse, out var scale, out var rotation, out var position))
                (node.Transform.Position, node.Transform.Rotation, node.Transform.Scale) = (position, rotation, scale);
            prefab.Add(node);
        }
        return prefab;
    }
}
