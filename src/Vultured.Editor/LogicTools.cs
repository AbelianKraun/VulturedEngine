using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Logic;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] LogicTools() =>
    [
        Async("logic_graph_read", "Read a state machine or behaviour tree file, and what in it will not work.", true, async (a, token) =>
        {
            var key = a.Text("asset");
            return GraphInfo(key, Assets.ReadGraph(key), await LogicTypesOf(token));
        }, [GraphPath()]),
        Async("logic_graph_set", "Create or change a state machine or behaviour tree file: what a State machine or Behaviour tree component runs.", false, async (a, token) =>
        {
            var key = a.Text("asset");
            var types = await LogicTypesOf(token);
            using var locked = project.Lock();
            var exists = ProjectAssets.IsGraph(key) && File.Exists(Assets.TextureFile(key));
            var graph = exists ? Assets.ReadGraph(key) : LogicGraph.Parse(key, "{}");
            var json = JsonNode.Parse(graph.ToJson())!.AsObject();
            foreach (var member in a.GetProperty("settings").EnumerateObject())
            {
                string[] known = graph is BehaviourTreeGraph ? ["blackboard", "root", "nodes"] : ["blackboard", "machine"];
                if (!known.Contains(member.Name)) throw new ArgumentException($"Unknown setting '{member.Name}'. This graph has {string.Join(", ", known)}.");
                json[member.Name] = JsonNode.Parse(member.Value.GetRawText());
            }
            graph = LogicGraph.Parse(key, json.ToJsonString());
            if (LogicGraphEditing.Unplaced(graph)) graph = LogicGraphEditing.Arrange(graph);
            Assets.WriteGraph(key, graph, overwrite: exists);
            return GraphInfo(key, graph, types);
        }, [GraphPath(), new Parameter("settings", "object", "A list replaces the whole one it had. Both kinds: blackboard [{name, type (Bool, Int, Float, Text, Vector, Node), default, note}]. "
            + "A state machine: machine {entry, states, transitions}. A state is {name, enter [parts], update [parts], exit [parts], machine, final, history (Shallow, Deep), position {x, y}}. A transition is "
            + "{from (null for any state), to (a path such as Fight/Reload), event, conditions [parts], after in seconds, outcome (Any, Done, Succeeded, Failed), toSelf}. "
            + "A behaviour tree: root, the id of the node at the top, and nodes [{id, kind (Sequence, Selector, Parallel, Inverter, Succeed, Repeat, Cooldown, TimeLimit, Guard, Task), name, children [ids in order], "
            + "task (a part), conditions [parts of a guard], abort (None, Self, LowerPriority, Both), parallel (All, Any), count, until (Never, Success, Failure), seconds, position}]. "
            + "A part is {type, fields {name: value}, not}, with a type of logic_nodes. Boxes without any position are arranged.")]),
        Async("logic_nodes", "List the tasks and conditions that graphs can use, those of the project's scripts included, with their fields.", true, async (_, token) =>
            new
            {
                nodes = (await LogicTypesOf(token) ?? LogicType.BuiltIn).Select(type => new
                {
                    type.Type, type.Label, type.Category, type.Description, use = type.IsCondition ? "condition" : "task",
                    fields = type.Fields.Select(field => new { name = field.Name, kind = field.Kind, @default = field.Default, values = field.Values, tooltip = field.Tooltip, blackboard = field.BlackboardKey is not null }),
                }).ToArray(),
            }),
    ];

    private static Parameter GraphPath() => Value("asset", $"Path relative to Assets, ending in {StateMachineGraph.Extension} or {BehaviourTreeGraph.Extension}.");

    /// <summary>Null while the scripts do not compile.</summary>
    private async Task<LogicType[]?> LogicTypesOf(CancellationToken token)
    {
        if (Scripts.List().Length == 0) return LogicType.BuiltIn;
        try
        {
            var assembly = new ScriptAssembly((await Scripts.Compile(token)).Assembly);
            try { return [.. LogicType.BuiltIn, .. assembly.DescribeLogic()]; }
            finally { assembly.Unload(); }
        }
        catch (ScriptCompileException) { return null; }
    }

    private static object GraphInfo(string key, LogicGraph graph, LogicType[]? types) => new
    {
        asset = key, kind = graph is BehaviourTreeGraph ? "behaviour tree" : "state machine", graph = JsonNode.Parse(graph.ToJson()),
        problems = LogicProblems.Check(graph, types).Select(problem => problem.ToString()).Concat(types is null ? ["The scripts do not compile, so tasks and conditions of the project are not checked."] : []).ToArray(),
    };
}
