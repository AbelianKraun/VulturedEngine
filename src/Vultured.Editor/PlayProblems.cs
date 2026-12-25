using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Vultured.Editor;

/// <summary>
/// Turns what goes wrong while a game runs into problems: exceptions of its scripts, warnings about its nodes, shaders that
/// do not reload, validation messages, and what the scripts report through <c>App.Problems</c>. Serves the editor's Play
/// and the standalone player.
/// </summary>
internal sealed partial class PlayProblems : IDisposable
{
    private readonly Workspace _project;
    private readonly ProblemList _problems;
    private readonly ConditionalWeakTable<Exception, object> _seen = [];
    private int _reports;

    public PlayProblems(Workspace project, ProblemList problems)
    {
        _project = project;
        _problems = problems;
        Log.Traced += Trace;
    }

    /// <summary>The running game, or null while editing.</summary>
    public ScenePlayer? Player
    {
        get;
        set
        {
            field = value;
            _reports = 0;
        }
    }

    /// <summary>Forgets the previous run.</summary>
    public void Begin(ScenePlayer player)
    {
        _problems.RemoveAll(problem => problem.Origin is ProblemOrigin.Play or ProblemOrigin.Report);
        Player = player;
    }

    /// <summary>Lists what the scripts reported since the last call.</summary>
    public void Collect()
    {
        if (Player?.Problems is not { } reports || reports.Version == _reports) return;
        _reports = reports.Version;
        _problems.Replace(ProblemOrigin.Report, reports.All.Select(report => Describe(report, _project.PathOnDisk)));
    }

    internal static Problem Describe(ReportedProblem report, string root) => new(ProblemOrigin.Report, ProblemSource.Reported, report.Level, report.Message)
    {
        Report = report.Id,
        File = report.File.Length > 0 ? ScriptDiagnostics.Relative(root, report.File) : null,
        Line = report.Line,
        Scene = report.Scene,
        NodeId = report.Node?.Id,
        Node = report.Node?.Name,
        Count = report.Count,
    };

    /// <summary>Lists an exception, once however many places report it, and tells what and where it is.</summary>
    public Problem Fail(Exception error)
    {
        var problem = Describe(error, LogLevel.Error, ScriptContext.Blamed(error));
        if (_seen.TryAdd(error.GetBaseException(), this)) _problems.Add(problem);
        return problem;
    }

    private void Trace(LogLevel level, string message, LogContext context)
    {
        switch (context.Topic)
        {
            case LogTopic.Renderer:
                _problems.Add(new(ProblemOrigin.Renderer, ProblemSource.Renderer, level, message) { Code = Rule().Match(message) is { Success: true } rule ? rule.Value : null });
                break;
            case LogTopic.Shader:
                var file = ScriptDiagnostics.Relative(_project.PathOnDisk, context.File!);
                _problems.RemoveAll(problem => problem.Source == ProblemSource.Shaders && problem.File == file);
                if (context.Resolved) break;
                foreach (var problem in ShaderErrors(message, level, file)) _problems.Add(problem);
                break;
            case LogTopic.Game when Player is not null:
                if (context.Exception is null) _problems.Add(Locate(new(ProblemOrigin.Play, ProblemSource.Play, level, message), context.Node));
                else if (_seen.TryAdd(context.Exception.GetBaseException(), this))
                    _problems.Add(Describe(context.Exception, level, ScriptContext.Blamed(context.Exception) ?? context.Node));
                break;
        }
    }

    private Problem Describe(Exception error, LogLevel level, Node? node)
    {
        var cause = error.GetBaseException();
        var frames = Frames(cause.ToString(), _project.PathOnDisk);
        // A script's exception opens the script; one from a shader opens the shader.
        var shader = cause is VulkanException ? SourceLink.Find(cause.Message) : null;
        var script = frames.FirstOrDefault(frame => !Path.IsPathRooted(frame.File));
        return Locate(new(ProblemOrigin.Play, shader is null ? ProblemSource.Play : ProblemSource.Shaders, level,
            script is null ? cause.Message : $"{cause.GetType().Name}: {cause.Message}")
        {
            File = shader is { } link ? ScriptDiagnostics.Relative(_project.PathOnDisk, link.File) : script?.File,
            Line = shader?.Line ?? script?.Line ?? 0,
            Frames = frames.Length > 0 ? frames : null,
            BlocksPlay = Player is { Started: false },
        }, node);
    }

    private Problem Locate(Problem problem, Node? node) => node is null ? problem : problem with
    {
        Scene = Player?.SceneOf(node) ?? FindScene(_project, node.Id),
        NodeId = node.Id,
        Node = node.Name,
    };

    /// <summary>The saved scene that holds a node, for a scene that is unloaded by now; null for a node a script made.</summary>
    internal static string? FindScene(Workspace project, Guid node) => project.ListScenes().FirstOrDefault(name =>
        Workspace.Read(project.ScenePath(name)).Contains(node.ToString("D"), StringComparison.OrdinalIgnoreCase));

    /// <summary>The lines of a stack trace that name a source file, innermost first.</summary>
    internal static ProblemFrame[] Frames(string trace, string root) => [.. Frame().Matches(trace).Select(match => new ProblemFrame(
        match.Groups["method"].Value, ScriptDiagnostics.Relative(root, match.Groups["file"].Value), int.Parse(match.Groups["line"].Value)))];

    /// <summary>One problem for each error a shader compile listed.</summary>
    internal static IEnumerable<Problem> ShaderErrors(string message, LogLevel level, string file)
    {
        var errors = ShaderError().Matches(message);
        if (errors.Count == 0) return [new(ProblemOrigin.Play, ProblemSource.Shaders, level, message) { File = file }];
        return errors.Select(match => new Problem(ProblemOrigin.Play, ProblemSource.Shaders, level, match.Groups["message"].Value.TrimEnd())
        {
            File = file,
            Line = int.Parse(match.Groups["line"].Value),
        });
    }

    public void Dispose() => Log.Traced -= Trace;

    [GeneratedRegex(@"^\s*at (?<method>.+) in (?<file>.+):line (?<line>\d+)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Frame();

    [GeneratedRegex(@"\.\w+:(?<line>\d+): (?:error: )?(?<message>.+)$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ShaderError();

    [GeneratedRegex(@"VUID-[\w-]+")]
    private static partial Regex Rule();
}
