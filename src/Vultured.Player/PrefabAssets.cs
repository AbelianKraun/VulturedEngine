using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Vultured.Player;

internal sealed partial class PrefabAssets(ProjectAssets assets)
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

    /// <summary>Writes a <see cref="PrefabDocument"/> back and returns the contents of the file. An unedited one leaves the file as it is.</summary>
    public string Save(string key, Scene document)
    {
        var path = FilePath(key);
        var saved = File.Exists(path) ? Workspace.Read(path) : null;
        var before = saved is null ? null : JsonNode.Parse(saved)!.AsObject();
        var root = PrefabDocument.Adopt(document, before is null ? document.Root.Children.First(node => !node.Transient).Id : Id(before));
        var data = SceneSerializer.SaveSubtree(root);
        var chain = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { key };
        if (before is not null && JsonNode.DeepEquals(data, SceneSerializer.SaveSubtree(SceneSerializer.LoadSubtree(Resolve(before, chain)))))
            return saved!;
        _ = Resolve(data.DeepClone().AsObject(), chain);
        var json = data.ToJsonString();
        Workspace.Write(path, json, durable: true);
        return json;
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
        foreach (var node in SceneEditing.Traverse(root))
        {
            node.PrefabSource = node.Prefab?.Asset;
            node.Prefab = null;
        }
        return root;
    }

    /// <summary>
    /// The saved form of a subtree the game spawned, ready to be authored: what came from a prefab and still has all its
    /// nodes is an instance of it again, whose changes are overrides. The rest are plain nodes.
    /// </summary>
    public JsonObject Relink(JsonObject spawned)
    {
        const string source = "prefabSource";
        var node = spawned.DeepClone().AsObject();
        if (node[source]?.GetValue<string>() is { } key && Instance(key) is { } instance)
        {
            var (own, linked) = (Walk(node).ToArray(), Walk(instance).ToArray());
            if (own.Select(Children).SequenceEqual(linked.Select(Children)))
            {
                var ids = linked.Zip(own).ToDictionary(pair => Id(pair.First), pair => Id(pair.Second));
                foreach (var (mine, theirs) in own.Zip(Walk(RenameIds(instance, id => ids.GetValueOrDefault(id, id)))))
                    if (theirs["prefab"] is { } link) mine["prefab"] = link.DeepClone();
                foreach (var each in own) each.Remove(source);
                return node;
            }
        }
        node.Remove(source);
        if (node["children"] is JsonArray children)
            node["children"] = new JsonArray([.. children.OfType<JsonObject>().Select(child => (JsonNode)Relink(child))]);
        return node;

        static int Children(JsonObject item) => (item["children"] as JsonArray)?.Count ?? 0;

        JsonObject? Instance(string asset)
        {
            try { return SceneSerializer.SaveSubtree(InstanceFactory(asset)()); }
            // A prefab registered by a script has no file.
            catch (Exception error) when (error is IOException or ArgumentException or InvalidDataException) { return null; }
        }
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
            var latest = ReadResolved(link.Asset, chain);
            var ids = new Dictionary<Guid, Guid>(link.Ids) { [Id(latest)] = Id(current) };
            var after = Map(latest, ids);
            if (!JsonNode.DeepEquals(link.Baseline, latest))
                current = PrefabTree.Merge(Normal(Map(link.Baseline, ids)), Normal(current), Normal(after)).Build();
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

    /// <summary>
    /// Nodes as this version saves them, without the root's own link. Files written before a property
    /// existed lack its default, which is not a difference.
    /// </summary>
    private static PrefabTree Normal(JsonObject source) => new(Unlinked(SceneSerializer.SaveSubtree(SceneSerializer.LoadSubtree(source))));

    private static JsonObject Unlinked(JsonObject source)
    {
        source.Remove("prefab");
        return source;
    }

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
            foreach (var (section, settings) in components)
                foreach (var (holder, key) in NodeReferences(section, settings).ToArray()) Rewrite(holder, key);
        }
        return copy;

        void Rewrite(JsonNode? obj, string key)
        {
            if (obj?[key] is { } value && Guid.TryParse(value.GetValue<string>(), out var old))
                obj[key] = map(old).ToString();
        }
    }

    /// <summary>Where the settings of a component name other nodes. A node value of a graph is the whole object that holds <see cref="ScriptValue.NodeKey"/>.</summary>
    internal static IEnumerable<(JsonObject Holder, string Key)> NodeReferences(string section, JsonNode? settings)
    {
        if (settings is not JsonObject component) yield break;
        string[] keys = section switch
        {
            "joint" or "joint2D" => ["bodyA", "bodyB"],
            "follower" => ["pathNode"],
            "camera" => ["monitorNode"],
            "camera2D" => ["targetNode"],
            "virtualCamera" => ["followNode", "lookAtNode", "pathNode"],
            "photoMode" => ["subjectNode"],
            "dialogue" => ["actorNode"],
            "ripple" => ["waterNode"],
            "electricArc" => ["endNode", "pathNode"],
            "cable" => ["startNode", "endNode"],
            _ => [],
        };
        foreach (var key in keys) yield return (component, key);
        var (list, first, second) = section == "cutscene" ? ("steps", "targetNode", "toNode") : ("constraints", "targetNode", "poleNode");
        if (section is "cutscene" or "animator")
            foreach (var item in (component[list] as JsonArray ?? []).OfType<JsonObject>())
            {
                yield return (item, first);
                yield return (item, second);
            }
        if (section is "stateMachine" or "behaviourTree")
            foreach (var (_, value) in component["values"] as JsonObject ?? [])
                if (value is JsonObject reference && reference.ContainsKey(ScriptValue.NodeKey)) yield return (reference, ScriptValue.NodeKey);
    }

    private static IEnumerable<JsonObject> Walk(JsonObject root)
    {
        yield return root;
        if (root["children"] is not JsonArray children) yield break;
        foreach (var child in children.OfType<JsonObject>())
            foreach (var descendant in Walk(child))
                yield return descendant;
    }

    internal static Guid Id(JsonObject node) => Guid.Parse(node["id"]!.GetValue<string>());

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
