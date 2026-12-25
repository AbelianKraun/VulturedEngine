using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

/// <summary>
/// One value the user changed while the game ran, or an object the game had spawned and the user changed.
/// </summary>
/// <param name="Id">Names the change in the list and on the command line, the same until the next Play.</param>
/// <param name="Scene">The scene, or the path of the material asset.</param>
/// <param name="Node">Empty for a setting of the scene or of the material.</param>
/// <param name="Path">Where the value is, as in <see cref="PrefabTree"/>; <see cref="PrefabTree.Node"/> for a spawned object.</param>
/// <param name="Name">The node's name.</param>
/// <param name="Value">The value the user gave. Null takes it away, so the default applies.</param>
internal sealed record PlayChange(int Id, string Scene, Guid Node, string Path, string Name, JsonNode? Value)
{
    /// <summary>What the scene has in place of <see cref="Value"/> while it is edited.</summary>
    public JsonNode? Authored { get; init; }

    /// <summary>The spawned object as it was at the user's last change, and the node it hung from; null for a value.</summary>
    public JsonObject? Spawned { get; init; }
    public Guid Parent { get; init; }

    public bool IsMaterial => ProjectAssets.IsMaterial(Scene);

    public string Label
    {
        get
        {
            if (Spawned is not null) return "New object";
            if (Node == Guid.Empty) return string.Join(", ", Path.Split('/').Select((part, index) => index == 0 ? ComponentEditing.FieldLabel(part) : ComponentEditing.InSentence(ComponentEditing.FieldLabel(part))));
            return Path.Split('/') is [var transform and ("position" or "scale"), var axis]
                ? $"{ComponentEditing.FieldLabel(transform)} {axis.ToUpperInvariant()}"
                : EditorApp.OverrideLabel(new(Node, Name, Path, PrefabOverrideKind.Changed, null, null, false));
        }
    }
}

/// <summary>
/// What the user changed in the scenes of a running game, by node and property. It is told only about the user's edits, so
/// what the game changes by itself is never in it. Keeping a change writes its value into the edited scene.
/// </summary>
/// <param name="authored">The scene as it is edited, by name.</param>
/// <param name="material">The saved settings of a material asset, by path.</param>
internal sealed class PlayChanges(Func<string, Scene> authored, Func<string, JsonObject> material)
{
    private readonly List<PlayChange> _changes = [];
    private readonly HashSet<(string Scene, Guid Node, string Path)> _pins = [];
    private readonly Dictionary<string, (PrefabTree Tree, JsonObject Settings)> _authored = new(StringComparer.Ordinal);
    private int _last;
    /// <summary>What <see cref="List"/> found last; null after a change. The panels ask every frame.</summary>
    private IReadOnlyList<PlayChange>? _listed;

    public bool Any => _changes.Count > 0;

    /// <summary>The changes that would alter the edited scene, in the order the user made them.</summary>
    public IReadOnlyList<PlayChange> List()
    {
        if (_listed is { } listed) return listed;
        var found = new List<PlayChange>();
        foreach (var change in _changes)
        {
            if (change.Spawned is not null)
            {
                found.Add(change);
                continue;
            }
            var (tree, settings) = AuthoredOf(change.Scene);
            var value = change.Node == Guid.Empty ? At(settings, change.Path) : tree.Value(change.Node, change.Path);
            if (!JsonNode.DeepEquals(value, change.Value)) found.Add(change with { Authored = value });
        }
        return _listed = found;
    }

    /// <summary>Whether the user changed something of a node at <paramref name="path"/> or below it.</summary>
    public bool Changed(string scene, Guid node, string path) => _changes.Any(change => change.Scene == scene
        && (change.Spawned is null ? change.Node == node && Covers(path, change.Path) : _edited.Contains((scene, node, path))));

    // Values changed on spawned nodes, which are kept with their object and not by themselves.
    private readonly HashSet<(string Scene, Guid Node, string Path)> _edited = [];

    /// <summary>Whether a value is kept when Play stops without being asked about. A value of a spawned object is, when the object is.</summary>
    public bool Pinned(string scene, Guid node, string path) => SpawnedRoot(scene, node) is { } root ? _pins.Contains((scene, root, PrefabTree.Node)) : _pins.Any(pin => pin.Scene == scene && pin.Node == node && Covers(pin.Path, path));

    public bool Pinned(PlayChange change) => Pinned(change.Scene, change.Node, change.Path);

    public void Pin(string scene, Guid node, string path, bool on)
    {
        if (SpawnedRoot(scene, node) is { } root) (node, path) = (root, PrefabTree.Node);
        if (on) _pins.Add((scene, node, path));
        else _pins.RemoveWhere(pin => pin.Scene == scene && pin.Node == node && (Covers(pin.Path, path) || Covers(path, pin.Path)));
    }

    private readonly Dictionary<(string Scene, Guid Node), Guid> _spawned = [];

    /// <summary>The object the game spawned that holds <paramref name="node"/>, when the user changed it before; null for a node of the scene.</summary>
    public Guid? SpawnedRoot(string scene, Guid node) => _spawned.TryGetValue((scene, node), out var root) ? root : null;

    /// <summary>Records the values the user gave to a node.</summary>
    public void Record(string scene, Node node, IReadOnlyList<(string Path, JsonNode? Value)> values)
    {
        if (values.Count == 0) return;
        _listed = null;
        var tree = AuthoredOf(scene).Tree;
        if (tree.Contains(node.Id))
        {
            foreach (var (path, value) in values) Put(scene, node.Id, node.Name, path, value);
            return;
        }
        var root = node;
        while (root.Parent is { } above && !tree.Contains(above.Id)) root = above;
        if (root.Parent is null || root.Transient) return;
        _spawned[(scene, node.Id)] = root.Id;
        // A value pinned before anything changed goes with its object from here on.
        if (_pins.RemoveWhere(pin => pin.Scene == scene && pin.Node == node.Id) > 0) _pins.Add((scene, root.Id, PrefabTree.Node));
        foreach (var (path, _) in values) _edited.Add((scene, node.Id, path));
        var index = _changes.FindIndex(change => change.Scene == scene && change.Node == root.Id);
        var spawned = new PlayChange(index < 0 ? ++_last : _changes[index].Id, scene, root.Id, PrefabTree.Node, root.Name, null)
            { Spawned = SceneSerializer.SaveSubtree(root), Parent = root.Parent.Id };
        if (index < 0) _changes.Add(spawned);
        else _changes[index] = spawned;
    }

    /// <summary>Records the settings of a scene, or of a material asset, that the user changed.</summary>
    public void Record(string scene, IReadOnlyList<(string Path, JsonNode? Value)> values)
    {
        foreach (var (path, value) in values) Put(scene, Guid.Empty, scene, path, value);
    }

    private void Put(string scene, Guid node, string name, string path, JsonNode? value)
    {
        _listed = null;
        value = value?.DeepClone();
        // A component the user added holds the values set on it since.
        if (_changes.Find(change => Same(change) && change.Path != path && Covers(change.Path, path)) is { Value: JsonObject whole } above)
        {
            PrefabTree.Assign(whole, path[(above.Path.Length + 1)..].Split('/'), value);
            return;
        }
        _changes.RemoveAll(change => Same(change) && change.Path != path && Covers(path, change.Path));
        var index = _changes.FindIndex(change => Same(change) && change.Path == path);
        if (index < 0) _changes.Add(new(++_last, scene, node, path, name, value));
        else _changes[index] = _changes[index] with { Name = name, Value = value };

        bool Same(PlayChange change) => change.Scene == scene && change.Node == node && change.Spawned is null;
    }

    private (PrefabTree Tree, JsonObject Settings) AuthoredOf(string name)
    {
        if (_authored.TryGetValue(name, out var known)) return known;
        if (ProjectAssets.IsMaterial(name)) return _authored[name] = (new(new JsonObject { ["id"] = Guid.Empty.ToString() }), material(name));
        var scene = authored(name);
        return _authored[name] = (new(SceneSerializer.SaveSubtree(scene.Root)), Settings(scene));
    }

    private static bool Covers(string path, string other) =>
        other.StartsWith(path, StringComparison.Ordinal) && (other.Length == path.Length || other[path.Length] == '/');

    private static JsonNode? At(JsonObject settings, string path) =>
        path.Split('/').Aggregate((JsonNode?)settings, (value, key) => (value as JsonObject)?[key]);

    internal static JsonObject Settings(Scene scene) => JsonNode.Parse(SceneSerializer.SaveSettings(scene).GetRawText())!.AsObject();

    /// <summary>The scene document with the values and objects of <paramref name="kept"/>. A node the scene no longer has is left out.</summary>
    /// <param name="link">Turns a spawned object into one that can be authored.</param>
    public static string Apply(string document, IReadOnlyCollection<PlayChange> kept, Func<JsonObject, JsonObject> link)
    {
        var scene = JsonNode.Parse(document)!.AsObject();
        var root = scene["root"]!.AsObject();
        // The game may have hung a node of the scene, or another spawned object, below this one. No node can be there twice.
        var known = Ids(root).ToHashSet();
        foreach (var change in kept)
            if (change.Spawned is { } spawned && !known.Contains(change.Node))
            {
                var parent = Find(root, change.Parent) ?? root;
                if (parent["children"] is not JsonArray children) parent["children"] = children = [];
                var added = link(Without(spawned, known));
                children.Add(added);
                known.UnionWith(Ids(added));
            }
        var tree = new PrefabTree(root);
        foreach (var change in kept)
            if (change.Spawned is not null) continue;
            else if (change.Node == Guid.Empty) PrefabTree.Assign(scene, change.Path.Split('/'), change.Value);
            else if (tree.Contains(change.Node)) tree.Put(change.Node, change.Path, change.Value);
        scene["root"] = tree.Build();
        return scene.ToJsonString();
    }

    /// <summary>The settings of a material asset with the values of <paramref name="kept"/>. An instance overrides its parent in each.</summary>
    public static JsonObject ApplyMaterial(JsonObject settings, IEnumerable<PlayChange> kept)
    {
        var result = settings.DeepClone().AsObject();
        foreach (var change in kept) SetMaterial(result, change.Path, change.Value);
        return result;
    }

    public static void SetMaterial(JsonObject settings, string field, JsonNode? value)
    {
        settings[field] = value?.DeepClone();
        if (settings["parent"] is null || !ProjectAssets.MaterialFields.TryGetValue(field, out var property)) return;
        settings["overridden"] = (Enum.Parse<MaterialProperties>(settings["overridden"]!.GetValue<string>()) | property).ToString();
    }

    /// <summary>What differs between two versions of a material's settings. The parent and the list of overrides change with Play stopped.</summary>
    public static List<(string Path, JsonNode? Value)> MaterialDifferences(JsonObject before, JsonObject after) =>
        [.. ProjectAssets.MaterialFields.Keys.Where(field => !JsonNode.DeepEquals(before[field], after[field])).Select(field => (field, after[field]))];

    private static IEnumerable<Guid> Ids(JsonObject node) =>
        (node["children"] as JsonArray ?? []).OfType<JsonObject>().SelectMany(Ids).Prepend(PrefabAssets.Id(node));

    private static JsonObject Without(JsonObject node, HashSet<Guid> ids)
    {
        var copy = node.DeepClone().AsObject();
        Prune(copy);
        return copy;

        void Prune(JsonObject parent)
        {
            if (parent["children"] is not JsonArray children) return;
            for (var index = children.Count - 1; index >= 0; index--)
                if (children[index] is not JsonObject child) continue;
                else if (ids.Contains(PrefabAssets.Id(child))) children.RemoveAt(index);
                else Prune(child);
        }
    }

    private static JsonObject? Find(JsonObject node, Guid id) => PrefabAssets.Id(node) == id ? node
        : (node["children"] as JsonArray ?? []).OfType<JsonObject>().Select(child => Find(child, id)).FirstOrDefault(found => found is not null);

    /// <summary>What differs between two versions of a node's own values, as paths and the new values.</summary>
    public static List<(string Path, JsonNode? Value)> Differences(JsonObject before, JsonObject after)
    {
        var (old, now) = (new PrefabTree(before), new PrefabTree(after));
        var found = new List<(string, JsonNode?)>();
        foreach (var (id, path) in now.Differences(old))
            // A drag along one axis says nothing about the others, which the game may be moving.
            if (path is "position" or "scale") Collect(old.Value(id, path), now.Value(id, path), path, found, vectors: true);
            else found.Add((path, now.Value(id, path)));
        return found;
    }

    /// <summary>What differs between two versions of a scene's settings. A vector or a list counts as one value.</summary>
    public static List<(string Path, JsonNode? Value)> SettingDifferences(JsonObject before, JsonObject after)
    {
        var found = new List<(string, JsonNode?)>();
        foreach (var key in before.Select(entry => entry.Key).Union(after.Select(entry => entry.Key))) Collect(before[key], after[key], key, found, vectors: false);
        return found;
    }

    private static void Collect(JsonNode? before, JsonNode? after, string path, List<(string, JsonNode?)> found, bool vectors)
    {
        if (JsonNode.DeepEquals(before, after)) return;
        if (before is JsonObject old && after is JsonObject now && (vectors || !IsVector(old)))
            foreach (var key in old.Select(entry => entry.Key).Union(now.Select(entry => entry.Key))) Collect(old[key], now[key], $"{path}/{key}", found, vectors);
        else found.Add((path, after));
    }

    private static bool IsVector(JsonObject value) => value.Count > 0 && value.All(entry => entry.Key is "x" or "y" or "z" or "w");
}
