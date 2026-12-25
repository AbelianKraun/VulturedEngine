using System.Text.Json.Nodes;

namespace Vultured.Player;

/// <summary>
/// A node subtree with its hierarchy pulled apart from the nodes' own values, so two versions of it can be compared and
/// merged node by node. A value is addressed by its path: <c>position</c>, <c>components/pointLight/intensity</c>,
/// <c>behaviours/My.Script</c> or <c>behaviourFields/My.Script/Speed</c>. Three paths stand for the hierarchy.
/// </summary>
internal sealed class PrefabTree
{
    /// <summary>The node itself with everything below it, as the path of an added or removed node.</summary>
    public const string Node = "node";
    public const string Parent = "parent";
    /// <summary>The order of a node's children.</summary>
    public const string Order = "children";

    private const string Components = "components";
    private const string Behaviours = "behaviours";
    private const string BehaviourFields = "behaviourFields";
    private const string Link = "prefab";

    private readonly Dictionary<Guid, JsonObject> _nodes = [];
    private readonly Dictionary<Guid, Guid> _parents = [];
    private readonly Dictionary<Guid, List<Guid>> _children = [];

    public PrefabTree(JsonObject root)
    {
        Root = PrefabAssets.Id(root);
        Visit(root, Guid.Empty);

        void Visit(JsonObject node, Guid parent)
        {
            var id = PrefabAssets.Id(node);
            var entry = new JsonObject();
            foreach (var (key, value) in node)
                if (key != Order) entry[key] = value?.DeepClone();
            _nodes.Add(id, entry);
            _parents.Add(id, parent);
            var children = _children[id] = [];
            foreach (var child in (node[Order] as JsonArray ?? []).OfType<JsonObject>())
            {
                children.Add(PrefabAssets.Id(child));
                Visit(child, id);
            }
        }
    }

    private PrefabTree(Guid root) => Root = root;

    public Guid Root { get; }
    public bool Contains(Guid id) => _nodes.ContainsKey(id);
    public string Name(Guid id) => _nodes[id]["name"]?.GetValue<string>() ?? "Node";
    public Guid ParentOf(Guid id) => _parents[id];

    /// <summary>The node and everything below it, parents first.</summary>
    public IEnumerable<Guid> Subtree(Guid id) => _children[id].SelectMany(Subtree).Prepend(id);

    /// <summary>The value at <paramref name="path"/> of a node: null when it has none.</summary>
    public JsonNode? Value(Guid id, string path) => path switch
    {
        Node => Contains(id) ? JsonValue.Create(Name(id)) : null,
        Parent => JsonValue.Create(_parents[id]),
        Order => new JsonArray([.. _children[id].Select(child => (JsonNode)child)]),
        _ when Part(path, Behaviours) is { } type => Types(_nodes[id][Behaviours]).Contains(type) ? JsonValue.Create(type) : null,
        _ => path.Split('/').Aggregate((JsonNode?)_nodes[id], (value, key) => (value as JsonObject)?[key]),
    };

    /// <summary>
    /// What differs between this tree and <paramref name="source"/>: the node and the path of each value. Below an added or
    /// removed node, component or behaviour nothing more is listed.
    /// </summary>
    public IEnumerable<(Guid Node, string Path)> Differences(PrefabTree source)
    {
        foreach (var id in Subtree(Root))
        {
            if (!source.Contains(id))
            {
                if (source.Contains(_parents[id])) yield return (id, Node);
                continue;
            }
            if (id != Root && _parents[id] != source._parents[id]) yield return (id, Parent);
            foreach (var path in Differences(_nodes[id], source._nodes[id], id == Root)) yield return (id, path);
            if (!SameOrder(_children[id], source._children[id])) yield return (id, Order);
        }
        foreach (var id in source.Subtree(source.Root))
            if (!Contains(id) && Contains(source._parents[id])) yield return (id, Node);
    }

    private static IEnumerable<string> Differences(JsonObject local, JsonObject source, bool root)
    {
        foreach (var key in Keys(local, source))
            switch (key)
            {
                case "id": break;
                case Link:
                    // The rest of the link is bookkeeping that follows the asset.
                    if (!root && Asset(local[key]) != Asset(source[key])) yield return key;
                    break;
                case Components:
                    foreach (var component in Keys(local[key], source[key]))
                    {
                        var (mine, theirs) = (local[key]?[component], source[key]?[component]);
                        if (mine is JsonObject && theirs is JsonObject)
                        {
                            foreach (var field in Keys(mine, theirs))
                                if (!JsonNode.DeepEquals(mine[field], theirs[field])) yield return $"{key}/{component}/{field}";
                        }
                        else if (!JsonNode.DeepEquals(mine, theirs)) yield return $"{key}/{component}";
                    }
                    break;
                case Behaviours:
                    var (attached, inherited) = (Types(local[key]), Types(source[key]));
                    foreach (var type in attached.Except(inherited).Concat(inherited.Except(attached))) yield return $"{key}/{type}";
                    if (!SameOrder(attached, inherited)) yield return key;
                    break;
                case BehaviourFields:
                    foreach (var type in Keys(local[key], source[key]))
                    {
                        if (Types(local[Behaviours]).Contains(type) != Types(source[Behaviours]).Contains(type)) continue;
                        foreach (var field in Keys(local[key]?[type], source[key]?[type]))
                            if (!JsonNode.DeepEquals(local[key]?[type]?[field], source[key]?[type]?[field])) yield return $"{key}/{type}/{field}";
                    }
                    break;
                default:
                    if (!JsonNode.DeepEquals(local[key], source[key])) yield return key;
                    break;
            }
    }

    /// <summary>Makes the values in <paramref name="paths"/> the ones <paramref name="from"/> has, adding and removing nodes as needed.</summary>
    public void Take(PrefabTree from, IEnumerable<(Guid Node, string Path)> paths)
    {
        // Nodes come first and leave last, so that values and parents find the nodes they are about.
        foreach (var (id, path) in paths.OrderBy(item => item.Path switch { Node => from.Contains(item.Node) ? 0 : 3, Parent => 1, Order => 4, _ => 2 }))
            switch (path)
            {
                case Node when from.Contains(id): Add(from, id); break;
                case Node: Remove(from, id); break;
                case Parent:
                    var parent = from._parents[id];
                    var missing = Guid.Empty;
                    for (var above = parent; !Contains(above); above = from._parents[above]) missing = above;
                    if (missing != Guid.Empty) Add(from, missing);
                    _children[_parents[id]].Remove(id);
                    Insert(from, id, parent);
                    break;
                case Order: _children[id] = Arrange(_children[id], from._children[id], _children[id]); break;
                default: Set(_nodes[id], from, id, path); break;
            }
    }

    /// <summary>Gives a node the <paramref name="value"/> at <paramref name="path"/>; null takes it away.</summary>
    public void Put(Guid id, string path, JsonNode? value) => Assign(_nodes[id], path.Split('/'), value);

    private void Add(PrefabTree from, Guid id)
    {
        foreach (var node in from.Subtree(id).Where(node => !Contains(node)))
        {
            _nodes.Add(node, from._nodes[node].DeepClone().AsObject());
            _children[node] = [];
            Insert(from, node, from._parents[node]);
        }
    }

    private void Insert(PrefabTree from, Guid id, Guid parent)
    {
        _parents[id] = parent;
        _children[parent] = Arrange(_children[parent].Append(id), _children[parent], from._children[parent]);
    }

    private void Remove(PrefabTree from, Guid id)
    {
        if (!Contains(id)) return;
        foreach (var child in _children[id].ToArray())
            if (!from.Contains(child)) Remove(from, child);
            else Insert(from, child, from._parents[child] != id && Contains(from._parents[child]) ? from._parents[child] : Root);
        _children[_parents[id]].Remove(id);
        _children.Remove(id);
        _parents.Remove(id);
        _nodes.Remove(id);
    }

    private static void Set(JsonObject node, PrefabTree from, Guid id, string path)
    {
        var source = from._nodes[id];
        if (Part(path, Behaviours) is { } type)
        {
            var (mine, theirs) = (Types(node[Behaviours]), Types(source[Behaviours]));
            var types = Arrange(theirs.Contains(type) ? mine.Append(type) : mine.Where(item => item != type), mine, theirs);
            node[Behaviours] = types.Count == 0 ? null : new JsonArray([.. types.Select(item => (JsonNode)item)]);
            Assign(node, [BehaviourFields, type], source[BehaviourFields]?[type]);
        }
        else if (path == Behaviours)
        {
            var mine = Types(node[Behaviours]);
            node[Behaviours] = new JsonArray([.. Arrange(mine, Types(source[Behaviours]), mine).Select(item => (JsonNode)item)]);
        }
        else Assign(node, path.Split('/'), from.Value(id, path));
    }

    internal static void Assign(JsonObject target, ReadOnlySpan<string> path, JsonNode? value)
    {
        if (path.Length > 1)
        {
            if (target[path[0]] is not JsonObject inner)
            {
                if (value is null) return;
                target[path[0]] = inner = [];
            }
            Assign(inner, path[1..], value);
            // An empty set of script values is saved as none.
            if (inner.Count == 0 && path[0] == BehaviourFields) target.Remove(path[0]);
        }
        else if (value is null) target.Remove(path[0]);
        else target[path[0]] = value.DeepClone();
    }

    /// <summary>
    /// <paramref name="local"/> brought up to <paramref name="latest"/>: what it did not change since <paramref name="baseline"/>
    /// takes the latest value, in the hierarchy too.
    /// </summary>
    public static PrefabTree Merge(PrefabTree baseline, PrefabTree local, PrefabTree latest)
    {
        var merged = new PrefabTree(local.Root);
        var changed = local.Differences(baseline).Where(item => item.Path != Order).Select(item => item.Node).ToHashSet();
        foreach (var id in local.Subtree(local.Root))
        {
            // A node the asset dropped stays only when the instance added or changed it.
            if (!latest.Contains(id) && baseline.Contains(id) && !changed.Contains(id)) continue;
            var before = baseline._nodes.GetValueOrDefault(id);
            var after = latest._nodes.GetValueOrDefault(id);
            Keep(id, after is null ? local._nodes[id].DeepClone().AsObject() : MergeNode(before ?? [], local._nodes[id], after),
                before is not null && after is not null && local._parents[id] == baseline._parents[id] ? latest._parents[id] : local._parents[id]);
        }
        // Parents come first, so what the asset adds below a node that the instance removed stays out with it.
        foreach (var id in latest.Subtree(latest.Root))
            if (!merged.Contains(id) && !baseline.Contains(id) && merged.Contains(latest._parents[id]))
                Keep(id, latest._nodes[id].DeepClone().AsObject(), latest._parents[id]);

        var groups = merged._parents.Where(pair => pair.Key != merged.Root)
            .ToLookup(pair => merged.Contains(pair.Value) ? pair.Value : merged.Root, pair => pair.Key);
        foreach (var id in merged._nodes.Keys)
        {
            foreach (var child in groups[id]) merged._parents[child] = id;
            var (before, mine, after) = (baseline._children.GetValueOrDefault(id) ?? [], local._children.GetValueOrDefault(id) ?? [],
                latest._children.GetValueOrDefault(id) ?? []);
            merged._children[id] = SameOrder(mine, before) ? Arrange(groups[id], after, mine) : Arrange(groups[id], mine, after);
        }
        return merged;

        void Keep(Guid id, JsonObject node, Guid parent)
        {
            merged._nodes.Add(id, node);
            merged._parents.Add(id, id == merged.Root ? Guid.Empty : parent);
        }
    }

    private static JsonObject MergeNode(JsonObject before, JsonObject local, JsonObject after)
    {
        var result = new JsonObject();
        foreach (var key in Keys(local, after))
            Put(result, key, key switch
            {
                Link => (Asset(before[key]) == Asset(local[key]) ? after[key] : local[key])?.DeepClone(),
                Components => MergeKeys(before[key], local[key], after[key], (mine, theirs, latest) =>
                    mine is JsonObject && theirs is JsonObject && latest is JsonObject
                        ? MergeKeys(mine, theirs, latest, Override) : Override(mine, theirs, latest)),
                Behaviours => MergeTypes(Types(before[key]), Types(local[key]), Types(after[key])),
                BehaviourFields => MergeKeys(before[key], local[key], after[key], (mine, theirs, latest) =>
                    MergeKeys(mine, theirs, latest, Override) is { Count: > 0 } fields ? fields : null) is { Count: > 0 } types ? types : null,
                _ => Override(before[key], local[key], after[key]),
            });
        return result;
    }

    // A missing side means "no values", not an override of them all.
    private static JsonObject? MergeKeys(JsonNode? before, JsonNode? local, JsonNode? after, Func<JsonNode?, JsonNode?, JsonNode?, JsonNode?> merge)
    {
        if (local is null && after is null) return null;
        var result = new JsonObject();
        foreach (var key in Keys(local, after)) Put(result, key, merge(before?[key], local?[key], after?[key]));
        return result;
    }

    private static JsonArray? MergeTypes(List<string> before, List<string> local, List<string> after)
    {
        var types = after.Except(before.Except(local)).Union(local.Except(before.Except(after)));
        var merged = SameOrder(local, before) ? Arrange(types, after, local) : Arrange(types, local, after);
        return merged.Count == 0 ? null : new JsonArray([.. merged.Select(type => (JsonNode)type)]);
    }

    private static JsonNode? Override(JsonNode? before, JsonNode? local, JsonNode? after) =>
        (JsonNode.DeepEquals(before, local) ? after : local)?.DeepClone();

    private static void Put(JsonObject target, string key, JsonNode? value)
    {
        if (value is not null) target[key] = value;
    }

    /// <summary>The subtree as saved nodes again.</summary>
    public JsonObject Build()
    {
        var built = 0;
        var tree = Write(Root);
        return built == _nodes.Count ? tree : throw new InvalidDataException("Prefab overrides create a hierarchy cycle.");

        JsonObject Write(Guid id)
        {
            built++;
            var node = _nodes[id].DeepClone().AsObject();
            node[Order] = new JsonArray([.. _children[id].Select(child => (JsonNode)Write(child))]);
            return node;
        }
    }

    /// <summary>The members in the order of <paramref name="first"/>, each one it lacks placed after its predecessor in <paramref name="second"/>.</summary>
    private static List<T> Arrange<T>(IEnumerable<T> members, List<T> first, List<T> second) where T : notnull
    {
        var all = members.Distinct().ToList();
        var left = all.ToHashSet();
        var order = first.Where(left.Remove).ToList();
        for (var index = 0; index < second.Count; index++)
        {
            if (!left.Remove(second[index])) continue;
            var place = 0;
            for (var before = index - 1; before >= 0 && place == 0; before--) place = order.IndexOf(second[before]) + 1;
            order.Insert(place, second[index]);
        }
        order.AddRange(all.Where(left.Contains));
        return order;
    }

    private static bool SameOrder<T>(List<T> first, List<T> second) => first.Intersect(second).SequenceEqual(second.Intersect(first));

    private static List<string> Types(JsonNode? behaviours) => (behaviours as JsonArray ?? []).Select(type => type!.GetValue<string>()).Distinct().ToList();

    private static string? Asset(JsonNode? link) => link?["asset"]?.GetValue<string>();

    private static IEnumerable<string> Keys(JsonNode? first, JsonNode? second) =>
        (first as JsonObject ?? []).Select(entry => entry.Key).Union((second as JsonObject ?? []).Select(entry => entry.Key));

    /// <summary>What follows <paramref name="group"/> in a path below it, or null.</summary>
    private static string? Part(string path, string group) =>
        path.StartsWith(group + "/", StringComparison.Ordinal) ? path[(group.Length + 1)..] : null;
}
