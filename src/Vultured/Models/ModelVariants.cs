namespace Vultured;

/// <summary>The material variants of the models a subtree draws. A variant is part of each Mesh Renderer's material key.</summary>
internal static class ModelVariants
{
    /// <param name="read">The variants of a model asset.</param>
    public static string[] List(Node node, Func<string, IReadOnlyList<string>> read) =>
        [.. Parts(node).Select(part => part.Key.Asset).Distinct(StringComparer.Ordinal).SelectMany(read).Distinct(StringComparer.Ordinal)];

    /// <summary>The variant the first part with one shows, or null.</summary>
    public static string? Current(Node node) => Parts(node).Select(part => part.Key.Variant).FirstOrDefault(variant => variant is not null);

    /// <summary>Changes the keys of the parts whose model has the variant and returns the changed ones. Null goes back to the models' own materials.</summary>
    /// <param name="change">Says no for a part that keeps what it draws.</param>
    /// <exception cref="ArgumentException">No model below the node has the variant.</exception>
    public static MeshRenderer[] Set(Node node, string? variant, Func<string, IReadOnlyList<string>> read, Func<MeshRenderer, bool>? change = null)
    {
        var parts = Parts(node).Where(part => variant is null || read(part.Key.Asset).Contains(variant, StringComparer.Ordinal)).ToArray();
        if (parts.Length == 0 && variant is not null) throw new ArgumentException($"No model under '{node.Name}' has the variant '{variant}'.", nameof(variant));
        var changed = parts.Where(part => part.Key.Variant != variant && change?.Invoke(part.Renderer) != false).ToArray();
        foreach (var (renderer, key) in changed)
            renderer.Settings = renderer.Settings with { Material = (key with { Variant = variant }).ToString() };
        return [.. changed.Select(part => part.Renderer)];
    }

    private static IEnumerable<(MeshRenderer Renderer, ModelPartKey Key)> Parts(Node node)
    {
        if (node.MeshRenderer is { } renderer && ModelPartKey.TryParse(renderer.Settings.Material, out var key)) yield return (renderer, key);
        foreach (var child in node.Children)
            foreach (var part in Parts(child)) yield return part;
    }
}
