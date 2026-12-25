using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured;

/// <summary>What a string field marked with <see cref="AssetAttribute"/> refers to. Every value is a path under Assets/.</summary>
public enum AssetKind
{
    /// <summary>An image, for <c>App.LoadTexture</c>.</summary>
    Texture,
    /// <summary>A <c>.material.json</c> file, for <c>App.Materials</c>.</summary>
    Material,
    /// <summary>A model with its meshes, for <c>App.Assets.LoadImported</c>.</summary>
    Model,
    /// <summary>A WAV clip, for <c>App.PlaySoundEffect</c>.</summary>
    Audio,
    /// <summary>A <c>.prefab.json</c> file, for <c>App.Prefabs</c>.</summary>
    Prefab,
    /// <summary>A <c>.statemachine</c> or <c>.behaviourtree</c> file.</summary>
    Graph,
    /// <summary>A <c>.dialogue</c> file, for <c>App.Dialogue</c>.</summary>
    Dialogue,
}

/// <summary>Limits a number in the inspector and draws it as a slider.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class RangeAttribute(double min, double max) : Attribute
{
    public double Min { get; } = min;
    public double Max { get; } = max;
}

/// <summary>Explains a field when the pointer rests on it in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class TooltipAttribute(string text) : Attribute
{
    public string Text { get; } = text;
}

/// <summary>Starts a titled group above a field in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class HeaderAttribute(string text) : Attribute
{
    public string Text { get; } = text;
}

/// <summary>Keeps a saved field out of the inspector. The CLI and scripts still read and write it.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class HideInInspectorAttribute : Attribute;

/// <summary>Saves and shows a field or property that is not public.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class SerializeFieldAttribute : Attribute;

/// <summary>Edits a Vector3 (RGB) or Vector4 (RGBA) as a linear colour.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class ColorAttribute : Attribute;

/// <summary>Makes a string field an asset reference: the inspector picks it from the project, renames follow it and exports ship it.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class AssetAttribute(AssetKind kind) : Attribute
{
    public AssetKind Kind { get; } = kind;
}

/// <summary>
/// The values a node saves for the fields of its behaviours, by behaviour type. The runtime writes them to the instance
/// before <see cref="Behaviour.Start"/>, also when a script attaches the behaviour with <c>App.AddBehaviour</c>.
/// </summary>
public static class BehaviourFields
{
    /// <summary>Saves a value for <paramref name="field"/> of <typeparamref name="T"/> on this node. Null goes back to the script's default.</summary>
    /// <exception cref="ArgumentException"><typeparamref name="T"/> has no such editable field, or the value does not fit it.</exception>
    public static void SetBehaviourField<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(
        this Node node, string field, object? value) where T : Behaviour
    {
        var member = Member(typeof(T), field);
        if (value is null) node.ClearBehaviourField(typeof(T).FullName!, field);
        else node.StoreBehaviourField(typeof(T).FullName!, field, ScriptValue.Write(member.Kind, value));
    }

    /// <summary>The value this node saves for <paramref name="field"/> of <typeparamref name="T"/>, or null when the script's default applies.</summary>
    /// <exception cref="ArgumentException"><typeparamref name="T"/> has no such editable field, or the saved value does not fit it.</exception>
    public static object? GetBehaviourField<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(
        this Node node, string field) where T : Behaviour
    {
        var member = Member(typeof(T), field);
        return node.StoredBehaviourField(typeof(T).FullName!, field) is { } value ? member.Read(value, node) : null;
    }

    private static ScriptMember Member([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type type, string field) =>
        ScriptMember.Of(type).Find(member => member.Name == field)
            ?? throw new ArgumentException($"{type.FullName} has no editable field '{field}'.", nameof(field));

    internal static JsonNode? StoredBehaviourField(this Node node, string type, string field) =>
        node.BehaviourFields?.GetValueOrDefault(type)?[field];

    internal static void StoreBehaviourField(this Node node, string type, string field, JsonNode value)
    {
        node.BehaviourFields ??= new(StringComparer.Ordinal);
        if (node.BehaviourFields.GetValueOrDefault(type) is not { } fields) node.BehaviourFields[type] = fields = [];
        fields[field] = value;
    }

    internal static void ClearBehaviourField(this Node node, string type, string field)
    {
        if (node.BehaviourFields?.GetValueOrDefault(type) is not { } fields) return;
        fields.Remove(field);
        if (fields.Count == 0) node.ClearBehaviourFields(type);
    }

    internal static void ClearBehaviourFields(this Node node, string type)
    {
        node.BehaviourFields?.Remove(type);
        if (node.BehaviourFields is { Count: 0 }) node.BehaviourFields = null;
    }

    /// <summary>
    /// Writes the node's saved values to an instance whose <see cref="Behaviour.Node"/> is set. A value the script no longer
    /// has a field for, or that no longer fits it, is reported and skipped; it stays in the scene.
    /// </summary>
    internal static void Apply(Behaviour script)
    {
        if (script.Node.BehaviourFields?.GetValueOrDefault(script.GetType().FullName!) is { } fields) Write(script, script.GetType(), script.Node, fields, clear: false);
    }

    /// <summary>The values the fields of a running instance hold now. One without a saved form, such as an infinite number, is left out.</summary>
    /// <param name="report">Whether a value that is left out is logged.</param>
    internal static JsonObject Capture(Behaviour script, bool report = true)
    {
        var fields = new JsonObject();
        foreach (var member in ScriptMember.Of(script.GetType()))
        {
            try
            {
                var value = member.Get(script);
                fields[member.Name] = value is null ? null : ScriptValue.Write(member.Kind, value);
            }
            catch (Exception error) when (error is ArgumentException or TargetInvocationException)
            {
                if (report) Log.Warning($"Node '{script.Node.Name}': {script.GetType().FullName}.{member.Name} is not saved, {error.GetBaseException().Message}.");
            }
        }
        return fields;
    }

    /// <summary>Gives a running instance the values <see cref="Capture"/> read, including the empty ones.</summary>
    internal static void Restore(Behaviour script, JsonObject fields) => Write(script, script.GetType(), script.Node, fields, clear: true);

    /// <summary>Sets fields of a behaviour of <paramref name="node"/>, or of a part of a graph that runs on it.</summary>
    internal static void Write(object script, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type type, Node node, JsonObject fields, bool clear)
    {
        var members = ScriptMember.Of(type);
        foreach (var (name, value) in fields)
        {
            try
            {
                if (value is null && !clear) continue;
                var member = members.Find(member => member.Name == name) ?? throw new ArgumentException("the script has no such field");
                member.Set(script, value is null ? null : member.Read(value, node));
            }
            catch (ArgumentException error)
            {
                Log.Write(LogLevel.Warning, $"Node '{node.Name}': the saved value of {type.FullName}.{name} is ignored, {error.Message}.", new(LogTopic.Game, node));
            }
            catch (TargetInvocationException error)
            {
                Log.Write(LogLevel.Error, $"Node '{node.Name}': setting {type.FullName}.{name} failed. {error.InnerException}", new(LogTopic.Game, node, Exception: error));
            }
        }
    }
}

internal enum ScriptFieldKind { Boolean, Integer, Float, Double, Text, Enum, Vector2, Vector3, Vector4, Rotation, Color, ColorAlpha, Asset, Node }

/// <summary>A field or property of a behaviour that scenes can save.</summary>
internal sealed record ScriptMember(MemberInfo Info, Type Type, ScriptFieldKind Kind)
{
    private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    public string Name => Info.Name;

    /// <summary>The editable members of <paramref name="type"/>, base classes first. A member that hides or overrides another replaces it.</summary>
    public static List<ScriptMember> Of([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type type)
    {
        var members = new List<ScriptMember>();
        for (var level = type; level is not null && level != typeof(Behaviour) && level != typeof(Logic.LogicPart); level = level.BaseType)
        {
            var declared = new List<(int Order, ScriptMember Member)>();
            foreach (var field in level.GetFields(Declared))
                if (!field.IsInitOnly && !field.Name.StartsWith('<') && (field.IsPublic || field.IsDefined(typeof(SerializeFieldAttribute)))
                    && KindOf(field, field.FieldType) is { } kind)
                    declared.Add((field.MetadataToken, new(field, field.FieldType, kind)));
            foreach (var property in level.GetProperties(Declared))
                if (property is { GetMethod: { } get, SetMethod: { } set } && property.GetIndexParameters().Length == 0
                    && !set.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit))
                    && (get.IsPublic && set.IsPublic || property.IsDefined(typeof(SerializeFieldAttribute)))
                    && KindOf(property, property.PropertyType) is { } kind)
                    // An auto property's backing field gives its place among the fields.
                    declared.Add((level.GetField($"<{property.Name}>k__BackingField", Declared)?.MetadataToken ?? int.MaxValue,
                        new(property, property.PropertyType, kind)));
            members.InsertRange(0, declared.OrderBy(entry => entry.Order).Select(entry => entry.Member)
                .Where(member => !members.Exists(derived => derived.Name == member.Name)));
        }
        return members;
    }

    private static ScriptFieldKind? KindOf(MemberInfo member, Type type) =>
        type == typeof(bool) ? ScriptFieldKind.Boolean
        : type == typeof(int) ? ScriptFieldKind.Integer
        : type == typeof(float) ? ScriptFieldKind.Float
        : type == typeof(double) ? ScriptFieldKind.Double
        : type == typeof(string) ? member.IsDefined(typeof(AssetAttribute)) ? ScriptFieldKind.Asset : ScriptFieldKind.Text
        : type.IsEnum ? ScriptFieldKind.Enum
        : type == typeof(Vector2) ? ScriptFieldKind.Vector2
        : type == typeof(Vector3) ? member.IsDefined(typeof(ColorAttribute)) ? ScriptFieldKind.Color : ScriptFieldKind.Vector3
        : type == typeof(Vector4) ? member.IsDefined(typeof(ColorAttribute)) ? ScriptFieldKind.ColorAlpha : ScriptFieldKind.Vector4
        : type == typeof(Quaternion) ? ScriptFieldKind.Rotation
        : type == typeof(Node) ? ScriptFieldKind.Node
        : null;

    public object? Get(object script) => Info is FieldInfo field ? field.GetValue(script) : ((PropertyInfo)Info).GetValue(script);

    public void Set(object script, object? value)
    {
        if (Info is FieldInfo field) field.SetValue(script, value);
        else ((PropertyInfo)Info).SetValue(script, value);
    }

    /// <summary>The saved <paramref name="value"/> as this member's type, with node references looked up in the scene of <paramref name="owner"/>.</summary>
    public object? Read(JsonNode value, Node owner)
    {
        var read = ScriptValue.Read(Kind, value);
        switch (Kind)
        {
            case ScriptFieldKind.Enum:
                return Enum.TryParse(Type, (string)read, out var name) ? name
                    : throw new ArgumentException($"{Type.Name} has no value '{read}'");
            case ScriptFieldKind.Asset:
                return (string)read is { Length: > 0 } key ? key : null;
            case ScriptFieldKind.Node:
                var root = owner;
                while (root.Parent is { } parent) root = parent;
                return Scene.AuthoredNodes(root).FirstOrDefault(node => node.Id == (Guid)read)
                    ?? throw new ArgumentException($"the scene has no node '{read}'");
            default:
                return read;
        }
    }
}

/// <summary>
/// The JSON form of script field values. Vectors are objects with x, y, z and w like component settings, and enums are
/// names. References say what they are (<c>{"node": id}</c>, <c>{"asset": path}</c>), so copies, prefabs, asset renames and
/// exports follow them without knowing the script.
/// </summary>
internal static class ScriptValue
{
    public const string NodeKey = "node";
    public const string AssetKey = "asset";

    /// <summary>The CLR value; enums and assets as strings and nodes as their ID.</summary>
    public static object Read(ScriptFieldKind kind, JsonNode? value)
    {
        switch (kind)
        {
            case ScriptFieldKind.Boolean when value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False:
                return value.GetValueKind() == JsonValueKind.True;
            case ScriptFieldKind.Integer when Number(value) is { } number && number == Math.Floor(number) && number is >= int.MinValue and <= int.MaxValue:
                return (int)number;
            case ScriptFieldKind.Float when Number(value) is { } number && float.IsFinite((float)number):
                return (float)number;
            case ScriptFieldKind.Double when Number(value) is { } number:
                return number;
            case ScriptFieldKind.Text or ScriptFieldKind.Enum when Text(value) is { } text:
                return text;
            case ScriptFieldKind.Vector2 when Components(value, 2) is [var x, var y]:
                return new Vector2(x, y);
            case ScriptFieldKind.Vector3 or ScriptFieldKind.Color when Components(value, 3) is [var x, var y, var z]:
                return new Vector3(x, y, z);
            case ScriptFieldKind.Vector4 or ScriptFieldKind.ColorAlpha when Components(value, 4) is [var x, var y, var z, var w]:
                return new Vector4(x, y, z, w);
            case ScriptFieldKind.Rotation when Components(value, 4) is [var x, var y, var z, var w]
                && new Quaternion(x, y, z, w) is var rotation && IsRotation(rotation):
                // A saved unit rotation stays as it is, so reading and writing it again never drifts.
                return MathF.Abs(rotation.LengthSquared() - 1) < 1e-5f ? rotation : Quaternion.Normalize(rotation);
            case ScriptFieldKind.Asset when (Text(value) ?? Text(Member(value, AssetKey))) is { } key:
                return key;
            case ScriptFieldKind.Node when Guid.TryParse(Text(value) ?? Text(Member(value, NodeKey)), out var id):
                return id;
        }
        throw new ArgumentException($"{value?.ToJsonString() ?? "null"} is not {Expected(kind)}");
    }

    public static JsonNode Write(ScriptFieldKind kind, object value) => (kind, value) switch
    {
        (ScriptFieldKind.Boolean, bool flag) => JsonValue.Create(flag),
        (ScriptFieldKind.Integer, int number) => JsonValue.Create(number),
        (ScriptFieldKind.Float, float or int or double) when Convert.ToSingle(value, CultureInfo.InvariantCulture) is var number && float.IsFinite(number) =>
            JsonValue.Create(number),
        (ScriptFieldKind.Double, float or int or double) when Convert.ToDouble(value, CultureInfo.InvariantCulture) is var number && double.IsFinite(number) =>
            JsonValue.Create(number),
        (ScriptFieldKind.Text, string text) => JsonValue.Create(text),
        (ScriptFieldKind.Enum, string or Enum) => JsonValue.Create(value.ToString()!),
        (ScriptFieldKind.Vector2, Vector2 v) => Vector(v.X, v.Y),
        (ScriptFieldKind.Vector3 or ScriptFieldKind.Color, Vector3 v) => Vector(v.X, v.Y, v.Z),
        (ScriptFieldKind.Vector4 or ScriptFieldKind.ColorAlpha, Vector4 v) => Vector(v.X, v.Y, v.Z, v.W),
        (ScriptFieldKind.Rotation, Quaternion q) when IsRotation(q) => Vector(q.X, q.Y, q.Z, q.W),
        (ScriptFieldKind.Asset, string key) => new JsonObject { [AssetKey] = key.Replace('\\', '/') },
        (ScriptFieldKind.Node, Node node) => new JsonObject { [NodeKey] = node.Id.ToString() },
        (ScriptFieldKind.Node, Guid id) => new JsonObject { [NodeKey] = id.ToString() },
        _ => throw new ArgumentException($"{value} is not {Expected(kind)}"),
    };

    /// <summary>False for the zero quaternion a field without an initialiser holds. Reading and writing share it, so neither accepts what the other refuses.</summary>
    private static bool IsRotation(Quaternion value) => value.LengthSquared() is > 1e-8f and < float.PositiveInfinity;

    private static string Expected(ScriptFieldKind kind) => kind switch
    {
        ScriptFieldKind.Boolean => "true or false",
        ScriptFieldKind.Integer => "a whole number",
        ScriptFieldKind.Float or ScriptFieldKind.Double => "a finite number",
        ScriptFieldKind.Text => "text",
        ScriptFieldKind.Enum => "the name of an enum value",
        ScriptFieldKind.Vector2 => "a vector with x and y",
        ScriptFieldKind.Vector3 or ScriptFieldKind.Color => "a vector with x, y and z",
        ScriptFieldKind.Rotation => "a nonzero quaternion with x, y, z and w",
        ScriptFieldKind.Asset => "an asset path",
        ScriptFieldKind.Node => "a node ID",
        _ => "a vector with x, y, z and w",
    };

    private static JsonObject Vector(params ReadOnlySpan<float> values)
    {
        var result = new JsonObject();
        for (var i = 0; i < values.Length; i++)
            result["xyzw"[i].ToString()] = float.IsFinite(values[i]) ? values[i] : throw new ArgumentException("A vector needs finite numbers");
        return result;
    }

    private static JsonNode? Member(JsonNode? value, string name) => value is JsonObject { Count: 1 } reference ? reference[name] : null;

    private static string? Text(JsonNode? value) => value?.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    private static double? Number(JsonNode? value) => value?.GetValueKind() == JsonValueKind.Number
        && double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture) is var number && double.IsFinite(number) ? number : null;

    private static float[]? Components(JsonNode? value, int count)
    {
        // A different count means the field changed type, so the value must not be cut or padded.
        if (value is not JsonObject vector || vector.Count != count) return null;
        var values = new float[count];
        for (var i = 0; i < count; i++)
        {
            if (Number(vector["xyzw"[i].ToString()]) is not { } number || !float.IsFinite((float)number)) return null;
            values[i] = (float)number;
        }
        return values;
    }
}
#if !VULTURED_BROWSER

/// <summary>
/// What the editor knows of one script field. It holds no reflection objects, so it outlives the script assembly it came from.
/// </summary>
internal sealed record ScriptField(string Name, ScriptFieldKind Kind)
{
    /// <summary>What the field initialiser leaves in the field; null when that is no saveable value (no node, an infinite number, a zero quaternion).</summary>
    public JsonNode? Default { get; init; }
    public string? Tooltip { get; init; }
    public string? Header { get; init; }
    public bool Hidden { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public string[]? Values { get; init; }
    public bool Flags { get; init; }
    public AssetKind? Asset { get; init; }
    /// <summary>The types of blackboard values the field may name, for a task or condition of a graph; empty for all.</summary>
    public Logic.BlackboardType[]? BlackboardKey { get; init; }

    /// <summary>Whether an edit on several nodes writes only the axes the user changed. A colour or a rotation only makes sense whole.</summary>
    public bool PerMember => Kind is ScriptFieldKind.Vector2 or ScriptFieldKind.Vector3 or ScriptFieldKind.Vector4;

    /// <summary>
    /// The editable fields of a script type, with the defaults of a throwaway instance. When the constructor throws, the
    /// fields have no defaults and <paramref name="problem"/> says why.
    /// </summary>
    public static ScriptField[] Describe([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type type, out string? problem)
    {
        problem = null;
        object? instance = null;
        try { instance = Activator.CreateInstance(type)!; }
        catch (TargetInvocationException error) { problem = error.InnerException!.Message; }
        return [.. ScriptMember.Of(type).Select(member => Describe(member, instance))];
    }

    private static ScriptField Describe(ScriptMember member, object? instance)
    {
        var info = member.Info;
        var range = info.GetCustomAttribute<RangeAttribute>();
        return new(member.Name, member.Kind)
        {
            Default = instance is null ? null : DefaultOf(member, instance),
            Tooltip = info.GetCustomAttribute<TooltipAttribute>()?.Text,
            Header = info.GetCustomAttribute<HeaderAttribute>()?.Text,
            Hidden = info.IsDefined(typeof(HideInInspectorAttribute)),
            Min = range?.Min,
            Max = range?.Max,
            Values = member.Type.IsEnum ? Enum.GetNames(member.Type) : null,
            Flags = member.Type.IsDefined(typeof(FlagsAttribute)),
            Asset = info.GetCustomAttribute<AssetAttribute>()?.Kind,
            BlackboardKey = info.GetCustomAttribute<Logic.BlackboardKeyAttribute>()?.Types,
        };
    }

    private static JsonNode? DefaultOf(ScriptMember member, object instance)
    {
        try
        {
            var value = member.Get(instance);
            return value is null || member.Kind == ScriptFieldKind.Node ? null : ScriptValue.Write(member.Kind, value);
        }
        catch (Exception error) when (error is ArgumentException or TargetInvocationException) { return null; }
    }

    /// <summary>
    /// The value in its saved form. Refuses one of the wrong type or an unknown enum name. A number outside the range and
    /// several names for an enum without flags are refused only when <paramref name="entered"/> by the user: the runtime
    /// applies those a scene already holds, for example from before the script had a range.
    /// </summary>
    public JsonNode Parse(JsonNode? value, bool entered)
    {
        try
        {
            var read = ScriptValue.Read(Kind, value);
            if (Kind == ScriptFieldKind.Enum && ((string)read).Split(',', StringSplitOptions.TrimEntries) is var names
                && (entered && names.Length > 1 && !Flags || names.FirstOrDefault(name => !Values!.Contains(name) && !long.TryParse(name, out _)) is not null))
                throw new ArgumentException($"'{read}' is not one of {string.Join(", ", Values!)}");
            if (entered && Min is { } min && Max is { } max && read is int or float or double
                && Convert.ToDouble(read, CultureInfo.InvariantCulture) is var number && (number < (float)min && number < min || number > (float)max && number > max))
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"{number} is outside [{min}, {max}]"));
            return ScriptValue.Write(Kind, read);
        }
        catch (ArgumentException error) { throw new ArgumentException($"{Name}: {error.Message}."); }
    }

    /// <summary>What the inspector shows while the node saves nothing for this field.</summary>
    public JsonNode? Initial => Default ?? Kind switch
    {
        ScriptFieldKind.Boolean => false,
        ScriptFieldKind.Integer or ScriptFieldKind.Float or ScriptFieldKind.Double => 0,
        ScriptFieldKind.Text => "",
        ScriptFieldKind.Enum => Values is [var first, ..] ? first : "0",
        ScriptFieldKind.Vector2 => ScriptValue.Write(Kind, Vector2.Zero),
        ScriptFieldKind.Vector3 or ScriptFieldKind.Color => ScriptValue.Write(Kind, Vector3.Zero),
        ScriptFieldKind.Vector4 or ScriptFieldKind.ColorAlpha => ScriptValue.Write(Kind, Vector4.Zero),
        ScriptFieldKind.Rotation => ScriptValue.Write(Kind, Quaternion.Identity),
        _ => null,
    };
}
#endif
