using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>
/// A value of a custom shader's parameter. Numbers, <c>bool</c>, vectors and textures convert to it; a colour is a
/// <see cref="Vector4"/>. In a file it is a number, true or false, an object with x to w, or the path of an image.
/// </summary>
[JsonConverter(typeof(ShaderValueConverter))]
public readonly record struct ShaderValue
{
    public ShaderParameterType Type { get; private init; }
    /// <summary>The numbers of the value, from X on; a toggle is 0 or 1.</summary>
    public Vector4 Vector { get; private init; }
    /// <summary>Path of an image under <c>Assets/</c>, which the engine loads.</summary>
    public string? Image { get; private init; }
    /// <summary>A texture a script holds. It is not saved.</summary>
    public Texture? Texture { get; private init; }

    public static ShaderValue FromImage(string? path) => new() { Type = ShaderParameterType.Texture, Image = path };
    public static ShaderValue FromTexture(Texture? texture) => new() { Type = ShaderParameterType.Texture, Texture = texture };

    public static implicit operator ShaderValue(float value) => Of(ShaderParameterType.Float, new(value, 0, 0, 0));
    public static implicit operator ShaderValue(bool value) => Of(ShaderParameterType.Toggle, value ? Vector4.UnitX : default);
    public static implicit operator ShaderValue(Vector2 value) => Of(ShaderParameterType.Vector2, new(value, 0, 0));
    public static implicit operator ShaderValue(Vector3 value) => Of(ShaderParameterType.Vector3, new(value, 0));
    public static implicit operator ShaderValue(Vector4 value) => Of(ShaderParameterType.Vector4, value);
    public static implicit operator ShaderValue(Texture? value) => FromTexture(value);

    internal static ShaderValue Of(ShaderParameterType type, Vector4 value) => new() { Type = type, Vector = value };

    /// <summary>Whether a parameter of <paramref name="declared"/> type takes this value: a colour and four numbers are the same to a file.</summary>
    internal bool Fits(ShaderParameterType declared) => Type == declared
        || (Type, declared) is (ShaderParameterType.Vector4, ShaderParameterType.Color) or (ShaderParameterType.Color, ShaderParameterType.Vector4);
}

/// <summary>Parameter values by name, as a material or one object sets them. It does not change; <see cref="With"/> returns another.</summary>
[JsonConverter(typeof(ShaderValuesConverter))]
[SuppressMessage("Naming", "CA1710", Justification = "The values of a shader.")]
public sealed class ShaderValues : IReadOnlyDictionary<string, ShaderValue>, IEquatable<ShaderValues>
{
    private readonly Dictionary<string, ShaderValue> _values;

    private ShaderValues(Dictionary<string, ShaderValue> values) => _values = values;

    public ShaderValues() : this(new Dictionary<string, ShaderValue>(StringComparer.Ordinal)) { }
    public ShaderValues(IEnumerable<KeyValuePair<string, ShaderValue>> values) : this(new Dictionary<string, ShaderValue>(values, StringComparer.Ordinal)) { }

    /// <summary>These values with <paramref name="value"/> for <paramref name="name"/>.</summary>
    public ShaderValues With(string name, ShaderValue value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new(new Dictionary<string, ShaderValue>(_values, StringComparer.Ordinal) { [name] = value });
    }

    /// <summary>These values without the one for <paramref name="name"/>.</summary>
    public ShaderValues Without(string name)
    {
        var values = new Dictionary<string, ShaderValue>(_values, StringComparer.Ordinal);
        return values.Remove(name) ? new(values) : this;
    }

    /// <summary><paramref name="own"/> where it has a value, and <paramref name="under"/> elsewhere; null when neither has any.</summary>
    internal static ShaderValues? Merge(ShaderValues? own, ShaderValues? under)
    {
        if (own is not { Count: > 0 }) return under is { Count: > 0 } ? under : null;
        if (under is not { Count: > 0 }) return own;
        var values = new Dictionary<string, ShaderValue>(under._values, StringComparer.Ordinal);
        foreach (var (name, value) in own._values) values[name] = value;
        return new(values);
    }

    public int Count => _values.Count;
    public ShaderValue this[string key] => _values[key];
    public IEnumerable<string> Keys => _values.Keys;
    public IEnumerable<ShaderValue> Values => _values.Values;
    public bool ContainsKey(string key) => _values.ContainsKey(key);
    public bool TryGetValue(string key, out ShaderValue value) => _values.TryGetValue(key, out value);
    public IEnumerator<KeyValuePair<string, ShaderValue>> GetEnumerator() => _values.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(ShaderValues? other) => ReferenceEquals(this, other)
        || other is not null && Count == other.Count && _values.All(entry => other._values.TryGetValue(entry.Key, out var value) && value == entry.Value);
    public override bool Equals(object? obj) => Equals(obj as ShaderValues);
    public override int GetHashCode() => _values.Aggregate(Count, (hash, entry) => hash ^ HashCode.Combine(entry.Key, entry.Value));
}

internal sealed class ShaderValueConverter : JsonConverter<ShaderValue>
{
    private const string VectorForm = "A shader vector or colour is an object with x and y, x to z, or x to w.";
    private static readonly string[] Axes = ["x", "y", "z", "w"];

    public override ShaderValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Number: return reader.GetSingle();
            case JsonTokenType.True: return true;
            case JsonTokenType.False: return false;
            case JsonTokenType.String: return ShaderValue.FromImage(reader.GetString());
            case JsonTokenType.StartObject:
                var (value, seen) = (default(Vector4), 0);
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    var axis = reader.GetString() is { Length: 1 } name ? "xyzw".IndexOf(char.ToLowerInvariant(name[0])) : -1;
                    if (axis < 0 || !reader.Read() || reader.TokenType != JsonTokenType.Number) throw new JsonException(VectorForm);
                    value[axis] = reader.GetSingle();
                    seen |= 1 << axis;
                }
                return seen switch
                {
                    0b11 => new Vector2(value.X, value.Y),
                    0b111 => new Vector3(value.X, value.Y, value.Z),
                    0b1111 => value,
                    _ => throw new JsonException(VectorForm),
                };
            default: throw new JsonException("A shader parameter is a number, true or false, a vector, or the path of an image.");
        }
    }

    public override void Write(Utf8JsonWriter writer, ShaderValue value, JsonSerializerOptions options)
    {
        switch (value.Type)
        {
            case ShaderParameterType.Texture: writer.WriteStringValue(value.Image); break;
            case ShaderParameterType.Toggle: writer.WriteBooleanValue(value.Vector.X != 0); break;
            case ShaderParameterType.Float: writer.WriteNumberValue(value.Vector.X); break;
            default:
                writer.WriteStartObject();
                for (var i = 0; i < ShaderLayout.Components(value.Type); i++) writer.WriteNumber(Axes[i], value.Vector[i]);
                writer.WriteEndObject();
                break;
        }
    }
}

/// <summary>An object with a value for each name. A texture only a script holds has no path, so it is left out.</summary>
internal sealed class ShaderValuesConverter : JsonConverter<ShaderValues>
{
    private static readonly ShaderValueConverter Value = new();

    public override ShaderValues Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("Shader parameters are an object with a value for each name.");
        var values = new Dictionary<string, ShaderValue>(StringComparer.Ordinal);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.GetString()!;
            reader.Read();
            if (reader.TokenType != JsonTokenType.Null) values[name] = Value.Read(ref reader, typeof(ShaderValue), options);
        }
        return new(values);
    }

    public override void Write(Utf8JsonWriter writer, ShaderValues values, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var (name, value) in values.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            if (value is { Type: ShaderParameterType.Texture, Image: null }) continue;
            writer.WritePropertyName(name);
            Value.Write(writer, value, options);
        }
        writer.WriteEndObject();
    }
}
