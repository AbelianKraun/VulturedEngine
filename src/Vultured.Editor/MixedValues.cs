using System.Numerics;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

/// <summary>What the inspector needs to edit one value on several nodes: which parts differ, and what an edit writes to each node.</summary>
internal static class MixedValues
{
    /// <summary>The fields that differ between <paramref name="settings"/>, and <c>field.member</c> for the members of an object that differ.</summary>
    public static HashSet<string> Of(IReadOnlyList<JsonObject> settings)
    {
        var mixed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var other in settings.Skip(1))
            foreach (var field in settings[0].Select(entry => entry.Key).Union(other.Select(entry => entry.Key)))
                Compare(field, settings[0][field], other[field]);
        return mixed;

        void Compare(string path, JsonNode? first, JsonNode? second)
        {
            if (JsonNode.DeepEquals(first, second)) return;
            mixed.Add(path);
            if (first is not JsonObject && second is not JsonObject) return;
            foreach (var member in Members(first).Union(Members(second)))
            {
                var (one, two) = ((first as JsonObject)?[member], (second as JsonObject)?[member]);
                if (JsonNode.DeepEquals(one, two)) continue;
                if (member == ComponentField.ShaderParameters) Compare($"{path}.{member}", one, two);
                else mixed.Add($"{path}.{member}");
            }
        }

        static IEnumerable<string> Members(JsonNode? node) => node is JsonObject value ? value.Select(entry => entry.Key) : [];
    }

    /// <summary>
    /// What to write over <paramref name="own"/> when the user turned <paramref name="shown"/> into <paramref name="value"/>:
    /// the members that changed when all three are objects, otherwise the whole value.
    /// </summary>
    public static JsonNode? Patch(JsonNode? own, JsonNode? shown, JsonNode? value)
    {
        if (own is not JsonObject || shown is not JsonObject before || value is not JsonObject after) return value?.DeepClone();
        var patch = new JsonObject();
        foreach (var (member, change) in after)
            if (!JsonNode.DeepEquals(before[member], change))
                patch[member] = member == ComponentField.ShaderParameters ? Patch(own[member], before[member], change) : change?.DeepClone();
        return patch;
    }

    /// <summary><paramref name="own"/> with the axes the user changed: set to the typed number, or moved by as much as the drag.</summary>
    public static Vector3 Shift(Vector3 own, Vector3 shown, Vector3 value, bool typed)
    {
        for (var axis = 0; axis < 3; axis++)
            if (value[axis] != shown[axis]) own[axis] = typed ? value[axis] : own[axis] + (value[axis] - shown[axis]);
        return own;
    }

    /// <summary>How undo steps and messages name the nodes.</summary>
    public static string Subject(IReadOnlyList<Node> nodes) => nodes.Count == 1 ? nodes[0].Name : $"{nodes.Count} objects";
}
