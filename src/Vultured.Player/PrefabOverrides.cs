using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Vultured.Player;

[JsonConverter(typeof(JsonStringEnumConverter))]
internal enum PrefabOverrideKind { Changed, Added, Removed }

/// <summary>One way in which a prefab instance differs from its asset.</summary>
/// <param name="Node">The node in the scene, or for a removed node the ID it had there.</param>
/// <param name="Path">What differs, as <see cref="PrefabTree"/> names it.</param>
/// <param name="Placement">
/// The name, position or rotation of the instance's root. They place this instance, so applying or reverting everything leaves them.
/// </param>
internal sealed record PrefabOverride(Guid Node, string Name, string Path, PrefabOverrideKind Kind, JsonNode? Value, JsonNode? PrefabValue, bool Placement)
{
    /// <summary>Whether it is the value at <paramref name="path"/> or part of it, such as one setting of a component.</summary>
    public bool At(string path) => Path == path || Path.StartsWith(path + "/", StringComparison.Ordinal);
}

internal sealed partial class PrefabAssets
{
    /// <summary>The root of the outermost instance <paramref name="node"/> belongs to: the one whose prefab its values are compared with.</summary>
    public static Node? InstanceOf(Node node)
    {
        // A node added to an instance belongs to what it was added to.
        for (var member = node; member is not null; member = member.Parent)
        {
            Node? owner = null;
            for (var above = member; above is not null; above = above.Parent)
                if (above.Prefab?.Ids.ContainsValue(member.Id) == true) owner = above;
            if (owner is not null) return owner;
        }
        return null;
    }

    /// <summary>
    /// The instance <paramref name="id"/> belongs to. An override can also be about a node that the instance no longer has.
    /// </summary>
    public static Node FindInstance(Scene scene, Guid id) =>
        SceneEditing.Traverse(scene.Root).FirstOrDefault(node => node.Id == id) is { } found
            ? InstanceOf(found) ?? throw new ArgumentException($"'{found.Name}' does not belong to a prefab instance.")
            : SceneEditing.Traverse(scene.Root).FirstOrDefault(node => node.Prefab?.Ids.ContainsValue(id) == true)
                ?? throw new ArgumentException($"No node with ID '{id}' exists in this scene.");

    /// <summary>What <paramref name="instance"/> changes in its prefab. It is up to date after <see cref="Resolve(Scene)"/>.</summary>
    public static PrefabOverride[] Overrides(Node instance) => Overrides(SceneSerializer.SaveSubtree(instance), LinkOf(instance));

    private static PrefabOverride[] Overrides(JsonObject instance, PrefabLink link)
    {
        var (local, source) = (new PrefabTree(Unlinked(instance)), Normal(Map(link.Baseline, new(link.Ids))));
        return local.Differences(source).Select(item =>
        {
            var (value, inherited) = (local.Contains(item.Node) ? local.Value(item.Node, item.Path) : null,
                source.Contains(item.Node) ? source.Value(item.Node, item.Path) : null);
            // A field without a value is still a field: only whole nodes, components and behaviours come and go.
            var whole = item.Path == PrefabTree.Node || item.Path.Count(letter => letter == '/') == 1;
            return new PrefabOverride(item.Node, (local.Contains(item.Node) ? local : source).Name(item.Node), item.Path,
                whole && inherited is null ? PrefabOverrideKind.Added : whole && value is null ? PrefabOverrideKind.Removed : PrefabOverrideKind.Changed,
                value, inherited, item.Node == local.Root && item.Path is "name" or "position" or "rotation");
        }).ToArray();
    }

    /// <summary>
    /// The prefabs an override can be applied to: the one of the instance first, then the nested prefabs and base prefabs the
    /// node comes from.
    /// </summary>
    public static string[] Targets(Node instance, PrefabOverride item)
    {
        var anchor = item.Path == PrefabTree.Node && item.Kind == PrefabOverrideKind.Added
            ? SceneEditing.Traverse(instance).First(node => node.Id == item.Node).Parent!.Id : item.Node;
        return Route(LinkOf(instance), item, anchor, id => SceneEditing.Traverse(instance).First(node => node.Id == id).Parent!.Id)
            .Select(step => step.Link.Asset).ToArray();
    }

    /// <summary>Gives <paramref name="instance"/> the values of its prefab again for the overrides <paramref name="select"/> picks.</summary>
    /// <param name="select">Null picks everything except the placement.</param>
    public Node Revert(Node instance, Func<PrefabOverride, bool>? select = null)
    {
        var (current, link) = Current(instance);
        var chosen = Overrides(current.DeepClone().AsObject(), link).Where(select ?? (item => !item.Placement)).ToArray();
        if (chosen.Length == 0) return instance;
        var ids = new Dictionary<Guid, Guid>(link.Ids);
        // A node taken out of the instance can live elsewhere in the scene with its ID: the prefab's comes back as a new one.
        var root = instance;
        while (root.Parent is not null) root = root.Parent;
        var elsewhere = SceneEditing.Traverse(root).Except(SceneEditing.Traverse(instance)).Select(node => node.Id).ToHashSet();
        foreach (var (asset, id) in link.Ids)
            if (elsewhere.Contains(id)) ids[asset] = Guid.NewGuid();
        var renamed = link.Ids.Where(pair => ids[pair.Key] != pair.Value).ToDictionary(pair => pair.Value, pair => ids[pair.Key]);

        var tree = new PrefabTree(Unlinked(current));
        tree.Take(Normal(Map(link.Baseline, ids)), chosen.Select(item => (renamed.GetValueOrDefault(item.Node, item.Node), item.Path)));
        var reverted = tree.Build();
        reverted["prefab"] = SceneSerializer.SavePrefabLink(link with { Ids = ids });
        return Replace(instance, reverted);
    }

    /// <summary>
    /// Writes the overrides <paramref name="select"/> picks to <paramref name="asset"/>, one of their <see cref="Targets"/>,
    /// and brings <paramref name="instance"/> up to date with it. Resolve the scene afterwards for its other instances.
    /// </summary>
    /// <param name="select">Null picks everything that reaches the asset except the placement.</param>
    /// <param name="asset">Null writes to the prefab of the instance.</param>
    public Node Apply(Node instance, Func<PrefabOverride, bool>? select = null, string? asset = null)
    {
        var (current, link) = Current(instance);
        asset ??= link.Asset;
        var local = new PrefabTree(Unlinked(current.DeepClone().AsObject()));
        var chosen = Overrides(current.DeepClone().AsObject(), link).Where(select ?? (_ => true))
            .Select(item => (Item: item, Route: RouteTo(item)))
            // Everything means everything the asset has a place for; what was picked by name has to get there.
            .Where(entry => entry.Route is not null ? select is not null || !Places(entry.Item, entry.Route[^1])
                : select is null ? false : throw new ArgumentException(entry.Item.Path == PrefabTree.Parent
                    ? $"The new parent of '{entry.Item.Name}' is not in {asset}. Apply it to {link.Asset}."
                    : $"'{entry.Item.Path}' of '{entry.Item.Name}' does not come from {asset}. Apply it to {link.Asset}."))
            .ToArray();
        if (chosen.Length == 0) return instance;
        var route = chosen[0].Route!;
        if (chosen.Any(entry => entry.Route![^1].Instance != route[^1].Instance))
            throw new ArgumentException($"This instance contains {asset} more than once. Apply the overrides of one of them at a time.");

        var chain = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var saved = ReadResolved(asset, chain);
        var target = new PrefabTree(SceneSerializer.SaveSubtree(SceneSerializer.LoadSubtree(saved)));
        var inverse = route.Select(step => step.Link.Ids.ToDictionary(pair => pair.Value, pair => pair.Key)).ToArray();
        var toAsset = new Dictionary<Guid, Guid>();
        foreach (var id in local.Subtree(local.Root).Concat(chosen.Select(entry => entry.Item.Node)))
        {
            Guid? inside = id;
            foreach (var step in inverse) inside = inside is { } outer && step.TryGetValue(outer, out var inner) ? inner : null;
            if (inside is { } known) toAsset[id] = known;
        }
        // A node moved below one that the instance added takes that one along.
        var parents = chosen.Where(entry => entry.Item.Path == PrefabTree.Parent).Select(entry => AddedAbove(entry.Item.Node)).OfType<Guid>().ToHashSet();
        parents.ExceptWith(chosen.Where(entry => entry.Item.Path == PrefabTree.Node).Select(entry => entry.Item.Node));
        if (parents.Count > 0)
            chosen = [.. chosen, .. Overrides(current.DeepClone().AsObject(), link)
                .Where(item => item.Path == PrefabTree.Node && parents.Contains(item.Node)).Select(item => (Item: item, Route: (Step[]?)route))];
        var ids = new Dictionary<Guid, Guid>(link.Ids);
        foreach (var added in chosen.Where(entry => entry.Item is { Path: PrefabTree.Node, Kind: PrefabOverrideKind.Added })
            .SelectMany(entry => local.Subtree(entry.Item.Node)).Where(id => !toAsset.ContainsKey(id)))
        {
            // It keeps its ID in the asset, unless the asset has another node by that ID, and in this instance.
            var id = toAsset[added] = target.Contains(added) || saved.ToJsonString().Contains(added.ToString()) ? Guid.NewGuid() : added;
            foreach (var step in route.Skip(1).Reverse()) id = DerivedId(step.Link.Ids[Id(step.Link.Baseline)], id);
            ids[id] = added;
        }

        var from = new PrefabTree(Unlinked(RenameIds(current, id => toAsset.GetValueOrDefault(id, id))));
        target.Take(from, chosen.Select(entry => (toAsset[entry.Item.Node], entry.Item.Path)));
        var updated = target.Build();
        chain.Add(asset);
        _ = Resolve(updated.DeepClone().AsObject(), chain);
        Workspace.Write(FilePath(asset), updated.ToJsonString());

        current["prefab"] = SceneSerializer.SavePrefabLink(link with { Ids = ids });
        return Replace(instance, Resolve(current, new HashSet<string>(StringComparer.OrdinalIgnoreCase)));

        Step[]? RouteTo(PrefabOverride item)
        {
            var anchor = item is { Path: PrefabTree.Node, Kind: PrefabOverrideKind.Added } ? local.ParentOf(item.Node) : item.Node;
            var steps = Route(link, item, anchor, local.ParentOf).ToArray();
            var last = Array.FindIndex(steps, step => step.Link.Asset.Equals(asset, StringComparison.OrdinalIgnoreCase));
            return last < 0 ? null : steps[..(last + 1)];
        }

        Guid? AddedAbove(Guid id)
        {
            Guid? added = null;
            for (var above = local.ParentOf(id); !toAsset.ContainsKey(above); above = local.ParentOf(above)) added = above;
            return added;
        }

        // The root of a nested instance is placed by the prefab around it.
        static bool Places(PrefabOverride item, Step step) => item.Path is "name" or "position" or "rotation" && step.Inside == Id(step.Link.Baseline);
    }

    /// <param name="Inside">The ID of the node within the asset.</param>
    /// <param name="Instance">Tells apart several instances of one asset.</param>
    private sealed record Step(PrefabLink Link, Guid Inside, string Instance);

    /// <summary>As <see cref="Route(PrefabLink, Guid)"/> for an override: a new parent goes only where that parent is.</summary>
    private static IEnumerable<Step> Route(PrefabLink link, PrefabOverride item, Guid anchor, Func<Guid, Guid> parentOf)
    {
        var steps = Route(link, anchor);
        if (item.Path != PrefabTree.Parent) return steps;
        var parent = parentOf(item.Node);
        while (!link.Ids.ContainsValue(parent)) parent = parentOf(parent);
        var there = Route(link, parent).Select(step => step.Instance).ToHashSet();
        return steps.TakeWhile(step => there.Contains(step.Instance));
    }

    /// <summary>From the prefab of an instance down to the one that first defined a node.</summary>
    private static IEnumerable<Step> Route(PrefabLink link, Guid id)
    {
        for (var path = ""; ;)
        {
            var inside = link.Ids.Where(pair => pair.Value == id).Select(pair => (Guid?)pair.Key).FirstOrDefault();
            if (inside is null) yield break;
            path += "/" + link.Ids.GetValueOrDefault(Id(link.Baseline));
            yield return new(link, id = inside.Value, path);
            var next = Walk(link.Baseline).Where(node => node["prefab"] is not null).Select(node => SceneSerializer.ReadPrefabLink(node["prefab"]!))
                .FirstOrDefault(nested => nested.Ids.ContainsValue(id));
            if (next is null) yield break;
            link = next;
        }
    }

    private (JsonObject Snapshot, PrefabLink Link) Current(Node instance)
    {
        _ = LinkOf(instance);
        var current = Resolve(SceneSerializer.SaveSubtree(instance), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        return (current, SceneSerializer.ReadPrefabLink(current["prefab"]!));
    }

    private static PrefabLink LinkOf(Node instance) => instance.Prefab ?? throw new ArgumentException("Select a prefab instance root.");
}
