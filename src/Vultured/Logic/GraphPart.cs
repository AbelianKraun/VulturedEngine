using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;

namespace Vultured.Logic;

/// <summary>A task or a condition as a graph keeps it: the class and the values of its fields that differ from the class's own.</summary>
public sealed record GraphPart(string Type)
{
    /// <summary>Field values by name, in the form nodes save for their behaviours.</summary>
    public JsonObject? Fields { get; init; }
    /// <summary>A condition that holds when its class says it does not.</summary>
    public bool Not { get; init; }

    /// <summary>A part for a graph that a script builds: <c>GraphPart.Of&lt;MoveTo&gt;(move =&gt; move.Target = "post")</c>.</summary>
    public static GraphPart Of<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>(Action<T>? configure = null, bool not = false)
        where T : LogicPart, new()
    {
        var part = new T();
        var plain = new T();
        configure?.Invoke(part);
        var fields = new JsonObject();
        foreach (var member in ScriptMember.Of(typeof(T)))
            if (member.Get(part) is { } value && !Equals(value, member.Get(plain))) fields[member.Name] = ScriptValue.Write(member.Kind, value);
        return new(typeof(T).FullName!) { Fields = fields.Count == 0 ? null : fields, Not = not };
    }

    /// <summary>The name of the class without its namespace.</summary>
    internal string ShortType => Type[(Type.LastIndexOfAny(['.', '+']) + 1)..];
}
