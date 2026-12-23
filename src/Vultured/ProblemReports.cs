using System.Runtime.CompilerServices;

namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>
    /// Where scripts report what is wrong with the scene, for the editor's Problems panel and the log. The scenes of a game share it.
    /// </summary>
    public ProblemReports Problems { get; internal init; } = new();
}

/// <summary>A problem a script reported with <see cref="ProblemReports.Report"/>. It stays listed until it is cleared.</summary>
public sealed class ReportedProblem
{
    private readonly ProblemReports _owner;
    private string _message;
    private LogLevel _level;

    internal ReportedProblem(ProblemReports owner, string message, Node? node, LogLevel level, string file, int line)
    {
        _owner = owner;
        _message = message;
        _level = level;
        Node = node;
        File = file;
        Line = line;
    }

    /// <summary>What is wrong. A new text shows in the editor without another log line.</summary>
    public string Message
    {
        get => _message;
        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            if (_message == value) return;
            _message = value;
            _owner.MarkChanged();
        }
    }

    public LogLevel Level
    {
        get => _level;
        set
        {
            if (_level == value) return;
            _level = value;
            _owner.MarkChanged();
        }
    }

    /// <summary>The node the problem is about, which the editor selects.</summary>
    public Node? Node { get; }

    /// <summary>How many times it was reported.</summary>
    public int Count { get; internal set; } = 1;

    /// <summary>False once the problem is cleared.</summary>
    public bool Active { get; internal set; } = true;

    /// <summary>Tells the reports of a game apart, from 1, whatever their messages become.</summary>
    internal int Id { get; init; }
    internal string? Scene { get; init; }
    internal string File { get; }
    internal int Line { get; }

    /// <summary>Takes the problem off the list, because its cause is gone. Harmless when it is off already.</summary>
    public void Clear() => _owner.Clear(this);
}

/// <summary>
/// The problems a game's scripts found, such as a door without a key: <c>App.Problems.Report("The door has no key.", Node)</c>.
/// During Play in the editor they appear in the Problems panel, where a click selects the node. Everywhere, the player and
/// the browser included, a problem is also logged the first time.
/// </summary>
public sealed class ProblemReports
{
    /// <summary>The most problems listed at once; a new one then replaces the oldest.</summary>
    public const int Capacity = 256;

    private readonly Lock _lock = new();
    private readonly List<ReportedProblem> _problems = [];
    private int _version;
    private int _lastId;

    /// <summary>The problems listed now, oldest first.</summary>
    public IReadOnlyList<ReportedProblem> All { get { lock (_lock) return [.. _problems]; } }

    /// <summary>Changes with every report, edit and clear.</summary>
    internal int Version => Volatile.Read(ref _version);

    /// <summary>Names the running scene a node belongs to, for hosts that know.</summary>
    internal Func<Node, string?>? SceneOf { get; set; }

    /// <summary>
    /// Lists a problem and logs it. While the same message about the same node is listed, it only counts up, so calling
    /// this every frame is fine. Without <paramref name="node"/> the problem is about the node of the running behaviour.
    /// </summary>
    /// <param name="file">Filled in by the compiler, like <paramref name="line"/>: the editor opens the call.</param>
    public ReportedProblem Report(string message, Node? node = null, LogLevel level = LogLevel.Warning,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        node ??= (SynchronizationContext.Current as ScriptContext)?.Node;
        ReportedProblem problem;
        lock (_lock)
        {
            MarkChanged();
            if (_problems.Find(item => item.Message == message && item.Node == node) is { } listed)
            {
                listed.Count++;
                listed.Level = level;
                return listed;
            }
            if (_problems.Count == Capacity)
            {
                _problems[0].Active = false;
                _problems.RemoveAt(0);
            }
            problem = new(this, message, node, level, file, line) { Id = ++_lastId, Scene = node is null ? null : SceneOf?.Invoke(node) };
            _problems.Add(problem);
        }
        Log.Write(level, node is null ? message : $"Node '{node.Name}': {message}");
        return problem;
    }

    /// <summary>Clears every problem.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            foreach (var problem in _problems) problem.Active = false;
            _problems.Clear();
            MarkChanged();
        }
    }

    internal void Clear(ReportedProblem problem)
    {
        lock (_lock)
        {
            if (!_problems.Remove(problem)) return;
            problem.Active = false;
            MarkChanged();
        }
    }

    internal void MarkChanged() => Interlocked.Increment(ref _version);
}
