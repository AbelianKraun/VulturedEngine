using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vultured.Logic;

/// <summary>What a history state remembers of the machine it is in.</summary>
public enum StateHistory
{
    /// <summary>An ordinary state.</summary>
    None,
    /// <summary>Goes to the state of this machine that was active last. The machines inside it begin at their entries.</summary>
    Shallow,
    /// <summary>Goes to the state that was active last, and so do the machines inside it.</summary>
    Deep,
}

/// <summary>How far a state must be for a transition to leave it.</summary>
public enum StateOutcome
{
    /// <summary>At any time.</summary>
    Any,
    /// <summary>Its update tasks have ended and the machine inside it is in a final state.</summary>
    Done,
    /// <summary>Done, and no task failed.</summary>
    Succeeded,
    /// <summary>Done, and a task failed.</summary>
    Failed,
}

/// <summary>A state of a <see cref="LogicMachine"/>.</summary>
public sealed record LogicState(string Name)
{
    /// <summary>Tasks that run for one step when the state begins, in order.</summary>
    public GraphPart[] Enter { get; init; } = [];
    /// <summary>Tasks that run together while the state is active, each until it ends.</summary>
    public GraphPart[] Update { get; init; } = [];
    /// <summary>Tasks that run for one step when the state ends, in order.</summary>
    public GraphPart[] Exit { get; init; } = [];
    /// <summary>States inside this one, of which one is active while this state is.</summary>
    public LogicMachine? Machine { get; init; }
    /// <summary>Reaching this state ends its machine: the whole graph for the outermost one, or the state around it.</summary>
    public bool Final { get; init; }
    /// <summary>Makes this a history state, which only stands for another one and has no tasks.</summary>
    public StateHistory History { get; init; }
    /// <summary>Where the editor draws it.</summary>
    public Vector2 Position { get; init; }
}

/// <summary>A way from one state to another. All that it asks for must hold.</summary>
public sealed record LogicTransition(string? From, string To)
{
    /// <summary>The event that takes it, sent with <see cref="LogicRunner.Send"/> or by a task.</summary>
    public string? Event { get; init; }
    public GraphPart[] Conditions { get; init; } = [];
    /// <summary>Seconds the state must have been active.</summary>
    public float After { get; init; }
    public StateOutcome Outcome { get; init; }
    /// <summary>For one from any state: also taken when its target is the active state, which then begins again.</summary>
    public bool ToSelf { get; init; }
}

/// <summary>States and the transitions between them, in the order they are tried.</summary>
public sealed record LogicMachine
{
    /// <summary>The state it begins with. Null is the first one.</summary>
    public string? Entry { get; init; }
    public LogicState[] States { get; init; } = [];
    /// <summary>
    /// <see cref="LogicTransition.From"/> names a state of this machine, or is null for any. <see cref="LogicTransition.To"/> may also
    /// name a state inside one of them, as in <c>Fight/Reload</c>.
    /// </summary>
    public LogicTransition[] Transitions { get; init; } = [];
    /// <summary>Where the editor draws the box that transitions from any state leave.</summary>
    public Vector2 AnyPosition { get; init; }

    /// <summary>The state at a path below this machine, such as <c>Fight/Reload</c>.</summary>
    public LogicState? Find(string path)
    {
        var machine = this;
        LogicState? state = null;
        foreach (var name in path.Split('/'))
        {
            state = machine?.States.FirstOrDefault(state => state.Name == name);
            if (state is null) return null;
            machine = state.Machine;
        }
        return state;
    }
}

/// <summary>
/// The rules of a finite state machine, kept in a <c>.statemachine</c> file under Assets. A <see cref="StateMachineSettings"/>
/// component runs it on a node, and scripts build one with <c>App.RegisterGraph</c>.
/// </summary>
public sealed record StateMachineGraph : LogicGraph
{
    public const string Extension = ".statemachine";

    public LogicMachine Machine { get; init; } = new();

    /// <exception cref="InvalidDataException">The text is not a state machine.</exception>
    public static StateMachineGraph Parse(string json) => Parse(json, LogicJson.Default.StateMachineGraph, "state machine");

    public override string ToJson() => JsonSerializer.Serialize(this, LogicJson.Default.StateMachineGraph);

    internal override IEnumerable<GraphPart> Parts => All(Machine).SelectMany(entry => entry.Machine.Transitions.SelectMany(transition => transition.Conditions)
        .Concat(entry.Machine.States.SelectMany(state => (GraphPart[])[.. state.Enter, .. state.Update, .. state.Exit])));

    /// <summary>A machine with every machine inside it, and the path of the state each one is in.</summary>
    internal static IEnumerable<(string Path, LogicMachine Machine)> All(LogicMachine machine, string path = "") =>
        machine.States.Where(state => state.Machine is not null).SelectMany(state => All(state.Machine!, path + state.Name + "/")).Prepend((path, machine));

    /// <inheritdoc/>
    public override void Validate()
    {
        ValidateBlackboard();
        foreach (var (path, machine) in All(Machine))
        {
            var where = path.Length == 0 ? "" : $" in '{path[..^1]}'";
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var state in machine.States)
            {
                if (string.IsNullOrWhiteSpace(state.Name) || state.Name.Contains('/')) throw new ArgumentException($"A state{where} needs a name without '/'.");
                if (!names.Add(state.Name)) throw new ArgumentException($"There are two states '{path}{state.Name}'.");
                if (state.History == StateHistory.None) continue;
                if (state.Machine is not null || state.Final || state.Enter.Length + state.Update.Length + state.Exit.Length > 0)
                    throw new ArgumentException($"The history state '{path}{state.Name}' stands for another state, so it holds no tasks or states of its own.");
                if (machine.Transitions.Any(transition => transition.From == state.Name))
                    throw new ArgumentException($"Nothing can leave the history state '{path}{state.Name}', because it is never active.");
            }
            if (path.Length > 0 && machine.States.Length == 0) throw new ArgumentException($"The machine{where} has no states.");
            if (machine.States.Length > 0 && machine.States.All(state => state.History != StateHistory.None))
                throw new ArgumentException($"The machine{where} has only history states.");
            if (machine.Entry is { } entry && !names.Contains(entry)) throw new ArgumentException($"The entry '{path}{entry}' is not one of the states.");
            foreach (var transition in machine.Transitions)
            {
                if (transition.From is { } from && !names.Contains(from)) throw new ArgumentException($"A transition{where} leaves '{from}', which is not one of the states.");
                if (machine.Find(transition.To) is null) throw new ArgumentException($"A transition{where} goes to '{transition.To}', which is not one of the states.");
                if (!float.IsFinite(transition.After) || transition.After < 0) throw new ArgumentException($"The transition to '{path}{transition.To}' waits for a number of seconds from 0.");
            }
        }
        ValidateParts();
    }
}

/// <summary>What state machines and behaviour trees have in common as assets.</summary>
public abstract record LogicGraph
{
    /// <summary>The values the graph shares with scripts.</summary>
    public BlackboardEntry[] Blackboard { get; init; } = [];

    public abstract string ToJson();

    /// <exception cref="ArgumentException">A name is missing, doubled or unknown, or a value is out of range.</exception>
    public abstract void Validate();

    /// <summary>Every task and condition of the graph.</summary>
    internal abstract IEnumerable<GraphPart> Parts { get; }

    internal static bool IsGraph(string? key) => key is not null
        && (key.EndsWith(StateMachineGraph.Extension, StringComparison.OrdinalIgnoreCase) || key.EndsWith(BehaviourTreeGraph.Extension, StringComparison.OrdinalIgnoreCase));

    /// <summary>Reads the kind of graph that the ending of <paramref name="key"/> names.</summary>
    /// <exception cref="InvalidDataException">The text is not such a graph.</exception>
    internal static LogicGraph Parse(string key, string json) =>
        key.EndsWith(StateMachineGraph.Extension, StringComparison.OrdinalIgnoreCase) ? StateMachineGraph.Parse(json)
        : key.EndsWith(BehaviourTreeGraph.Extension, StringComparison.OrdinalIgnoreCase) ? BehaviourTreeGraph.Parse(json)
        : throw new InvalidDataException($"'{key}' is neither a {StateMachineGraph.Extension} nor a {BehaviourTreeGraph.Extension} file.");

    private protected static T Parse<T>(string json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, string what) where T : LogicGraph
    {
        try
        {
            var graph = JsonSerializer.Deserialize(json, type) ?? throw new InvalidDataException($"The {what} is empty.");
            graph.Validate();
            return graph;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidDataException($"The {what} cannot be read. {error.Message}", error);
        }
    }

    private protected void ValidateBlackboard()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Blackboard)
        {
            if (string.IsNullOrWhiteSpace(entry.Name)) throw new ArgumentException("A blackboard value needs a name.");
            if (!names.Add(entry.Name)) throw new ArgumentException($"There are two blackboard values '{entry.Name}'.");
            if (entry is { Type: BlackboardType.Node, Default: not null })
                throw new ArgumentException($"The blackboard value '{entry.Name}' is a node, which only the component on a node can give.");
            BlackboardEntry.Check(entry.Name, entry.Type, entry.Default);
        }
    }

    private protected void ValidateParts()
    {
        if (Parts.Any(part => string.IsNullOrWhiteSpace(part.Type))) throw new ArgumentException("A task or a condition names no class.");
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true, WriteIndented = true, IncludeFields = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault)]
[JsonSerializable(typeof(StateMachineGraph))]
[JsonSerializable(typeof(BehaviourTreeGraph))]
internal sealed partial class LogicJson : JsonSerializerContext;
