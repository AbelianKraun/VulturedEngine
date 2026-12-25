namespace Vultured.Editor;

/// <summary>Finds the nodes that closed pickers name every frame without walking the scene for each. A node that moved out or was replaced is searched again.</summary>
internal sealed class NodeLookup
{
    private readonly Dictionary<Guid, Node> _found = [];

    public Node? Find(Node root, Guid id)
    {
        if (_found.TryGetValue(id, out var known))
        {
            var top = known;
            while (top.Parent is { } parent) top = parent;
            if (top == root) return known;
            // Another scene was loaded, or an undo made new nodes.
            _found.Clear();
        }
        if (SceneEditing.Traverse(root).FirstOrDefault(node => node.Id == id) is not { } node) return null;
        return _found[id] = node;
    }

    public Node? Find(Node root, string? id) => Guid.TryParse(id, out var parsed) ? Find(root, parsed) : null;
}
