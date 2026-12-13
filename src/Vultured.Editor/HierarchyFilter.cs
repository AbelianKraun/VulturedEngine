namespace Vultured.Editor;

internal static class TextFilter
{
    /// <summary>Case-insensitive substring match; a blank query matches everything.</summary>
    public static bool Matches(string text, string? query) =>
        string.IsNullOrWhiteSpace(query) || text.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase);
}

/// <summary>The nodes a hierarchy search shows: the matches and every ancestor of a match.</summary>
internal sealed record HierarchyFilter(IReadOnlySet<Guid> Matches, IReadOnlySet<Guid> Shown)
{
    public static Guid[] Selectable(Node root, string query)
    {
        var filter = Create(root, query);
        return [.. SceneEditing.Traverse(root)
            .Where(node => node != root && !node.Transient && (filter is null || filter.Matches.Contains(node.Id)))
            .Select(node => node.Id)];
    }

    /// <summary>Null for a blank query, which shows the whole tree.</summary>
    public static HierarchyFilter? Create(Node root, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        var term = query.Trim();
        var byType = term.StartsWith("t:", StringComparison.OrdinalIgnoreCase);
        var byTag = term.StartsWith("tag:", StringComparison.OrdinalIgnoreCase);
        if (byType || byTag) term = term[(byType ? 2 : 4)..].Trim();
        var components = byType ? ComponentEditing.Types.Where(type =>
            TextFilter.Matches(type.Label, term) || TextFilter.Matches(type.Name, term)).ToArray() : [];
        var matches = new HashSet<Guid>();
        var shown = new HashSet<Guid>();
        if (term.Length > 0) Visit(root);
        return new(matches, shown);

        bool MatchesQuery(Node node)
        {
            if (byTag) return node.Tag is { } tag && TextFilter.Matches(tag, term);
            if (!byType) return TextFilter.Matches(node.Name, term);
            foreach (var component in components)
                if (component.Get(node) is not null) return true;
            foreach (var script in node.Behaviours)
                if (TextFilter.Matches(script, term)) return true;
            return false;
        }

        bool Visit(Node node)
        {
            var show = false;
            foreach (var child in node.Children)
                if (!child.Transient && Visit(child)) show = true;
            if (MatchesQuery(node))
            {
                matches.Add(node.Id);
                show = true;
            }
            if (show) shown.Add(node.Id);
            return show;
        }
    }
}
