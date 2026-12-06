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
    /// <summary>Null for a blank query, which shows the whole tree.</summary>
    public static HierarchyFilter? Create(Node root, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        var matches = new HashSet<Guid>();
        var shown = new HashSet<Guid>();
        Visit(root);
        return new(matches, shown);

        bool Visit(Node node)
        {
            var show = false;
            foreach (var child in node.Children)
                if (!child.Transient && Visit(child)) show = true;
            if (TextFilter.Matches(node.Name, query))
            {
                matches.Add(node.Id);
                show = true;
            }
            if (show) shown.Add(node.Id);
            return show;
        }
    }
}
