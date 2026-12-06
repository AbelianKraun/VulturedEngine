using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

internal static class SceneMerge
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    internal sealed record Result(string Json, IReadOnlyList<string> Conflicts);
    private sealed record SceneNode(Guid? Parent, JsonObject Properties, List<Guid> Children)
    {
        public string Label(Guid id) => $"{Properties["name"]?.ToJsonString() ?? "Node"} ({id})";
    }

    private sealed record Document(JsonObject Settings, Dictionary<Guid, SceneNode> Nodes)
    {
        public static Document Read(string? json)
        {
            if (json is null) return new(new(), []);
            var settings = JsonNode.Parse(json)?.AsObject() ?? throw new JsonException("Missing scene object.");
            var root = settings["root"]?.AsObject() ?? throw new JsonException("Missing scene root.");
            var nodes = new Dictionary<Guid, SceneNode>();
            settings.Remove("root");
            Visit(root, null);
            return new(settings, nodes);

            Guid Visit(JsonObject node, Guid? parent)
            {
                if (node["id"] is not JsonValue idValue || !idValue.TryGetValue<string>(out var text)
                    || !Guid.TryParse(text, out var id) || id == Guid.Empty)
                    throw new JsonException("Every scene node needs a stable ID. Save legacy scenes in the editor first.");
                var children = node["children"]?.AsArray();
                node.Remove("children");
                node.Remove("id");
                var entry = new SceneNode(parent, node, []);
                if (!nodes.TryAdd(id, entry)) throw new JsonException($"Duplicate scene node ID {id}.");
                foreach (var child in children ?? [])
                    entry.Children.Add(Visit(child?.AsObject() ?? throw new JsonException("Missing child node."), id));
                return id;
            }
        }
    }

    public static Result Merge(string basis, string ours, string theirs)
    {
        var (b, o, t) = (Document.Read(basis), Document.Read(ours), Document.Read(theirs));
        var conflicts = new List<string>();
        var merged = new Dictionary<Guid, SceneNode>();
        foreach (var id in b.Nodes.Keys.Union(o.Nodes.Keys).Union(t.Nodes.Keys))
        {
            var (original, left, right) = (b.Nodes.GetValueOrDefault(id), o.Nodes.GetValueOrDefault(id), t.Nodes.GetValueOrDefault(id));
            var label = (left ?? right ?? original)!.Label(id);
            if (left is null || right is null)
            {
                if (original is null)
                {
                    if ((left ?? right) is { } added) merged.Add(id, added);
                }
                else if ((left ?? right) is { } survivor && !SameNode(original, survivor))
                {
                    conflicts.Add($"{label}: removed on one side and changed on the other");
                    if (left is not null) merged.Add(id, left);
                }
                continue;
            }
            var parent = left.Parent == right.Parent || right.Parent == original?.Parent ? left.Parent : right.Parent;
            if (left.Parent != right.Parent && left.Parent != original?.Parent && right.Parent != original?.Parent
                || original is null && left.Parent != right.Parent)
            {
                conflicts.Add($"{label}: different parents");
                parent = left.Parent;
            }
            merged.Add(id, new(parent, MergeObject(original?.Properties, left.Properties, right.Properties, label, conflicts), []));
        }

        var roots = merged.Where(pair => pair.Value.Parent is null).Select(pair => pair.Key).ToArray();
        if (roots.Length != 1) return InvalidHierarchy("Expected one root after merge.");
        var childrenByParent = merged.Where(pair => pair.Value.Parent.HasValue).ToLookup(pair => pair.Value.Parent!.Value, pair => pair.Key);
        var visited = new HashSet<Guid>();
        var settings = MergeObject(b.Settings, o.Settings, t.Settings, "Scene", conflicts);
        try { settings["root"] = Build(roots[0]); }
        catch (InvalidDataException error) { return InvalidHierarchy(error.Message); }
        if (visited.Count != merged.Count) return InvalidHierarchy("Merged hierarchy has a cycle or a missing parent.");
        return new(settings.ToJsonString(Indented) + "\n", conflicts);

        JsonObject Build(Guid id)
        {
            if (!visited.Add(id)) throw new InvalidDataException($"Repeated node {id} after merge.");
            var entry = merged[id];
            var order = OrderChildren(childrenByParent[id], b.Nodes.GetValueOrDefault(id)?.Children ?? [],
                o.Nodes.GetValueOrDefault(id)?.Children ?? [], t.Nodes.GetValueOrDefault(id)?.Children ?? [], entry.Label(id));
            var node = new JsonObject { ["id"] = id.ToString() };
            foreach (var (name, value) in entry.Properties) node.Add(name, value?.DeepClone());
            var children = new JsonArray();
            foreach (var child in order) children.Add(Build(child));
            node["children"] = children;
            return node;
        }

        Result InvalidHierarchy(string message)
        {
            conflicts.Add(message);
            return new(ours, conflicts);
        }
    }

    private static bool SameNode(SceneNode a, SceneNode b) => a.Parent == b.Parent
        && a.Children.SequenceEqual(b.Children) && JsonNode.DeepEquals(a.Properties, b.Properties);

    private static Guid[] OrderChildren(IEnumerable<Guid> members, List<Guid> basis, List<Guid> ours, List<Guid> theirs, string label)
    {
        var ids = members.ToHashSet();
        var common = basis.Intersect(ours).Intersect(theirs).Where(ids.Contains).ToHashSet();
        var (b, o, t) = (basis.Where(common.Contains).ToArray(), ours.Where(common.Contains).ToArray(), theirs.Where(common.Contains).ToArray());
        if (!o.SequenceEqual(t) && !o.SequenceEqual(b) && !t.SequenceEqual(b))
            throw new InvalidDataException($"{label}: conflicting child order.");

        // Keep the chosen order of shared siblings and preserve each side's placement of new or moved children.
        var edges = ids.ToDictionary(id => id, _ => new HashSet<Guid>());
        var incoming = ids.ToDictionary(id => id, _ => 0);
        Link(o.SequenceEqual(b) ? t : o, all: true);
        Link(ours.Where(ids.Contains), all: false);
        Link(theirs.Where(ids.Contains), all: false);
        var ordered = new List<Guid>();
        var ready = new PriorityQueue<Guid, int>();
        var rank = ours.Concat(theirs).Concat(basis).Concat(ids).Distinct()
            .Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
        foreach (var id in ids)
            if (incoming[id] == 0) ready.Enqueue(id, rank[id]);
        while (ready.TryDequeue(out var id, out _))
        {
            ordered.Add(id);
            foreach (var next in edges[id])
                if (--incoming[next] == 0) ready.Enqueue(next, rank[next]);
        }
        if (ordered.Count != ids.Count) throw new InvalidDataException($"{label}: conflicting child placement.");
        return ordered.ToArray();

        void Link(IEnumerable<Guid> sequence, bool all)
        {
            Guid? previous = null;
            foreach (var id in sequence)
            {
                if (previous is { } from && (all || !common.Contains(from) || !common.Contains(id)) && edges[from].Add(id))
                    incoming[id]++;
                previous = id;
            }
        }
    }

    private readonly record struct Property(bool Present, JsonNode? Value)
    {
        public static Property Read(JsonObject? obj, string name) =>
            obj is not null && obj.TryGetPropertyValue(name, out var value) ? new(true, value) : default;
        public bool Same(Property other) => Present == other.Present && JsonNode.DeepEquals(Value, other.Value);
        public string Display()
        {
            var text = Present ? Value?.ToJsonString() ?? "null" : "(absent)";
            return text.Length <= 400 ? text : text[..400] + "...";
        }
    }

    private static IEnumerable<string> Keys(JsonObject? obj) => obj?.Select(pair => pair.Key) ?? [];

    private static JsonObject MergeObject(JsonObject? basis, JsonObject ours, JsonObject theirs, string label, List<string> conflicts)
    {
        var merged = new JsonObject();
        foreach (var key in Keys(basis).Union(Keys(ours)).Union(Keys(theirs)))
        {
            var (b, o, t) = (Property.Read(basis, key), Property.Read(ours, key), Property.Read(theirs, key));
            var path = label + "." + key;
            if (o.Same(t) || t.Same(b)) Add(o);
            else if (o.Same(b)) Add(t);
            else if (o.Value is JsonObject left && t.Value is JsonObject right && (!b.Present || b.Value is JsonObject))
                merged.Add(key, MergeObject(b.Value as JsonObject, left, right, path, conflicts));
            else
            {
                conflicts.Add($"{path}: ours {o.Display()}, theirs {t.Display()}");
                Add(o);
            }

            void Add(Property property)
            {
                if (property.Present) merged.Add(key, property.Value?.DeepClone());
            }
        }
        return merged;
    }

    public static string Diff(string? before, string? after)
    {
        var (old, next) = (Document.Read(before), Document.Read(after));
        var lines = new List<string>();
        if (before is not null && after is not null) AddProperties("Scene settings", old.Settings, next.Settings, []);
        foreach (var id in old.Nodes.Keys.Union(next.Nodes.Keys))
        {
            var left = old.Nodes.GetValueOrDefault(id);
            var right = next.Nodes.GetValueOrDefault(id);
            if (left is null) lines.Add("+ " + right!.Label(id));
            else if (right is null) lines.Add("- " + left.Label(id));
            else
            {
                var details = new List<string>();
                if (left.Parent != right.Parent) details.Add($"  Parent: {left.Parent} -> {right.Parent}");
                var retained = left.Children.Intersect(right.Children).ToHashSet();
                if (!left.Children.Where(retained.Contains).SequenceEqual(right.Children.Where(retained.Contains)))
                    details.Add("  Child order changed");
                AddProperties(right.Label(id), left.Properties, right.Properties, details);
            }
        }
        return lines.Count == 0 ? "No scene property changes." : string.Join('\n', lines);

        void AddProperties(string label, JsonObject left, JsonObject right, List<string> details)
        {
            Compare(left, right, "");
            if (details.Count == 0) return;
            lines.Add(label);
            lines.AddRange(details);

            void Compare(JsonObject a, JsonObject b, string prefix)
            {
                foreach (var key in Keys(a).Union(Keys(b)))
                {
                    var (oldValue, newValue) = (Property.Read(a, key), Property.Read(b, key));
                    if (oldValue.Same(newValue)) continue;
                    if (oldValue.Value is JsonObject oldObject && newValue.Value is JsonObject newObject)
                        Compare(oldObject, newObject, prefix + key + ".");
                    else details.Add($"  {prefix}{key}: {oldValue.Display()} -> {newValue.Display()}");
                }
            }
        }
    }
}
