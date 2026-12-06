using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

/// <summary>Reversible changes within one scene section. A missing section is represented by null.</summary>
internal abstract record JsonEdit
{
    public abstract long Bytes { get; }
    protected abstract JsonNode? Apply(JsonNode? value, bool redo);

    public string? Apply(string? value, bool redo) =>
        Apply(JsonNode.Parse(value ?? "null"), redo)?.ToJsonString();

    public static JsonEdit? Between(string? before, string? after)
    {
        if (before == after) return null;
        using var oldJson = JsonDocument.Parse(before ?? "null");
        using var newJson = JsonDocument.Parse(after ?? "null");
        return Compare(oldJson.RootElement, newJson.RootElement, before, after);
    }

    private static JsonEdit? Compare(JsonElement before, JsonElement after, string? oldText, string? newText)
    {
        if (oldText == newText) return null;
        if (before.ValueKind == JsonValueKind.Object && after.ValueKind == JsonValueKind.Object)
        {
            var oldFields = before.EnumerateObject().ToArray();
            var newFields = after.EnumerateObject().ToArray();
            if (CompareObjects(oldFields, newFields) is { } fields) return fields;
        }
        if (before.ValueKind == JsonValueKind.Array && after.ValueKind == JsonValueKind.Array)
        {
            if (before.GetArrayLength() != after.GetArrayLength())
            {
                var oldItems = before.EnumerateArray().ToArray();
                var newItems = after.EnumerateArray().ToArray();
                var common = Math.Min(oldItems.Length, newItems.Length);
                var start = 0;
                while (start < common && SameText(oldItems[start], newItems[start])) start++;
                var suffix = 0;
                while (suffix < common - start && SameText(oldItems[^(suffix + 1)], newItems[^(suffix + 1)])) suffix++;
                return new ArraySplice(start, Segment(oldItems), Segment(newItems));

                string[] Segment(JsonElement[] source)
                {
                    var segment = new string[source.Length - start - suffix];
                    for (var index = 0; index < segment.Length; index++) segment[index] = source[start + index].GetRawText();
                    return segment;
                }
            }

            var items = new List<(int, JsonEdit)>();
            using var oldItemsIterator = before.EnumerateArray();
            using var newItemsIterator = after.EnumerateArray();
            for (var index = 0; oldItemsIterator.MoveNext() && newItemsIterator.MoveNext(); index++)
                if (Compare(oldItemsIterator.Current, newItemsIterator.Current) is { } edit)
                    items.Add((index, edit));
            if (items.Count != 0) return new ArrayEdit(items.ToArray());
        }
        return new Replacement(oldText, newText);
    }

    private static ObjectEdit? CompareObjects(JsonProperty[] before, JsonProperty[] after)
    {
        var oldKeys = before.Select(field => field.Name).ToArray();
        var newKeys = after.Select(field => field.Name).ToArray();
        var changes = new List<PropertyEdit>();
        if (oldKeys.SequenceEqual(newKeys))
        {
            for (var index = 0; index < before.Length; index++)
                if (Compare(before[index].Value, after[index].Value) is { } edit)
                    changes.Add(new(oldKeys[index], index, index, edit));
        }
        else
        {
            var oldIndices = Index(oldKeys);
            var newIndices = Index(newKeys);
            // Preserve the serialized order of dictionaries if existing keys were reordered.
            if (!oldKeys.Where(newIndices.ContainsKey).SequenceEqual(newKeys.Where(oldIndices.ContainsKey))) return null;
            foreach (var key in oldKeys.Union(newKeys))
            {
                var oldIndex = oldIndices.GetValueOrDefault(key, -1);
                var newIndex = newIndices.GetValueOrDefault(key, -1);
                var oldValue = oldIndex < 0 ? null : before[oldIndex].Value.GetRawText();
                var newValue = newIndex < 0 ? null : after[newIndex].Value.GetRawText();
                var edit = oldIndex < 0 || newIndex < 0
                    ? new Replacement(oldValue, newValue)
                    : Compare(before[oldIndex].Value, after[newIndex].Value, oldValue, newValue);
                if (edit is not null) changes.Add(new(key, oldIndex, newIndex, edit));
            }
        }
        return changes.Count == 0 ? null : new ObjectEdit(changes.ToArray());

        static Dictionary<string, int> Index(string[] keys) => keys.Select((key, index) => (key, index))
            .ToDictionary(entry => entry.key, entry => entry.index, StringComparer.Ordinal);
    }

    private static JsonEdit? Compare(JsonElement before, JsonElement after) =>
        Compare(before, after, before.GetRawText(), after.GetRawText());

    private static bool SameText(JsonElement first, JsonElement second) => first.GetRawText() == second.GetRawText();

    private static long Size(string? value) => value is null ? 0 : 24L + sizeof(char) * value.Length;

    private sealed record Replacement(string? Before, string? After) : JsonEdit
    {
        public override long Bytes => 32 + Size(Before) + Size(After);
        protected override JsonNode? Apply(JsonNode? value, bool redo) => JsonNode.Parse((redo ? After : Before) ?? "null");
    }

    private readonly record struct PropertyEdit(string Key, int Before, int After, JsonEdit Edit)
    {
        public int Index(bool redo) => redo ? After : Before;
    }

    private sealed record ObjectEdit(PropertyEdit[] Fields) : JsonEdit
    {
        public override long Bytes => 56 + Fields.Sum(entry => 24 + Size(entry.Key) + entry.Edit.Bytes);

        protected override JsonNode Apply(JsonNode? value, bool redo)
        {
            var obj = value!.AsObject();
            foreach (var entry in Fields)
            {
                if (entry.Index(redo) < 0) obj.Remove(entry.Key);
                else if (entry.Index(!redo) >= 0)
                {
                    var previous = obj[entry.Key];
                    var next = entry.Edit.Apply(previous, redo);
                    if (!ReferenceEquals(previous, next)) obj[entry.Key] = next;
                }
            }
            foreach (var entry in Fields.Where(entry => entry.Index(!redo) < 0).OrderBy(entry => entry.Index(redo)))
                obj.Insert(entry.Index(redo), entry.Key, entry.Edit.Apply((JsonNode?)null, redo));
            return obj;
        }
    }

    private sealed record ArrayEdit((int Index, JsonEdit Edit)[] Items) : JsonEdit
    {
        public override long Bytes => 56 + Items.Sum(item => 16 + item.Edit.Bytes);

        protected override JsonNode Apply(JsonNode? value, bool redo)
        {
            var array = value!.AsArray();
            foreach (var (index, edit) in Items)
            {
                var previous = array[index];
                var next = edit.Apply(previous, redo);
                if (!ReferenceEquals(previous, next)) array[index] = next;
            }
            return array;
        }
    }

    private sealed record ArraySplice(int Start, string[] Before, string[] After) : JsonEdit
    {
        public override long Bytes => 96 + Before.Sum(item => 8 + Size(item)) + After.Sum(item => 8 + Size(item));

        protected override JsonNode Apply(JsonNode? value, bool redo)
        {
            var array = value!.AsArray();
            var (remove, insert) = redo ? (Before, After) : (After, Before);
            for (var index = 0; index < remove.Length; index++) array.RemoveAt(Start);
            for (var index = 0; index < insert.Length; index++) array.Insert(Start + index, JsonNode.Parse(insert[index]));
            return array;
        }
    }
}
