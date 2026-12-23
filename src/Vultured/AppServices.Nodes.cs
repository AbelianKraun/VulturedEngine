using System.Numerics;

namespace Vultured;

public sealed partial class AppServices
{
    private PrefabService? _prefabs;
    internal NodeHost? Nodes { get; init; }

    /// <summary><see cref="Prefabs"/>, or null in a host that cannot spawn.</summary>
    internal PrefabService? SpawnedPrefabs => Nodes is null ? null : Prefabs;

    /// <summary>Spawns, despawns and pools prefab instances while the game runs.</summary>
    public PrefabService Prefabs => _prefabs ??= new(_scene, _scripts, Nodes ?? throw new InvalidOperationException("This host cannot add nodes to a running scene."));

    /// <summary>
    /// Adds a node built in code to the running scene and makes it live with its children: their components are created and
    /// the behaviours they name start. <c>Scene.Root.Add</c> alone does not create bodies, audio, particles, widgets and
    /// the other components a scene sets up when it loads.
    /// </summary>
    /// <param name="parent">The node to add it under; null is the scene's root.</param>
    public Node Spawn(Node node, Node? parent = null) => Prefabs.Add(node, parent);

    /// <summary>
    /// Adds a live copy of <paramref name="source"/> and its children, from their settings as they are now. References
    /// between the copied nodes follow the copy; meshes, materials and textures are shared. Behaviours attached with
    /// <see cref="AddBehaviour{T}(Node)"/> are not part of a node's settings and are not copied.
    /// </summary>
    /// <param name="position">World position; null keeps the source's local one.</param>
    /// <param name="rotation">World rotation; null keeps the source's local one.</param>
    /// <param name="parent">The node to add it under; null is the source's parent.</param>
    public Node Instantiate(Node source, Vector3? position = null, Quaternion? rotation = null, Node? parent = null) =>
        Prefabs.Instantiate(source, position, rotation, parent);

    /// <summary>
    /// Removes a node and its children from the running scene: their behaviours stop, last started first, and their bodies,
    /// joints, sounds, emitters, widgets and other component resources are released. Returns false when the node is no
    /// longer in the scene. Resources from <see cref="Own{T}"/> and the <c>Create</c> methods stay until the scene ends.
    /// </summary>
    public bool Destroy(Node node) => Prefabs.Destroy(node);
}
