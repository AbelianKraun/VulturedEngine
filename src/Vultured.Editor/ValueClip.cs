using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

/// <summary>What a copy in the inspector holds.</summary>
internal enum ClipKind { Component, Behaviour, Field, Transform }

/// <summary>
/// Values copied in the inspector, as JSON text on the clipboard, so another editor window can paste them.
/// </summary>
/// <param name="Of">What the values fit: the component, the behaviour type, or the kind of field value. Empty for a transform.</param>
internal sealed record ValueClip(ClipKind Kind, string Of, JsonNode Value)
{
    private const string Marker = "vulturedValues";

    public string Write() => new JsonObject { [Marker] = Kind.ToString(), ["of"] = Of, ["value"] = Value.DeepClone() }.ToJsonString();

    /// <summary>The copied values in <paramref name="text"/>, or null when it is anything else.</summary>
    public static ValueClip? Parse(string? text)
    {
        if (text?.StartsWith($"{{\"{Marker}\"", StringComparison.Ordinal) != true) return null;
        try
        {
            var clip = JsonNode.Parse(text)!.AsObject();
            return clip["value"] is { } value && Enum.TryParse<ClipKind>(clip[Marker]!.GetValue<string>(), out var kind)
                && (kind == ClipKind.Field || value is JsonObject) ? new(kind, clip["of"]?.GetValue<string>() ?? "", value) : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Names the values a field takes. Fields with the same name exchange values: any two colors, or a script's number and a
    /// light's intensity. An angle in radians does not mix with plain numbers, and text only fits the field it came from.
    /// </summary>
    public static string FieldKind(ComponentType type, ComponentField field)
    {
        if (ComponentEditing.InDegrees(type, field.Name)) return "radians";
        var value = Nullable.GetUnderlyingType(field.Type) ?? field.Type;
        return value == typeof(float) ? "number"
            : value == typeof(int) ? "integer"
            : value == typeof(bool) ? "boolean"
            : value == typeof(Vector2) ? "vector2"
            : value == typeof(Vector3) ? field.IsColor ? "color" : "vector3"
            : value == typeof(Vector4) ? field.IsColor ? "colorAlpha" : "vector4"
            : value == typeof(Quaternion) ? "rotation"
            : value == typeof(string) || value == typeof(string[]) || value == typeof(uint) || value == typeof(byte) ? $"{type.Name}.{field.Name}"
            : value.Name;
    }

    /// <inheritdoc cref="FieldKind(ComponentType, ComponentField)"/>
    public static string FieldKind(string type, ScriptField field) => field.Kind switch
    {
        ScriptFieldKind.Float or ScriptFieldKind.Double => "number",
        ScriptFieldKind.Enum => $"{type}.{field.Name}",
        ScriptFieldKind.Asset => $"asset.{field.Asset}",
        _ => JsonNamingPolicy.CamelCase.ConvertName(field.Kind.ToString()),
    };
}
