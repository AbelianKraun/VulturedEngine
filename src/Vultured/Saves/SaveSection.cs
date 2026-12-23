using System.Numerics;
using System.Text.Json.Nodes;

namespace Vultured;

/// <summary>
/// Named values and nested sections, kept as JSON. A value is a bool, int, long, float, double, string, enum, Vector2,
/// Vector3, Vector4 or Quaternion; anything larger goes in a <see cref="Section"/> of its own. Use it on the frame thread.
/// </summary>
public sealed class SaveSection
{
    private readonly Action? _changed;

    internal SaveSection(JsonObject json, Action? changed = null)
    {
        Json = json;
        _changed = changed;
    }

    internal JsonObject Json { get; }

    /// <summary>The names of the values, lists and sections, in the order they were first set.</summary>
    public IReadOnlyList<string> Keys => [.. Json.Select(entry => entry.Key)];

    public bool Has(string key) => Json.ContainsKey(key);

    /// <summary>The value, or <paramref name="fallback"/> when it is missing. A value of another type is reported and counts as missing.</summary>
    /// <exception cref="ArgumentException"><typeparamref name="T"/> is not a type a section can hold.</exception>
    public T Get<T>(string key, T fallback) => TryGet<T>(key, out var value) ? value : fallback;

    /// <inheritdoc cref="Get{T}"/>
    public bool TryGet<T>(string key, out T value)
    {
        var kind = SaveValue.KindOf(typeof(T));
        value = default!;
        if (!Json.TryGetPropertyValue(key, out var json)) return false;
        try
        {
            value = SaveValue.Read<T>(kind, json);
            return true;
        }
        catch (ArgumentException error)
        {
            Log.Warning($"Saved value '{key}' is ignored: {error.Message}.");
            return false;
        }
    }

    /// <exception cref="ArgumentException"><typeparamref name="T"/> is not a type a section can hold, or the value is null or not finite.</exception>
    public void Set<T>(string key, T value)
    {
        Json[key] = SaveValue.Write(SaveValue.KindOf(typeof(T)), value);
        _changed?.Invoke();
    }

    /// <summary>A copy of the list, empty when it is missing. A list that holds another type is reported and counts as missing.</summary>
    public List<T> GetList<T>(string key)
    {
        var kind = SaveValue.KindOf(typeof(T));
        if (!Json.TryGetPropertyValue(key, out var json)) return [];
        try
        {
            return json is JsonArray items ? [.. items.Select(item => SaveValue.Read<T>(kind, item))] : throw new ArgumentException("it is not a list");
        }
        catch (ArgumentException error)
        {
            Log.Warning($"Saved list '{key}' is ignored: {error.Message}.");
            return [];
        }
    }

    /// <inheritdoc cref="Set{T}"/>
    public void SetList<T>(string key, IEnumerable<T> values)
    {
        var kind = SaveValue.KindOf(typeof(T));
        Json[key] = new JsonArray([.. values.Select(value => SaveValue.Write(kind, value))]);
        _changed?.Invoke();
    }

    /// <summary>The section called <paramref name="key"/>, created empty when it is missing.</summary>
    /// <exception cref="InvalidOperationException">The key already holds a value.</exception>
    public SaveSection Section(string key)
    {
        if (!Json.TryGetPropertyValue(key, out var json)) Json[key] = json = new JsonObject();
        return new(json as JsonObject ?? throw new InvalidOperationException($"'{key}' holds a value, not a section."), _changed);
    }

    /// <summary>Removes a value, a list or a whole section.</summary>
    public bool Remove(string key)
    {
        if (!Json.Remove(key)) return false;
        _changed?.Invoke();
        return true;
    }

    public void Clear()
    {
        Json.Clear();
        _changed?.Invoke();
    }
}

/// <summary>The JSON form of single values, shared with script fields so both read the same.</summary>
internal static class SaveValue
{
    /// <summary>Null stands for <see cref="long"/>, which script fields do not have.</summary>
    public static ScriptFieldKind? KindOf(Type type) =>
        type == typeof(long) ? null
        : type == typeof(bool) ? ScriptFieldKind.Boolean
        : type == typeof(int) ? ScriptFieldKind.Integer
        : type == typeof(float) ? ScriptFieldKind.Float
        : type == typeof(double) ? ScriptFieldKind.Double
        : type == typeof(string) ? ScriptFieldKind.Text
        : type.IsEnum ? ScriptFieldKind.Enum
        : type == typeof(Vector2) ? ScriptFieldKind.Vector2
        : type == typeof(Vector3) ? ScriptFieldKind.Vector3
        : type == typeof(Vector4) ? ScriptFieldKind.Vector4
        : type == typeof(Quaternion) ? ScriptFieldKind.Rotation
        : throw new ArgumentException($"A save cannot hold a {type.Name}. Store its parts in a Section.");

    public static JsonNode Write<T>(ScriptFieldKind? kind, T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return kind is { } known ? ScriptValue.Write(known, value) : JsonValue.Create((long)(object)value);
    }

    public static T Read<T>(ScriptFieldKind? kind, JsonNode? json)
    {
        if (kind is not { } known)
            return long.TryParse(json?.ToJsonString(), out var number) ? (T)(object)number
                : throw new ArgumentException($"{json?.ToJsonString() ?? "null"} is not a whole number");
        var value = ScriptValue.Read(known, json);
        if (known != ScriptFieldKind.Enum) return (T)value;
        return Enum.TryParse(typeof(T), (string)value, out var name) ? (T)name! : throw new ArgumentException($"{typeof(T).Name} has no value '{value}'");
    }
}
