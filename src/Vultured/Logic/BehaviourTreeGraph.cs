using System.Numerics;
using System.Text.Json;

namespace Vultured.Logic;

public enum TreeNodeKind
{
    /// <summary>Runs its children in order until one fails.</summary>
    Sequence,
    /// <summary>Tries its children in order until one succeeds.</summary>
    Selector,
    /// <summary>Runs its children together; see <see cref="TreeNode.Parallel"/>.</summary>
    Parallel,
    /// <summary>Turns the success of its child into a failure, and the other way round.</summary>
    Inverter,
    /// <summary>Succeeds when its child ends, whatever came of it.</summary>
    Succeed,
    /// <summary>Runs its child again each time it ends, one run a step at most; see <see cref="TreeNode.Count"/> and <see cref="TreeNode.Until"/>.</summary>
    Repeat,
    /// <summary>Fails for <see cref="TreeNode.Seconds"/> after its child ended or was broken off.</summary>
    Cooldown,
    /// <summary>Breaks its child off after <see cref="TreeNode.Seconds"/>, and fails.</summary>
    TimeLimit,
    /// <summary>Lets its child run only while <see cref="TreeNode.Conditions"/> hold; see <see cref="TreeNode.Abort"/>.</summary>
    Guard,
    /// <summary>Does something: <see cref="TreeNode.Task"/>.</summary>
    Task,
}

/// <summary>What a guard breaks off when its conditions change.</summary>
public enum TreeAbort
{
    /// <summary>The conditions count only when the child begins.</summary>
    None,
    /// <summary>Its own child, once the conditions no longer hold.</summary>
    Self,
    /// <summary>The later children of the selector it is in, once the conditions begin to hold.</summary>
    LowerPriority,
    Both,
}

/// <summary>What decides a <see cref="TreeNodeKind.Parallel"/> node, which breaks off the children that still run.</summary>
public enum TreeParallel
{
    /// <summary>Succeeds with the last child and fails with the first that fails.</summary>
    All,
    /// <summary>Succeeds with the first child that does and fails when all have failed.</summary>
    Any,
}

/// <summary>What ends a <see cref="TreeNodeKind.Repeat"/> node before its count does.</summary>
public enum TreeUntil
{
    Never,
    Success,
    Failure,
}

/// <summary>A node of a <see cref="BehaviourTreeGraph"/>.</summary>
public sealed record TreeNode(int Id, TreeNodeKind Kind)
{
    /// <summary>What the editor and <see cref="LogicRunner.IsIn"/> call it. Null for the name of its kind or task.</summary>
    public string? Name { get; init; }
    /// <summary>The nodes below, in the order they run.</summary>
    public int[] Children { get; init; } = [];
    public GraphPart? Task { get; init; }
    /// <summary>What a guard asks. All must hold.</summary>
    public GraphPart[] Conditions { get; init; } = [];
    public TreeAbort Abort { get; init; }
    public TreeParallel Parallel { get; init; }
    /// <summary>Runs of a repeat node; 0 for no end.</summary>
    public int Count { get; init; }
    public TreeUntil Until { get; init; }
    /// <summary>Seconds of a cooldown or a time limit.</summary>
    public float Seconds { get; init; }
    /// <summary>Where the editor draws it.</summary>
    public Vector2 Position { get; init; }

    internal static bool IsDecorator(TreeNodeKind kind) => kind is not (TreeNodeKind.Sequence or TreeNodeKind.Selector or TreeNodeKind.Parallel or TreeNodeKind.Task);

    internal string Label => Name is { Length: > 0 } name ? name : Task?.ShortType ?? Kind.ToString();
}

/// <summary>
/// The rules of a behaviour tree, kept in a <c>.behaviourtree</c> file under Assets. A <see cref="BehaviourTreeSettings"/> component
/// runs it on a node, and scripts build one with <c>App.RegisterGraph</c>.
/// </summary>
public sealed record BehaviourTreeGraph : LogicGraph
{
    public const string Extension = ".behaviourtree";

    /// <summary>The <see cref="TreeNode.Id"/> of the node at the top; 0 for a tree that has none yet.</summary>
    public int Root { get; init; }
    /// <summary>All nodes in any order. Ones the root does not reach are kept for the editor and never run.</summary>
    public TreeNode[] Nodes { get; init; } = [];

    public TreeNode? Find(int id) => Array.Find(Nodes, node => node.Id == id);

    /// <exception cref="InvalidDataException">The text is not a behaviour tree.</exception>
    public static BehaviourTreeGraph Parse(string json) => Parse(json, LogicJson.Default.BehaviourTreeGraph, "behaviour tree");

    public override string ToJson() => JsonSerializer.Serialize(this, LogicJson.Default.BehaviourTreeGraph);

    internal override IEnumerable<GraphPart> Parts => Nodes.SelectMany(node => node.Task is { } task ? node.Conditions.Append(task) : node.Conditions);

    /// <inheritdoc/>
    public override void Validate()
    {
        ValidateBlackboard();
        var known = new Dictionary<int, TreeNode>();
        foreach (var node in Nodes)
            if (node.Id <= 0 || !known.TryAdd(node.Id, node)) throw new ArgumentException($"Each node needs an ID of its own from 1; {node.Id} is not.");
        if (Root != 0 && !known.ContainsKey(Root)) throw new ArgumentException($"The root {Root} is not one of the nodes.");
        var parents = new Dictionary<int, int>();
        foreach (var node in Nodes)
        {
            if (node.Kind == TreeNodeKind.Task && node.Children.Length > 0) throw new ArgumentException($"The task '{node.Label}' cannot have nodes below it.");
            if (node.Kind != TreeNodeKind.Task && node.Task is not null) throw new ArgumentException($"Only a Task node holds a task; '{node.Label}' is a {node.Kind}.");
            if (node.Kind != TreeNodeKind.Guard && node.Conditions.Length > 0) throw new ArgumentException($"Only a Guard node holds conditions; '{node.Label}' is a {node.Kind}.");
            if (TreeNode.IsDecorator(node.Kind) && node.Children.Length > 1) throw new ArgumentException($"'{node.Label}' is a {node.Kind}, which holds one node.");
            if (!float.IsFinite(node.Seconds) || node.Seconds < 0) throw new ArgumentException($"'{node.Label}' needs a number of seconds from 0.");
            if (node.Count < 0) throw new ArgumentException($"'{node.Label}' cannot run {node.Count} times.");
            foreach (var child in node.Children)
            {
                if (!known.ContainsKey(child)) throw new ArgumentException($"'{node.Label}' holds the node {child}, which does not exist.");
                if (child == Root || !parents.TryAdd(child, node.Id)) throw new ArgumentException($"The node '{known[child].Label}' has more than one place in the tree.");
            }
        }
        // Each node has one parent, so a circle is a chain of parents that comes back.
        foreach (var node in Nodes)
        {
            var steps = 0;
            for (var id = node.Id; parents.TryGetValue(id, out var parent); id = parent)
                if (++steps > Nodes.Length) throw new ArgumentException($"The node '{node.Label}' is below itself.");
        }
        ValidateParts();
    }
}
