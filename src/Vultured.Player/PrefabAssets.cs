using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Vultured.Player;

internal sealed class PrefabAssets(ProjectAssets assets)
{
    public const string Extension = ".prefab.json";

    public string Create(string key, Node node)
    {
        if (node.Parent is null) throw new InvalidOperationException("Select a node below the scene root.");
        var data = SceneSerializer.SaveSubtree(node);
        var path = FilePath(key);
        _ = Resolve(data.DeepClone().AsObject(), new HashSet<string>(StringComparer.OrdinalIgnoreCase) { key });
        Workspace.Write(path, data.ToJsonString(), overwrite: false);
        return key;
    }

    public Node Instantiate(Scene scene, string key, Guid? parent = null) =>
        NodeClipboard.Paste(scene, parent, InstanceFactory(key)());

    /// <summary>Resolve once per stroke. Each placement receives fresh IDs and its own overrides.</summary>
    public Func<Node> InstanceFactory(string key)
    {
        var source = ReadResolved(key, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        return () =>
        {
            var ids = new Dictionary<Guid, Guid> { [Id(source)] = Guid.NewGuid() };
            var snapshot = Map(source, ids);
            snapshot["prefab"] = SceneSerializer.SavePrefabLink(new(key, source, ids));
            return SceneSerializer.LoadSubtree(snapshot);
        };
    }

    /// <summary>A prefab as the game spawns it: its linked prefabs merged in, and no links to assets left.</summary>
    public Node ReadSpawnable(string key)
    {
        var root = InstanceFactory(key)();
        foreach (var node in SceneEditing.Traverse(root)) node.Prefab = null;
        return root;
    }

    public Scene Resolve(Scene scene)
    {
        foreach (var child in scene.Root.Children.ToArray())
            Refresh(child, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        var ids = new HashSet<Guid>();
        foreach (var node in SceneEditing.Traverse(scene.Root))
            if (!ids.Add(node.Id)) throw new InvalidDataException($"Prefab resolution produced duplicate node ID '{node.Id}'.");
        return scene;
    }

    private void Refresh(Node node, HashSet<string> chain)
    {
        if (node.Prefab is not null)
        {
            Replace(node, Resolve(SceneSerializer.SaveSubtree(node), chain));
            return;
        }
        foreach (var child in node.Children.Where(child => !child.Transient).ToArray()) Refresh(child, chain);
    }

    public Node Revert(Node instance)
    {
        var link = instance.Prefab ?? throw new ArgumentException("Select a prefab instance root.");
        var source = ReadResolved(link.Asset, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        var ids = new Dictionary<Guid, Guid>(link.Ids) { [Id(source)] = instance.Id };
        var snapshot = Map(source, ids);
        snapshot["prefab"] = SceneSerializer.SavePrefabLink(new(link.Asset, source, ids));
        return Replace(instance, snapshot);
    }

    public Node Apply(Node instance)
    {
        var link = instance.Prefab ?? throw new ArgumentException("Select a prefab instance root.");
        var current = Resolve(SceneSerializer.SaveSubtree(instance), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        var updated = SceneSerializer.ReadPrefabLink(current["prefab"]!);
        var baseline = updated.Baseline;
        var inverse = updated.Ids.ToDictionary(pair => pair.Value, pair => pair.Key);
        current["prefab"] = null;
        var source = RenameIds(current, id => inverse.GetValueOrDefault(id, id));
        source["prefab"] = baseline["prefab"]?.DeepClone();
        var resolved = Resolve(source.DeepClone().AsObject(), new HashSet<string>(StringComparer.OrdinalIgnoreCase) { link.Asset });
        Workspace.Write(FilePath(link.Asset), source.ToJsonString());
        var ids = new Dictionary<Guid, Guid>(updated.Ids);
        foreach (var node in Walk(source))
            ids.TryAdd(Id(node), Id(node));
        var snapshot = Map(resolved, ids);
        snapshot["prefab"] = SceneSerializer.SavePrefabLink(new(link.Asset, resolved, ids));
        return Replace(instance, snapshot);
    }

    internal IEnumerable<string> Dependencies(IEnumerable<string> roots)
    {
        var pending = new Queue<string>(roots);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryDequeue(out var key))
        {
            key = key.Replace((char)92, (char)47);
            if (!visited.Add(key)) continue;
            yield return key;
            var data = JsonNode.Parse(Workspace.Read(FilePath(key)))!.AsObject();
            foreach (var node in Walk(data))
                if (node["prefab"] is { } link) pending.Enqueue(SceneSerializer.ReadPrefabLink(link).Asset);
        }
    }

    private JsonObject ReadResolved(string key, HashSet<string> chain)
    {
        if (!chain.Add(key)) throw new InvalidDataException($"Cyclic prefab reference to '{key}'.");
        try { return Resolve(JsonNode.Parse(Workspace.Read(FilePath(key)))!.AsObject(), chain); }
        finally { chain.Remove(key); }
    }

    private JsonObject Resolve(JsonObject current, HashSet<string> chain)
    {
        if (current["prefab"] is { } data)
        {
            var link = SceneSerializer.ReadPrefabLink(data);
            var baseline = link.Baseline;
            var latest = ReadResolved(link.Asset, chain);
            var ids = new Dictionary<Guid, Guid>(link.Ids) { [Id(latest)] = Id(current) };
            var before = Map(baseline, ids);
            var after = Map(latest, ids);
            before.Remove("prefab");
            after.Remove("prefab");
            current.Remove("prefab");
            current = MergeTree(before, current, after);
            current["prefab"] = SceneSerializer.SavePrefabLink(new(link.Asset, latest, ids));
        }
        if (current["children"] is JsonArray children)
            for (var index = 0; index < children.Count; index++)
            {
                var child = children[index]!.AsObject();
                var resolved = Resolve(child, chain);
                if (!ReferenceEquals(resolved, child)) children[index] = resolved;
            }
        return current;
    }

    private static JsonNode? Merge(JsonNode? baseline, JsonNode? instance, JsonNode? latest)
    {
        if (JsonNode.DeepEquals(instance, baseline)) return latest?.DeepClone();
        if (baseline is not JsonObject before || instance is not JsonObject local || latest is not JsonObject after)
            return instance?.DeepClone();

        var result = new JsonObject();
        foreach (var key in before.Select(entry => entry.Key).Union(local.Select(entry => entry.Key)).Union(after.Select(entry => entry.Key)))
        {
            var merged = key switch
            {
                "prefab" => Override(before[key], local[key], after[key]),
                "behaviourFields" => MergeScriptFields(before[key], local[key], after[key]),
                _ => Merge(before[key], local[key], after[key]),
            };
            if (merged is not null) result[key] = merged;
        }
        return result;
    }

    // Nodes save only the values that differ from the script, so a missing entry means "no values", not an override of them all.
    private static JsonObject? MergeScriptFields(JsonNode? baseline, JsonNode? instance, JsonNode? latest)
    {
        var result = new JsonObject();
        foreach (var type in Keys(baseline, instance, latest))
        {
            var (before, local, after) = (baseline?[type], instance?[type], latest?[type]);
            var fields = new JsonObject();
            foreach (var field in Keys(before, local, after))
                if (Override(before?[field], local?[field], after?[field]) is { } value) fields[field] = value;
            if (fields.Count > 0) result[type] = fields;
        }
        return result.Count > 0 ? result : null;

        static IEnumerable<string> Keys(params JsonNode?[] sides) =>
            sides.OfType<JsonObject>().SelectMany(side => side.Select(entry => entry.Key)).Distinct();
    }

    private static JsonNode? Override(JsonNode? baseline, JsonNode? instance, JsonNode? latest) =>
        (JsonNode.DeepEquals(baseline, instance) ? latest : instance)?.DeepClone();

    // Merge parent and node fields independently so edits follow nodes moved by the asset or instance.
    private static JsonObject MergeTree(JsonObject baseline, JsonObject instance, JsonObject latest)
    {
        if (JsonNode.DeepEquals(baseline, instance)) return latest.DeepClone().AsObject();
        var before = Flatten(baseline);
        var local = Flatten(instance);
        var after = Flatten(latest);
        var nodes = new Dictionary<Guid, JsonObject>();
        var rootId = Id(instance);
        foreach (var id in after.Keys.Union(local.Keys))
            if (Merge(before.GetValueOrDefault(id), local.GetValueOrDefault(id), after.GetValueOrDefault(id)) is JsonObject node)
                nodes.Add(id, node);

        var children = new Dictionary<Guid, List<JsonObject>>();
        foreach (var (id, node) in nodes)
        {
            if (id == rootId) continue;
            var parent = ReadParent(node);
            if (!nodes.ContainsKey(parent)) parent = rootId;
            if (!children.TryGetValue(parent, out var group)) children[parent] = group = [];
            group.Add(node);
        }

        var visited = new HashSet<Guid>();
        var tree = Build(nodes[rootId]);
        if (visited.Count != nodes.Count) throw new InvalidDataException("Prefab overrides create a hierarchy cycle.");
        return tree;

        JsonObject Build(JsonObject node)
        {
            var id = Id(node);
            visited.Add(id);
            node.Remove("$parent");
            node.Remove("$index");
            var ordered = new JsonArray();
            if (children.TryGetValue(id, out var group))
                foreach (var child in group.OrderBy(item => item["$index"]!.GetValue<int>()))
                    ordered.Add(Build(child));
            node["children"] = ordered;
            return node;
        }
    }

    private static Dictionary<Guid, JsonObject> Flatten(JsonObject root)
    {
        var nodes = new Dictionary<Guid, JsonObject>();
        Visit(root, Guid.Empty, 0);
        return nodes;

        void Visit(JsonObject node, Guid parent, int index)
        {
            var id = Id(node);
            var entry = new JsonObject();
            foreach (var (key, value) in node)
                if (key != "children") entry[key] = value?.DeepClone();
            entry["$parent"] = parent.ToString();
            entry["$index"] = index;
            nodes.Add(id, entry);
            if (node["children"] is JsonArray children)
                for (var child = 0; child < children.Count; child++)
                    Visit(children[child]!.AsObject(), id, child);
        }
    }

    private static Guid ReadParent(JsonObject entry) => Guid.Parse(entry["$parent"]!.GetValue<string>());

    private static JsonObject Map(JsonObject source, Dictionary<Guid, Guid> ids)
    {
        var root = ids[Id(source)];
        foreach (var node in Walk(source))
        {
            var id = Id(node);
            if (!ids.ContainsKey(id)) ids.Add(id, DerivedId(root, id));
        }
        return RenameIds(source, id => ids.GetValueOrDefault(id, id));
    }

    internal static JsonObject RenameIds(JsonObject source, Func<Guid, Guid> map)
    {
        var copy = source.DeepClone().AsObject();
        foreach (var node in Walk(copy))
        {
            node["id"] = map(Id(node)).ToString();
            if (node["prefab"] is { } prefab)
            {
                var link = SceneSerializer.ReadPrefabLink(prefab);
                node["prefab"] = SceneSerializer.SavePrefabLink(link with
                {
                    Ids = link.Ids.ToDictionary(pair => pair.Key, pair => map(pair.Value)),
                });
            }
            if (node["behaviourFields"] is JsonObject behaviours)
                foreach (var (_, fields) in behaviours)
                    foreach (var (_, value) in fields as JsonObject ?? [])
                        if (value is JsonObject reference) Rewrite(reference, ScriptValue.NodeKey);
            if (node["components"] is not JsonObject components) continue;
            Rewrite(components["joint"], "bodyA");
            Rewrite(components["joint"], "bodyB");
            Rewrite(components["joint2D"], "bodyA");
            Rewrite(components["joint2D"], "bodyB");
            Rewrite(components["follower"], "pathNode");
            Rewrite(components["camera"], "monitorNode");
            Rewrite(components["camera2D"], "targetNode");
            foreach (var key in new[] { "followNode", "lookAtNode", "pathNode" }) Rewrite(components["virtualCamera"], key);
            Rewrite(components["ripple"], "waterNode");
            Rewrite(components["electricArc"], "endNode");
            Rewrite(components["electricArc"], "pathNode");
            foreach (var constraint in components["animator"]?["constraints"] as JsonArray ?? [])
            {
                Rewrite(constraint, "targetNode");
                Rewrite(constraint, "poleNode");
            }
        }
        return copy;

        void Rewrite(JsonNode? obj, string key)
        {
            if (obj?[key] is { } value && Guid.TryParse(value.GetValue<string>(), out var old))
                obj[key] = map(old).ToString();
        }
    }

    private static IEnumerable<JsonObject> Walk(JsonObject root)
    {
        yield return root;
        if (root["children"] is not JsonArray children) yield break;
        foreach (var child in children.OfType<JsonObject>())
            foreach (var descendant in Walk(child))
                yield return descendant;
    }

    private static Guid Id(JsonObject node) => Guid.Parse(node["id"]!.GetValue<string>());

    internal static Guid DerivedId(Guid scope, Guid source)
    {
        Span<byte> input = stackalloc byte[32];
        scope.TryWriteBytes(input);
        source.TryWriteBytes(input[16..]);
        return new Guid(SHA256.HashData(input).AsSpan(0, 16));
    }

    private string FilePath(string key)
    {
        if (!key.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Expected an Assets path ending in {Extension}.");
        return assets.TextureFile(key);
    }

    private static Node Replace(Node old, JsonObject snapshot)
    {
        var node = SceneSerializer.LoadSubtree(snapshot);
        var parent = old.Parent ?? throw new InvalidOperationException("The scene root cannot be a prefab instance.");
        var index = parent.Children.ToList().IndexOf(old);
        parent.Remove(old);
        return parent.Insert(index, node);
    }
}
