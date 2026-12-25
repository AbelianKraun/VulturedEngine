using System.Numerics;
using System.Text.Json.Nodes;
using Vultured.Logic;

namespace Vultured.Editor;

/// <summary>
/// The steps that change a state machine or a behaviour tree. Each returns a new graph and leaves the given one as it is. A machine is
/// named by the path of the state it is in, "" for the outermost.
/// </summary>
internal static class LogicGraphEditing
{
    public static LogicGraph Starter(string key) => key.EndsWith(BehaviourTreeGraph.Extension, StringComparison.OrdinalIgnoreCase)
        ? new BehaviourTreeGraph { Root = 1, Nodes = [new(1, TreeNodeKind.Selector)] }
        : new StateMachineGraph { Machine = new() { States = [new("Idle") { Position = new(200, 0) }] } };

    public static LogicMachine? Machine(StateMachineGraph graph, string path) =>
        path.Length == 0 ? graph.Machine : graph.Machine.Find(path)?.Machine;

    public static StateMachineGraph With(StateMachineGraph graph, string path, Func<LogicMachine, LogicMachine> change) =>
        graph with { Machine = Map(graph.Machine, "", (place, machine) => place == path ? change(machine) : machine) };

    /// <summary>Changes every machine, the ones inside first.</summary>
    private static LogicMachine Map(LogicMachine machine, string path, Func<string, LogicMachine, LogicMachine> change) => change(path, machine with
    {
        States = [.. machine.States.Select(state => state.Machine is { } inner ? state with { Machine = Map(inner, Into(path, state.Name), change) } : state)],
    });

    public static string Into(string path, string state) => path.Length == 0 ? state : $"{path}/{state}";

    private static bool Inside(string path, string state) => path == state || path.StartsWith(state + "/", StringComparison.Ordinal);

    public static StateMachineGraph ChangeState(StateMachineGraph graph, string path, string state, Func<LogicState, LogicState> change) =>
        With(graph, path, machine => machine with { States = [.. machine.States.Select(item => item.Name == state ? change(item) : item)] });

    public static StateMachineGraph AddState(StateMachineGraph graph, string path, LogicState state, out string name)
    {
        var free = name = Free(state.Name, Machine(graph, path)!.States.Select(item => item.Name));
        return With(graph, path, machine => machine with { States = [.. machine.States, state with { Name = free }] });
    }

    /// <summary>Removes a state with the transitions that leave it or go into it.</summary>
    public static StateMachineGraph RemoveState(StateMachineGraph graph, string path, string state)
    {
        var gone = Into(path, state);
        graph = graph with
        {
            Machine = Map(graph.Machine, "", (place, machine) => machine with { Transitions = [.. machine.Transitions.Where(item => !Inside(Into(place, item.To), gone))] }),
        };
        return With(graph, path, machine => machine with
        {
            Entry = machine.Entry == state ? null : machine.Entry,
            States = [.. machine.States.Where(item => item.Name != state)],
            Transitions = [.. machine.Transitions.Where(item => item.From != state)],
        });
    }

    /// <summary>Takes the machine out of a state, with the transitions elsewhere that go into it.</summary>
    public static StateMachineGraph RemoveMachine(StateMachineGraph graph, string path, string state)
    {
        var inner = Into(path, state) + "/";
        graph = graph with
        {
            Machine = Map(graph.Machine, "", (place, machine) => machine with { Transitions = [.. machine.Transitions.Where(item => !Into(place, item.To).StartsWith(inner, StringComparison.Ordinal))] }),
        };
        return ChangeState(graph, path, state, item => item with { Machine = null });
    }

    /// <exception cref="ArgumentException">The name is taken or cannot be one.</exception>
    public static StateMachineGraph RenameState(StateMachineGraph graph, string path, string state, string name)
    {
        if (name == state) return graph;
        if (string.IsNullOrWhiteSpace(name) || name.Contains('/')) throw new ArgumentException("A state needs a name without '/'.");
        if (Machine(graph, path)!.States.Any(item => item.Name == name)) throw new ArgumentException($"There is a state '{name}' already.");
        var (old, next) = (Into(path, state), Into(path, name));
        graph = graph with
        {
            // The machines inside the state name their own states, whatever it is called.
            Machine = Map(graph.Machine, "", (place, machine) => Inside(place, old) ? machine : machine with
            {
                Transitions = [.. machine.Transitions.Select(item => Into(place, item.To) is var to && Inside(to, old)
                    ? item with { To = (next + to[old.Length..])[(place.Length == 0 ? 0 : place.Length + 1)..] } : item)],
            }),
        };
        return With(graph, path, machine => machine with
        {
            Entry = machine.Entry == state ? name : machine.Entry,
            States = [.. machine.States.Select(item => item.Name == state ? item with { Name = name } : item)],
            Transitions = [.. machine.Transitions.Select(item => item.From == state ? item with { From = name } : item)],
        });
    }

    public static StateMachineGraph AddTransition(StateMachineGraph graph, string path, string? from, string to, out int number)
    {
        number = Machine(graph, path)!.Transitions.Length;
        return With(graph, path, machine => machine with { Transitions = [.. machine.Transitions, new(from, to)] });
    }

    public static StateMachineGraph ChangeTransition(StateMachineGraph graph, string path, int number, Func<LogicTransition, LogicTransition> change) =>
        With(graph, path, machine => machine with { Transitions = [.. machine.Transitions.Select((item, index) => index == number ? change(item) : item)] });

    public static StateMachineGraph RemoveTransition(StateMachineGraph graph, string path, int number) =>
        With(graph, path, machine => machine with { Transitions = [.. machine.Transitions.Where((_, index) => index != number)] });

    /// <summary>Lets a transition be tried before or after its neighbour from the same state.</summary>
    public static StateMachineGraph MoveTransition(StateMachineGraph graph, string path, int number, bool earlier, out int moved)
    {
        var all = Machine(graph, path)!.Transitions;
        var other = Enumerable.Range(0, all.Length).Where(index => all[index].From == all[number].From && (earlier ? index < number : index > number))
            .Select(index => (int?)index).OrderBy(index => Math.Abs(index!.Value - number)).FirstOrDefault();
        moved = other ?? number;
        if (other is not { } place) return graph;
        var next = all.ToArray();
        (next[number], next[place]) = (next[place], next[number]);
        return With(graph, path, machine => machine with { Transitions = next });
    }

    /// <summary>Whether another transition from the same state comes before or after this one.</summary>
    public static bool CanMove(LogicMachine machine, int number, bool earlier) =>
        (earlier ? machine.Transitions[..number] : machine.Transitions[(number + 1)..]).Any(item => item.From == machine.Transitions[number].From);

    /// <summary>The paths, below a machine, of the states a transition of it may go to.</summary>
    public static IEnumerable<string> Paths(LogicMachine machine, string path = "") => machine.States.SelectMany(state =>
        (state.Machine is { } inner ? Paths(inner, Into(path, state.Name)) : []).Prepend(Into(path, state.Name)));

    public static BehaviourTreeGraph ChangeNode(BehaviourTreeGraph tree, int id, Func<TreeNode, TreeNode> change) =>
        tree with { Nodes = [.. tree.Nodes.Select(node => node.Id == id ? change(node) : node)] };

    /// <summary>Adds a node below <paramref name="parent"/>, or loose. The first node of a tree is its root.</summary>
    public static BehaviourTreeGraph AddNode(BehaviourTreeGraph tree, TreeNode node, int? parent, out int id)
    {
        id = tree.Nodes.Select(item => item.Id).DefaultIfEmpty().Max() + 1;
        tree = tree with { Nodes = [.. tree.Nodes, node with { Id = id, Children = [] }], Root = tree.Root == 0 ? id : tree.Root };
        return parent is { } above ? Connect(tree, above, id) : tree;
    }

    /// <summary>Removes a node. What was below it stays, loose.</summary>
    public static BehaviourTreeGraph RemoveNode(BehaviourTreeGraph tree, int id)
    {
        tree = Disconnect(tree, id);
        return tree with { Nodes = [.. tree.Nodes.Where(node => node.Id != id)], Root = tree.Root == id ? 0 : tree.Root };
    }

    public static TreeNode? ParentOf(BehaviourTreeGraph tree, int id) => Array.Find(tree.Nodes, node => node.Children.Contains(id));

    public static BehaviourTreeGraph Disconnect(BehaviourTreeGraph tree, int child) => ParentOf(tree, child) is { } parent
        ? ChangeNode(tree, parent.Id, node => node with { Children = [.. node.Children.Where(id => id != child)] }) : tree;

    /// <summary>
    /// Puts a node below another, taking it from where it was. A decorator lets go of the node it held. Putting the root below a loose
    /// node makes the top of that one the root.
    /// </summary>
    /// <exception cref="ArgumentException">The parent is a task, or below the child.</exception>
    public static BehaviourTreeGraph Connect(BehaviourTreeGraph tree, int parent, int child)
    {
        var above = tree.Find(parent)!;
        if (above.Kind == TreeNodeKind.Task) throw new ArgumentException("A task has nothing below it.");
        var top = parent;
        for (TreeNode? node = above; node is not null; node = ParentOf(tree, node.Id))
        {
            if (node.Id == child) throw new ArgumentException("A node cannot be below itself.");
            top = node.Id;
        }
        tree = Disconnect(tree, child);
        tree = ChangeNode(tree, parent, node => node with { Children = TreeNode.IsDecorator(node.Kind) ? [child] : [.. node.Children, child] });
        return Ordered(tree with { Root = tree.Root == child ? top : tree.Root }, parent);
    }

    /// <summary>Moves a node. Its place from left to right is its place in the order of its neighbours.</summary>
    public static BehaviourTreeGraph MoveNode(BehaviourTreeGraph tree, int id, Vector2 position)
    {
        if (tree.Find(id)!.Position == position) return tree;
        tree = ChangeNode(tree, id, node => node with { Position = position });
        return ParentOf(tree, id) is { } parent ? Ordered(tree, parent.Id) : tree;
    }

    private static BehaviourTreeGraph Ordered(BehaviourTreeGraph tree, int parent) =>
        ChangeNode(tree, parent, node => node with { Children = [.. node.Children.OrderBy(child => tree.Find(child)!.Position.X)] });

    /// <summary>Makes a node another kind of the same sort, keeping what both have.</summary>
    public static BehaviourTreeGraph ChangeKind(BehaviourTreeGraph tree, int id, TreeNodeKind kind) => ChangeNode(tree, id, node => new(id, kind)
    {
        Name = node.Name, Children = node.Children, Position = node.Position,
        Seconds = kind is TreeNodeKind.Cooldown or TreeNodeKind.TimeLimit ? node.Seconds > 0 ? node.Seconds : 1 : 0,
        Conditions = kind == TreeNodeKind.Guard ? node.Conditions : [], Abort = kind == TreeNodeKind.Guard ? node.Abort : default,
    });

    /// <summary>The kinds that <see cref="ChangeKind"/> can turn this one into.</summary>
    public static IEnumerable<TreeNodeKind> KindsLike(TreeNodeKind kind) => kind == TreeNodeKind.Task ? [kind]
        : Enum.GetValues<TreeNodeKind>().Where(other => other != TreeNodeKind.Task && TreeNode.IsDecorator(other) == TreeNode.IsDecorator(kind));

    /// <summary>The nodes the root leads to.</summary>
    public static HashSet<int> Reached(BehaviourTreeGraph tree)
    {
        var reached = new HashSet<int>();
        Visit(tree.Root);
        return reached;

        void Visit(int id)
        {
            if (tree.Find(id) is not { } node || !reached.Add(id)) return;
            foreach (var child in node.Children) Visit(child);
        }
    }

    /// <summary>Whether no box has a place, as in a graph written without positions.</summary>
    public static bool Unplaced(LogicGraph graph) => graph switch
    {
        BehaviourTreeGraph tree => Together(tree.Nodes.Select(node => node.Position)),
        StateMachineGraph machine => StateMachineGraph.All(machine.Machine).All(item => Together(item.Machine.States.Select(state => state.Position))),
        _ => false,
    };

    private static bool Together(IEnumerable<Vector2> places) => places.All(place => place == default);

    /// <summary>Lays the boxes out: a tree from the top down in the order of its nodes, the states of each machine in rows.</summary>
    public static LogicGraph Arrange(LogicGraph graph)
    {
        var step = NodeCanvas.BoxSize + new Vector2(44, 60);
        if (graph is StateMachineGraph machine)
            return machine with
            {
                Machine = Map(machine.Machine, "", (_, item) =>
                {
                    var wide = Math.Max(2, (int)MathF.Ceiling(MathF.Sqrt(item.States.Length)));
                    return item with { AnyPosition = default, States = [.. item.States.Select((state, index) => state with { Position = new((index % wide + 1) * step.X, index / wide * step.Y) })] };
                }),
            };
        var tree = (BehaviourTreeGraph)graph;
        var places = new Dictionary<int, Vector2>();
        var leaves = 0;
        Place(tree.Root, 0);
        foreach (var node in tree.Nodes)
            if (!places.ContainsKey(node.Id) && ParentOf(tree, node.Id) is null) Place(node.Id, 0);
        return tree with { Nodes = [.. tree.Nodes.Select(node => node with { Position = places[node.Id] })] };

        float Place(int id, int depth)
        {
            if (tree.Find(id) is not { } node) return 0;
            var x = node.Children.Length == 0 ? leaves++ * (NodeCanvas.BoxSize.X + 24) : node.Children.Select(child => Place(child, depth + 1)).ToArray().Average();
            places[id] = new(MathF.Round(x), depth * (NodeCanvas.BoxSize.Y + 44));
            return x;
        }
    }

    public static LogicGraph AddValue(LogicGraph graph, BlackboardType type, out string name)
    {
        var free = name = Free(type switch { BlackboardType.Bool => "flag", BlackboardType.Node => "target", BlackboardType.Vector => "point", BlackboardType.Text => "text", _ => "number" },
            graph.Blackboard.Select(entry => entry.Name));
        return graph with { Blackboard = [.. graph.Blackboard, new(free, type)] };
    }

    public static LogicGraph ChangeValue(LogicGraph graph, string name, Func<BlackboardEntry, BlackboardEntry> change) =>
        graph with { Blackboard = [.. graph.Blackboard.Select(entry => entry.Name == name ? change(entry) : entry)] };

    /// <summary>Renames a blackboard value, also in the tasks and conditions whose fields name it.</summary>
    /// <exception cref="ArgumentException">The name is taken or empty.</exception>
    public static LogicGraph RenameValue(LogicGraph graph, string name, string next, IReadOnlyList<LogicType> types)
    {
        if (next == name) return graph;
        if (string.IsNullOrWhiteSpace(next)) throw new ArgumentException("A blackboard value needs a name.");
        if (graph.Blackboard.Any(entry => entry.Name == next)) throw new ArgumentException($"There is a value '{next}' already.");
        return Map(ChangeValue(graph, name, entry => entry with { Name = next }), part =>
        {
            if (part.Fields is not { } fields || LogicProblems.Find(types, part.Type) is not { } type) return part;
            var changed = fields.DeepClone().AsObject();
            foreach (var field in type.Fields)
                if (field.BlackboardKey is not null && changed[field.Name] is JsonValue value && value.TryGetValue<string>(out var key) && key == name) changed[field.Name] = next;
            return part with { Fields = changed };
        });
    }

    /// <summary>Changes every task and condition.</summary>
    private static LogicGraph Map(LogicGraph graph, Func<GraphPart, GraphPart> change)
    {
        if (graph is BehaviourTreeGraph tree)
            return tree with { Nodes = [.. tree.Nodes.Select(node => node with { Task = node.Task is { } task ? change(task) : null, Conditions = [.. node.Conditions.Select(change)] })] };
        var machine = (StateMachineGraph)graph;
        return machine with
        {
            Machine = Map(machine.Machine, "", (_, item) => item with
            {
                States = [.. item.States.Select(state => state with { Enter = [.. state.Enter.Select(change)], Update = [.. state.Update.Select(change)], Exit = [.. state.Exit.Select(change)] })],
                Transitions = [.. item.Transitions.Select(transition => transition with { Conditions = [.. transition.Conditions.Select(change)] })],
            }),
        };
    }

    /// <summary>Sets a field of a task or a condition. The default of its class, or null, is not kept in the file.</summary>
    public static GraphPart SetField(GraphPart part, ScriptField field, JsonNode? value)
    {
        var fields = part.Fields?.DeepClone().AsObject() ?? [];
        if (value is not null) value = field.Parse(value, entered: true);
        if (value is null || field.Default is { } initial && JsonNode.DeepEquals(initial, value)) fields.Remove(field.Name);
        else fields[field.Name] = value;
        return part with { Fields = fields.Count == 0 ? null : fields };
    }

    private static string Free(string name, IEnumerable<string> taken)
    {
        var used = taken.ToHashSet(StringComparer.Ordinal);
        if (!used.Contains(name)) return name;
        for (var number = 2; ; number++)
            if (!used.Contains($"{name} {number}")) return $"{name} {number}";
    }
}

/// <summary>The open file of the Logic graph window, with its undo steps. An edit is written once the pointer and the keyboard let go.</summary>
internal sealed class LogicDocument(ProjectAssets assets, string key)
{
    private const int UndoSteps = 100;
    private readonly List<LogicGraph> _undo = [], _redo = [];
    private readonly OpenFile _file = new(assets.TextureFile(key));

    public string Key => key;
    /// <summary>Why the file as it is now cannot be read, or null. Until it can, the graph stays as it is and is not written.</summary>
    public string? Error => _file.Error;
    public LogicGraph Graph { get; private set; } = Read(assets, key);
    public bool Unsaved { get; private set; }
    /// <summary>Whether something else wrote the file, which <see cref="Sync"/> then takes over.</summary>
    public bool Changed => _file.Changed;
    /// <summary>Whether the last <see cref="Sync"/> put the version of another program over an edit, which is a step to undo now.</summary>
    public bool Overtaken { get; private set; }
    public bool CanUndo => Error is null && _undo.Count > 0;
    public bool CanRedo => Error is null && _redo.Count > 0;

    private static LogicGraph Read(ProjectAssets assets, string key) =>
        assets.ReadGraph(key) is var graph && LogicGraphEditing.Unplaced(graph) ? LogicGraphEditing.Arrange(graph) : graph;

    /// <summary>Changes the graph. All changes until the next <see cref="Save"/> undo together.</summary>
    /// <exception cref="ArgumentException">The result would not be in order; nothing changed.</exception>
    /// <exception cref="InvalidOperationException">The file cannot be read, so a change would overwrite what is in it.</exception>
    public void Change(Func<LogicGraph, LogicGraph> change)
    {
        if (Error is not null) throw new InvalidOperationException($"{key} cannot be read. {Error}");
        var next = change(Graph);
        if (ReferenceEquals(next, Graph)) return;
        next.Validate();
        if (!Unsaved) Keep();
        (Graph, Unsaved) = (next, true);
    }

    public void Undo(bool redo)
    {
        var (from, to) = redo ? (_redo, _undo) : (_undo, _redo);
        if (from.Count == 0 || Error is not null) return;
        to.Add(Graph);
        (Graph, Unsaved) = (from[^1], true);
        from.RemoveAt(from.Count - 1);
    }

    public void Save()
    {
        if (!Unsaved) return;
        if (Changed) throw OpenFile.Conflict(key);
        assets.WriteGraph(key, Graph, overwrite: true);
        Unsaved = false;
        _file.Written();
    }

    /// <summary>Takes over what something else wrote to the file. False when it is gone.</summary>
    public bool Sync()
    {
        Overtaken = false;
        if (!File.Exists(assets.TextureFile(key))) return false;
        if (Unsaved && !Changed) return true;
        var graph = _file.Read(Graph, () => Read(assets, key))!;
        if (ReferenceEquals(graph, Graph)) return true;
        (Overtaken, Unsaved) = (Unsaved, false);
        Keep();
        Graph = graph;
        return true;
    }

    private void Keep()
    {
        _undo.Add(Graph);
        if (_undo.Count > UndoSteps) _undo.RemoveAt(0);
        _redo.Clear();
    }
}
