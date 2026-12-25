using System.Diagnostics.CodeAnalysis;
using Vultured.Logic;

namespace Vultured;

public sealed partial class AppServices
{
    private SceneLogic? _logic;
    private SceneLogic Graphs => _logic ??= new(this, _scene, _scripts);

    /// <summary>The state machine that runs on <paramref name="node"/>, or null when it has no State machine component.</summary>
    public LogicRunner? GetStateMachine(Node node) => Graphs.Get(node, tree: false);

    /// <summary>The behaviour tree that runs on <paramref name="node"/>, or null when it has no Behaviour tree component.</summary>
    public LogicRunner? GetBehaviourTree(Node node) => Graphs.Get(node, tree: true);

    /// <summary>Every graph of the scene, for the live view of the editor.</summary>
    internal IEnumerable<LogicRunner> RunningGraphs => _logic?.Runners ?? [];

    /// <summary>
    /// Makes a graph that a script built available to the State machine and Behaviour tree components of this scene under a name,
    /// as if it were a file. Graphs that run already keep the one they began with.
    /// </summary>
    /// <exception cref="ArgumentException">The graph is not in order; see <see cref="LogicGraph.Validate"/>.</exception>
    public void RegisterGraph(string name, LogicGraph graph)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(graph);
        graph.Validate();
        Graphs.Register(name, graph);
    }

    /// <summary>
    /// Lets the graphs of this scene use a task or a condition that is not among the scripts of a project, where those with
    /// <see cref="LogicNodeAttribute"/> are found by themselves.
    /// </summary>
    public void RegisterLogic<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] T>() where T : LogicPart, new() =>
        Graphs.Register(typeof(T).FullName!, static () => new T());

    /// <summary>One fixed step of the graphs. In a scene that has none it only looks through the nodes after one changed.</summary>
    internal void StepLogic(float seconds)
    {
        // A session that only runs scripts, as some tests make, has no scene.
        if (_scene is not null) Graphs.Step(seconds);
    }

    internal void EndLogic()
    {
        _logic?.Close();
        _logic = null;
    }

    internal void Dispatch(Node node, LogicEvent raised) => Graphs.Dispatch(node, raised);

    internal System.Text.Json.Nodes.JsonObject? WriteLogic(Node node)
    {
        var state = new System.Text.Json.Nodes.JsonObject();
        if (GetStateMachine(node) is { } machine) state["machine"] = machine.WriteState();
        if (GetBehaviourTree(node) is { } tree) state["tree"] = tree.WriteState();
        return state.Count == 0 ? null : state;
    }

    internal void ReadLogic(Node node, System.Text.Json.Nodes.JsonObject state)
    {
        Read(GetStateMachine(node), "machine");
        Read(GetBehaviourTree(node), "tree");

        void Read(LogicRunner? runner, string key)
        {
            if (runner is null || state[key] is not System.Text.Json.Nodes.JsonObject saved) return;
            runner.ReadState(saved);
        }
    }
}
