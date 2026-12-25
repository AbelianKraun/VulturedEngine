using Vultured.Logic;

namespace Vultured.Player;

/// <summary>State machines and behaviour trees.</summary>
internal sealed partial class ProjectAssets
{
    public static bool IsGraph(string key) => LogicGraph.IsGraph(key);

    public string[] ListGraphs() => Directory.Exists(directory) ? ListFiles().Where(IsGraph).ToArray() : [];

    /// <exception cref="InvalidDataException">The file is not in order.</exception>
    public LogicGraph ReadGraph(string key)
    {
        RequireGraph(key);
        return LogicGraph.Parse(key, ReadText(key));
    }

    public void WriteGraph(string key, LogicGraph graph, bool overwrite)
    {
        RequireGraph(key);
        if (graph is BehaviourTreeGraph != key.EndsWith(BehaviourTreeGraph.Extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"A {(graph is BehaviourTreeGraph ? "behaviour tree" : "state machine")} does not go into '{key}'.");
        graph.Validate();
        var path = TextureFile(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Workspace.Write(path, graph.ToJson() + "\n", overwrite);
        _ = Metadata(key);
    }

    private static void RequireGraph(string key)
    {
        if (!IsGraph(key)) throw new ArgumentException($"Expected an Assets path ending in {StateMachineGraph.Extension} or {BehaviourTreeGraph.Extension}.");
    }
}
