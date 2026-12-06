namespace Vultured.Editor;

internal enum SelectionMode { Replace, Add, Toggle }

internal sealed class EditorSelection
{
    private readonly HashSet<Guid> _ids = [];
    public IReadOnlySet<Guid> Ids => _ids;
    public Guid? Active { get; private set; }

    public void Replace(params Guid[] ids) => Apply(ids, SelectionMode.Replace);

    public void Apply(IEnumerable<Guid> ids, SelectionMode mode)
    {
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
        _ids.IntersectWith(existing);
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
}
