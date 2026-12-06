using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Vultured.Player;

/// <summary>
/// Copies node subtrees as scene JSON cut from <see cref="SceneSerializer.Save"/>, so a copy carries every field the
/// serializer saves. Reading a copy gives every node a fresh ID and remaps references between nodes of the copy.
/// </summary>
internal static partial class NodeClipboard
{
    private const int MaxName = 120;

    /// <summary>A scene document whose root holds only the subtree of <paramref name="id"/>.</summary>
    public static string Copy(Scene scene, Guid id) => Copy(scene, [SceneEditing.Find(scene, id)]);

    public static string Copy(Scene scene, IReadOnlyList<Node> nodes)
    {
        var document = JsonNode.Parse(SceneSerializer.Save(scene))!.AsObject();
        var root = document["root"]!.AsObject();
        var selection = new JsonArray();
        foreach (var node in nodes)
        {
            if (node.Parent is null) throw new InvalidOperationException("The scene root cannot be copied.");
            var element = FindJson(root, node.Id) ?? throw new ArgumentException($"No node with ID '{node.Id}' exists in this scene.");
            ((JsonArray)element.Parent!).Remove(element);
            selection.Add(element);
        }
        document.Remove("root");
        root["children"] = selection;
        return new JsonObject { ["version"] = SceneSerializer.CurrentVersion, ["root"] = root }.ToJsonString();
    }

    /// <summary>The copied subtree with fresh IDs, detached; null when the JSON has no single copied subtree.</summary>
    public static Node? Read(string? json) => ReadGroup(json) is [var node] ? node : null;

    public static Node[]? ReadGroup(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        Scene holder;
        try { holder = Workspace.Decode(json); }
        catch (Exception error) when (error is JsonException or NotSupportedException or InvalidDataException) { return null; }
        var roots = holder.Root.Children;
        if (roots.Count == 0) return null;
        var ids = roots.SelectMany(SceneEditing.Traverse).ToDictionary(part => part.Id, _ => Guid.NewGuid());
        return roots.Select(root => SceneSerializer.LoadSubtree(PrefabAssets.RenameIds(
            SceneSerializer.SaveSubtree(root), id => ids.GetValueOrDefault(id, id)))).ToArray();
    }

    /// <summary>Adds a copy read with <see cref="Read"/> under <paramref name="parent"/> (the root when null).</summary>
    public static Node Paste(Scene scene, Guid? parent, Node copy)
    {
        var destination = SceneEditing.Find(scene, parent);
        copy.Name = UniqueName(destination, copy.Name);
        return destination.Add(copy);
    }

    /// <summary>Copies the subtree of <paramref name="id"/> and places the copy right after the original.</summary>
    public static Node Duplicate(Scene scene, Guid id) => Duplicate(scene, [SceneEditing.Find(scene, id)])[0];

    public static Node[] Duplicate(Scene scene, Node[] originals)
    {
        var copies = ReadGroup(Copy(scene, originals))!;
        for (var index = 0; index < originals.Length; index++)
        {
            var original = originals[index];
            var copy = copies[index];
            var parent = original.Parent!;
            copy.Name = UniqueName(parent, original.Name);
            var position = 0;
            while (!ReferenceEquals(parent.Children[position], original)) position++;
            parent.Insert(position + 1, copy);
        }
        return copies;
    }

    /// <summary><paramref name="name"/>, or "name (n)" with the smallest n no sibling under <paramref name="parent"/> uses.</summary>
    public static string UniqueName(Node parent, string name)
    {
        var taken = parent.Children.Select(child => child.Name).ToHashSet(StringComparer.Ordinal);
        if (!taken.Contains(name)) return name;
        var numbered = Numbered().Match(name);
        var stem = numbered.Success ? numbered.Groups[1].Value : name;
        for (var number = 1; ; number++)
        {
            var candidate = $"{stem} ({number})";
            if (candidate.Length > MaxName) return name;
            if (!taken.Contains(candidate)) return candidate;
        }
    }

    private static JsonObject? FindJson(JsonObject node, Guid id)
    {
        if (node["children"] is not JsonArray children) return null;
        foreach (var child in children.OfType<JsonObject>())
        {
            if (IdOf(child) == id) return child;
            if (FindJson(child, id) is { } found) return found;
        }
        return null;
    }

    private static Guid? IdOf(JsonObject node) =>
        node["id"]?.GetValueKind() == JsonValueKind.String && Guid.TryParse(node["id"]!.GetValue<string>(), out var id) ? id : null;

    [GeneratedRegex(@"^(.*) \(\d+\)$")]
    private static partial Regex Numbered();
}
