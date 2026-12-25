using System.Numerics;

namespace Vultured.Editor;

internal enum SelectionMode { Replace, Add, Toggle }

internal sealed class EditorSelection
{
    private readonly HashSet<Guid> _ids = [];
    public IReadOnlySet<Guid> Ids => _ids;
    public Guid? Active { get; private set; }
    public long Revision { get; private set; }

    public void Replace(params Guid[] ids) => Apply(ids, SelectionMode.Replace);

    public void Apply(IEnumerable<Guid> ids, SelectionMode mode)
    {
        Revision++;
        if (mode == SelectionMode.Replace)
        {
            _ids.Clear();
            Active = null;
        }
        foreach (var id in ids)
        {
            if (mode == SelectionMode.Toggle && _ids.Remove(id)) continue;
            _ids.Add(id);
            Active = id;
        }
        if (Active is { } active && !_ids.Contains(active))
            Active = _ids.Count == 0 ? null : _ids.First();
    }

    public void Retain(IReadOnlySet<Guid> existing)
    {
        var count = _ids.Count;
        _ids.IntersectWith(existing);
        if (count != _ids.Count) Revision++;
        if (Active is { } active && !_ids.Contains(active))
            Active = _ids.Count == 0 ? null : _ids.First();
    }

    public static IEnumerable<Node> Roots(IEnumerable<Node> nodes, IReadOnlySet<Guid> ids)
    {
        foreach (var node in nodes)
        {
            var parent = node.Parent;
            while (parent is not null && !ids.Contains(parent.Id)) parent = parent.Parent;
            if (parent is null) yield return node;
        }
    }

    /// <summary>What a drag of <paramref name="dragged"/> moves onto <paramref name="target"/>: the selection when it is part of it. Nothing when the target is moved too.</summary>
    public static Node[] Dropped(Scene scene, IReadOnlySet<Guid> selected, Guid dragged, Node target)
    {
        var moving = SceneEditing.Traverse(scene.Root).Where(node => node.Parent is not null
            && (selected.Contains(dragged) ? selected.Contains(node.Id) : node.Id == dragged)).ToArray();
        var ids = moving.Select(node => node.Id).ToHashSet();
        for (var node = target; node is not null; node = node.Parent)
            if (ids.Contains(node.Id)) return [];
        return [.. Roots(moving, ids)];
    }

    public static string? GroupIssue(IReadOnlyList<Node> roots) =>
        roots.Count < 2 ? "Select at least two objects to group."
        : roots[0].Parent is null || roots.Any(node => node.Parent != roots[0].Parent)
            ? "Select objects with the same parent to keep their transforms." : null;

    public static Node GroupSiblings(IReadOnlyList<Node> roots)
    {
        if (GroupIssue(roots) is { } issue) throw new InvalidOperationException(issue);
        var parent = roots[0].Parent!;
        var chosen = roots.ToHashSet();
        var ordered = parent.Children.Where(chosen.Contains).ToArray();
        var index = parent.Children.TakeWhile(node => node != ordered[0]).Count();
        var centre = Vector3.Zero;
        foreach (var node in ordered) centre += node.Transform.Position / ordered.Length;
        var group = parent.Insert(index, new Node(NodeClipboard.UniqueName(parent, "Group")));
        group.Transform.Position = centre;
        foreach (var node in ordered)
        {
            group.Add(node);
            node.Transform.Position -= centre;
        }
        return group;
    }
}
