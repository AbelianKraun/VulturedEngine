using System.Text.Json.Nodes;
using Vultured.Logic;

namespace Vultured.Editor;

/// <summary>Something in a state machine or a behaviour tree that will not work, and where in it.</summary>
internal readonly record struct LogicProblem(string Place, string Message, bool Breaks = false)
{
    public override string ToString() => Place.Length == 0 ? Message : $"{Place}: {Message}";
}

internal static class LogicProblems
{
    public static LogicType? Find(IReadOnlyList<LogicType> types, string name) => types.FirstOrDefault(type => type.Type == name);

    /// <summary>What will not work in the graphs of a project. One that cannot be read is an import problem.</summary>
    /// <param name="types">The classes of the project and the engine, or null when the scripts do not compile and nothing can tell which are missing.</param>
    public static IEnumerable<Problem> Assets(ProjectAssets assets, IReadOnlyList<LogicType>? types)
    {
        foreach (var key in assets.ListGraphs())
        {
            LogicGraph graph;
            try { graph = assets.ReadGraph(key); }
            catch (Exception error) when (error is not OutOfMemoryException) { continue; }
            foreach (var problem in Check(graph, types))
                yield return new(ProblemOrigin.Scan, problem.Breaks ? ProblemSource.References : ProblemSource.Assets, problem.Breaks ? LogLevel.Error : LogLevel.Warning, problem.ToString()) { Asset = key };
        }
    }

    public static IEnumerable<LogicProblem> Check(LogicGraph graph, IReadOnlyList<LogicType>? types) =>
        (graph is BehaviourTreeGraph tree ? CheckTree(tree, types) : CheckMachine((StateMachineGraph)graph, types)).Distinct();

    private static IEnumerable<LogicProblem> CheckTree(BehaviourTreeGraph tree, IReadOnlyList<LogicType>? types)
    {
        if (tree.Find(tree.Root) is null) yield return new("", "The tree has no root, so it does nothing.");
        var reached = LogicGraphEditing.Reached(tree);
        foreach (var node in tree.Nodes)
        {
            if (!reached.Contains(node.Id))
            {
                if (tree.Root != 0 && LogicGraphEditing.ParentOf(tree, node.Id) is null) yield return new(node.Label, "The root does not lead here, so it never runs.");
            }
            else if (node.Kind == TreeNodeKind.Task && node.Task is null) yield return new(node.Label, "It has no task.");
            else if (node.Kind != TreeNodeKind.Task && node.Children.Length == 0) yield return new(node.Label, "There is nothing below it.");
            else if (node is { Kind: TreeNodeKind.Guard, Conditions.Length: 0 }) yield return new(node.Label, "The guard has no condition, so it always lets its node run.");
            if (node.Task is { } task)
                foreach (var problem in CheckPart(node.Label, task, false, tree, types)) yield return problem;
            foreach (var condition in node.Conditions)
                foreach (var problem in CheckPart(node.Label, condition, true, tree, types)) yield return problem;
        }
    }

    private static IEnumerable<LogicProblem> CheckMachine(StateMachineGraph graph, IReadOnlyList<LogicType>? types)
    {
        if (graph.Machine.States.Length == 0) yield return new("", "The machine has no states, so it does nothing.");
        var machines = StateMachineGraph.All(graph.Machine).ToArray();
        // A transition into a machine reaches the states around its target too.
        var targets = machines.SelectMany(item => item.Machine.Transitions.Select(transition => item.Path + transition.To)).ToArray();
        foreach (var (path, machine) in machines)
        {
            foreach (var state in machine.States)
            {
                var place = path + state.Name;
                if (state != (machine.Find(machine.Entry ?? "") ?? machine.States[0]) && !targets.Any(target => target == place || target.StartsWith(place + "/", StringComparison.Ordinal)))
                    yield return new(place, "No transition leads here, so it is never active.");
                foreach (var part in (GraphPart[])[.. state.Enter, .. state.Update, .. state.Exit])
                    foreach (var problem in CheckPart(place, part, false, graph, types)) yield return problem;
            }
            foreach (var transition in machine.Transitions)
                foreach (var condition in transition.Conditions)
                    foreach (var problem in CheckPart($"{path}{transition.From ?? "Any state"} to {path}{transition.To}", condition, true, graph, types)) yield return problem;
        }
    }

    private static IEnumerable<LogicProblem> CheckPart(string place, GraphPart part, bool condition, LogicGraph graph, IReadOnlyList<LogicType>? types)
    {
        var kind = condition ? "condition" : "task";
        if (Find(types ?? LogicType.BuiltIn, part.Type) is not { } type)
        {
            if (types is not null) yield return new(place, $"No C# file under Assets defines the {kind} {part.Type}. It needs [LogicNode] and to derive from {(condition ? nameof(LogicCondition) : nameof(LogicTask))}.", Breaks: true);
            yield break;
        }
        if (type.IsCondition != condition)
        {
            yield return new(place, $"{part.Type} is a {(type.IsCondition ? "condition" : "task")}, which cannot be used as a {kind}.", Breaks: true);
            yield break;
        }
        foreach (var (name, value) in part.Fields ?? [])
        {
            if (Array.Find(type.Fields, field => field.Name == name) is not { } field)
            {
                yield return new(place, $"{type.Label} has no field {name}. Its saved value is not used.");
                continue;
            }
            string? wrong = null;
            try { _ = field.Parse(value, entered: false); }
            catch (ArgumentException error) { wrong = error.Message; }
            if (wrong is not null) yield return new(place, $"{type.Label}: {wrong}");
            else if (field.BlackboardKey is { } allowed && (string?)value is { Length: > 0 } key)
            {
                if (Array.Find(graph.Blackboard, entry => entry.Name == key) is not { } entry) yield return new(place, $"{type.Label}: the blackboard has no value '{key}'.");
                else if (allowed.Length > 0 && !allowed.Contains(entry.Type)) yield return new(place, $"{type.Label}: '{key}' is a {entry.Type}; {field.Name} needs a {string.Join(" or a ", allowed)}.");
            }
        }
    }

    /// <summary>Refuses a file of the other kind or one that cannot be read. A name without an ending is one that a script registers.</summary>
    public static void CheckGraph(LogicSettings settings, ProjectAssets assets, bool tree)
    {
        if (settings.Graph is not { } key || !ProjectAssets.IsGraph(key)) return;
        if (key.EndsWith(BehaviourTreeGraph.Extension, StringComparison.OrdinalIgnoreCase) != tree)
            throw new ArgumentException(tree ? $"Choose a {BehaviourTreeGraph.Extension} file." : $"Choose a {StateMachineGraph.Extension} file.");
        try { _ = assets.ReadGraph(key); }
        catch (Exception error) when (error is IOException or InvalidDataException) { throw new ArgumentException($"The graph {key} cannot be read: {error.Message}", error); }
    }

    /// <summary>The start values of a component that its graph does not take.</summary>
    public static IEnumerable<string> Values(Node node, ProjectAssets assets)
    {
        foreach (var settings in (LogicSettings?[])[node.Components?.StateMachine, node.Components?.BehaviourTree])
        {
            if (settings is not { Graph: { } key, Values: { } values } || !ProjectAssets.IsGraph(key)) continue;
            LogicGraph graph;
            try { graph = assets.ReadGraph(key); }
            catch (Exception error) when (error is not OutOfMemoryException) { continue; }
            foreach (var (name, value) in values)
                if (Wrong(node, graph, name, value) is { } wrong) yield return $"{key}: {wrong}";
        }
    }

    private static string? Wrong(Node node, LogicGraph graph, string name, JsonNode? value)
    {
        if (Array.Find(graph.Blackboard, entry => entry.Name == name) is not { } entry) return $"The blackboard has no value '{name}'. The one saved on the object is not used.";
        try { value = BlackboardEntry.Check(name, entry.Type, value); }
        catch (ArgumentException error) { return error.Message; }
        return entry.Type == BlackboardType.Node && value is not null && ComponentEditing.FindReference(node, ((Guid)ScriptValue.Read(ScriptFieldKind.Node, value)).ToString()) is null
            ? $"The node of the blackboard value '{name}' is not in the scene." : null;
    }
}
