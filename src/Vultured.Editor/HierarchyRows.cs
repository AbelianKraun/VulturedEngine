namespace Vultured.Editor;

/// <param name="Added">The node is in a prefab instance and its prefab does not have it.</param>
internal readonly record struct HierarchyRow(Node Node, int Depth, bool HasChildren, bool Open, bool Added);

/// <summary>The rows of the hierarchy from top to bottom, so that only those in view are drawn, and which nodes are open.</summary>
internal sealed class HierarchyRows(Func<PrefabLink, IReadOnlySet<Guid>> membersOf)
{
    private readonly List<HierarchyRow> _rows = [];
    // The root starts open and every other node closed.
    private readonly HashSet<Guid> _toggled = [];

    public bool IsOpen(Node node) => _toggled.Contains(node.Id) != (node.Parent is null);

    public void Open(Node node, bool open)
    {
        if (open != (node.Parent is null)) _toggled.Add(node.Id);
        else _toggled.Remove(node.Id);
    }

    /// <summary>Lists the rows again. A filter shows its results open and keeps the state of the nodes for when it is cleared.</summary>
    public IReadOnlyList<HierarchyRow> Update(Node root, HierarchyFilter? filter)
    {
        _rows.Clear();
        Add(root, 0, null);
        return _rows;

        // The members are the nodes that the prefab instance around this one has from its prefab, null outside of one.
        void Add(Node node, int depth, IReadOnlySet<Guid>? members)
        {
            var added = members?.Contains(node.Id) == false;
            if ((members is null || added) && node.Prefab is { } link) members = membersOf(link);
            var hasChildren = false;
            foreach (var child in node.Children)
                if (Shows(child))
                {
                    hasChildren = true;
                    break;
                }
            var open = hasChildren && (filter is not null || IsOpen(node));
            _rows.Add(new(node, depth, hasChildren, open, added));
            if (!open) return;
            foreach (var child in node.Children)
                if (Shows(child)) Add(child, depth + 1, members);
        }

        bool Shows(Node node) => !node.Transient && (filter?.Shown.Contains(node.Id) ?? true);
    }
}
