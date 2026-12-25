using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Vultured.Logic;

/// <summary>What the State machine and Behaviour tree components have in common.</summary>
public abstract record LogicSettings
{
    /// <summary>The file under Assets, or a name given to <c>App.RegisterGraph</c>.</summary>
    public string? Graph { get; init; }
    /// <summary>Begins with the scene. Otherwise a script calls <see cref="LogicRunner.Start"/>.</summary>
    public bool AutoStart { get; init; } = true;
    /// <summary>What this node starts blackboard values with, in place of the graph's defaults: by name, in the form of script fields.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonObject? Values { get; init; }

    private protected JsonObject Including(string name, object value)
    {
        var kind = value switch
        {
            bool => ScriptFieldKind.Boolean,
            int => ScriptFieldKind.Integer,
            float => ScriptFieldKind.Float,
            string => ScriptFieldKind.Text,
            System.Numerics.Vector3 => ScriptFieldKind.Vector3,
            Node => ScriptFieldKind.Node,
            _ => throw new ArgumentException($"A blackboard cannot hold a {value.GetType().Name}.", nameof(value)),
        };
        var values = Values?.DeepClone().AsObject() ?? [];
        values[name] = ScriptValue.Write(kind, value);
        return values;
    }
}

/// <summary>Runs a <see cref="StateMachineGraph"/> on the node. <c>App.GetStateMachine(node)</c> drives it.</summary>
public sealed record StateMachineSettings : LogicSettings
{
    /// <summary>The same settings with a start value for the blackboard: bool, int, float, string, Vector3 or <see cref="Node"/>.</summary>
    public StateMachineSettings With(string name, object value) => this with { Values = Including(name, value) };
}

/// <summary>Runs a <see cref="BehaviourTreeGraph"/> on the node. <c>App.GetBehaviourTree(node)</c> drives it.</summary>
public sealed record BehaviourTreeSettings : LogicSettings
{
    /// <summary>Begins again in the step after the tree ended.</summary>
    public bool Loop { get; init; } = true;

    /// <inheritdoc cref="StateMachineSettings.With"/>
    public BehaviourTreeSettings With(string name, object value) => this with { Values = Including(name, value) };
}
