using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Vultured.Editor;

/// <summary>The groups of the Problems panel, in its order.</summary>
internal enum ProblemSource { Scripts, Play, Reported, References, Scenes, Assets, Shaders, Renderer }

/// <summary>What found a problem, and so what replaces it: the next compile, import, check of the project or Play.</summary>
internal enum ProblemOrigin { Compile, Import, Scan, Play, Report, Renderer }

/// <summary>A line of a stack trace whose source file is known.</summary>
internal sealed record ProblemFrame(string Method, string File, int Line);

/// <summary>Something wrong in the project, with the place to fix it.</summary>
internal sealed partial record Problem(ProblemOrigin Origin, ProblemSource Source, LogLevel Level, string Message)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Code { get; init; }
    /// <summary>Relative to the project with '/' separators, or absolute outside it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? File { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Line { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Column { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Scene { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? NodeId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Node { get; init; }
    /// <summary>Relative to Assets/.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Asset { get; init; }
    /// <summary>Whether Play cannot start: with <see cref="Scene"/> set, whether that scene cannot.</summary>
    public bool BlocksPlay { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProblemFrame[]? Frames { get; init; }
    /// <summary>The report of a script it stands for, whose message can change, or 0.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Report { get; init; }
    public int Count { get; init; } = 1;
    public DateTime Time { get; init; } = DateTime.UtcNow;

    /// <summary>The place and the first line of the message, for the status bar.</summary>
    public string Brief()
    {
        var place = string.Join(" on ", new[] { File is null ? null : Line > 0 ? $"{File}:{Line}" : File, Node }.OfType<string>());
        var text = Message.Split('\n', 2)[0].TrimEnd('\r');
        return place.Length > 0 ? $"{place}: {text}" : text;
    }

    /// <summary>Problems with one identity are one entry. Handles in validation messages change from frame to frame.</summary>
    internal object Identity => Report != 0 ? (Origin, Report)
        : (Origin, Source, Level, Code, File, (Line, Column, Scene, NodeId, Node, Asset), Handle().Replace(Message, "0x"));

    /// <summary>Where the problem is, for a list.</summary>
    internal string Place => File is not null ? Line > 0 ? $"{File}:{Line}" : File
        : string.Join(" / ", new[] { Asset ?? Scene, Node }.OfType<string>());

    [GeneratedRegex("0x[0-9a-fA-F]+")]
    private static partial Regex Handle();
}

/// <param name="Blocking">The errors that stop Play from starting.</param>
internal readonly record struct ProblemCounts(int Errors, int Warnings, int Blocking);

/// <summary>The problems of a project, one entry for each. Safe from any thread: compiles and validation messages come from others.</summary>
internal sealed class ProblemList
{
    /// <summary>The oldest entries make room beyond this many.</summary>
    internal const int Capacity = 1000;

    private readonly Lock _lock = new();
    private readonly OrderedDictionary<object, Problem> _items = [];
    private long _version;

    /// <summary>Changes whenever the entries do.</summary>
    public long Version { get { lock (_lock) return _version; } }

    /// <summary>The problems by source, errors first, then by file and line.</summary>
    public Problem[] Items()
    {
        lock (_lock)
            return [.. _items.Values.OrderBy(problem => problem.Source).ThenByDescending(problem => problem.Level)
                .ThenBy(problem => problem.File, StringComparer.Ordinal).ThenBy(problem => problem.Line)];
    }

    /// <summary>Adds a problem, or counts it on the entry it repeats.</summary>
    public void Add(Problem problem)
    {
        lock (_lock)
        {
            Put(problem);
            _version++;
        }
    }

    /// <summary>Makes <paramref name="problems"/> all that <paramref name="origin"/> found, so what is fixed goes away.</summary>
    public void Replace(ProblemOrigin origin, IEnumerable<Problem> problems)
    {
        lock (_lock)
        {
            var before = _items.Values.Where(problem => problem.Origin == origin).ToDictionary(problem => problem.Identity);
            foreach (var identity in before.Keys) _items.Remove(identity);
            foreach (var problem in problems)
                Put(before.TryGetValue(problem.Identity, out var known) ? problem with { Time = known.Time } : problem);
            _version++;
        }
    }

    /// <summary>Takes over the problems that another session or process saved.</summary>
    public void Load(IEnumerable<Problem> problems)
    {
        lock (_lock)
        {
            _items.Clear();
            foreach (var problem in problems) Put(problem);
            _version++;
        }
    }

    public int RemoveAll(Func<Problem, bool> match)
    {
        lock (_lock)
        {
            var gone = _items.Where(entry => match(entry.Value)).Select(entry => entry.Key).ToArray();
            foreach (var identity in gone) _items.Remove(identity);
            if (gone.Length > 0) _version++;
            return gone.Length;
        }
    }

    /// <summary>
    /// Takes the result of <see cref="ProjectScan.Run"/>. It replaces a Play that did not start for a reason outside the
    /// scripts as well, since the same causes are checked here.
    /// </summary>
    public void ReplaceScan(Problem[] problems)
    {
        Replace(ProblemOrigin.Scan, problems);
        RemoveAll(problem => problem is { Origin: ProblemOrigin.Play, BlocksPlay: true, File: null });
        // The check compiles the shader assets too, so what the renderer said about them is old.
        RemoveAll(problem => problem is { Origin: ProblemOrigin.Play, Source: ProblemSource.Shaders, File: { } file } && ShaderAsset.Is(file));
    }

    /// <summary>Drops what a run of the game found in files edited since: the next Play tells whether it is fixed.</summary>
    public void ForgetEdited(Workspace project) => RemoveAll(problem => problem.Origin is ProblemOrigin.Play or ProblemOrigin.Report
        && problem.File is { } file && File.GetLastWriteTimeUtc(Path.Combine(project.PathOnDisk, file)) > problem.Time);

    private void Put(Problem problem)
    {
        var identity = problem.Identity;
        if (_items.TryGetValue(identity, out var listed))
        {
            _items[identity] = problem with { Count = listed.Count + problem.Count };
            return;
        }
        if (_items.Count == Capacity) _items.RemoveAt(0);
        _items.Add(identity, problem);
    }

    /// <param name="scenes">The scenes Play would start, or null to count the blocked ones among all scenes.</param>
    public static ProblemCounts Count(IEnumerable<Problem> problems, IReadOnlySet<string>? scenes = null)
    {
        int errors = 0, warnings = 0, blocking = 0;
        foreach (var problem in problems)
        {
            if (problem.Level >= LogLevel.Error) errors++;
            else warnings++;
            if (problem.BlocksPlay && (problem.Scene is null || scenes?.Contains(problem.Scene) != false)) blocking++;
        }
        return new(errors, warnings, blocking);
    }
}

/// <summary>
/// The problems the last editor or player session of a project left in Library/problems.json, where the command line reads
/// them while the editor runs or after it closed.
/// </summary>
internal sealed class ProblemFile(Workspace project)
{
    public string Path { get; } = System.IO.Path.Combine(project.PathOnDisk, "Library", "problems.json");

    /// <summary>When the file was last written, to notice another process writing it.</summary>
    public DateTime Stamp => File.GetLastWriteTimeUtc(Path);

    /// <summary>The saved problems; none when the file is missing or damaged, since a session writes it again.</summary>
    public Problem[] Read()
    {
        try { return JsonSerializer.Deserialize<Problem[]>(Workspace.Read(Path), Workspace.Json) ?? []; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    /// <summary>Replaces what <paramref name="origins"/> found and keeps the rest, which another process may have written since.</summary>
    public void Update(IEnumerable<Problem> problems, params ReadOnlySpan<ProblemOrigin> origins)
    {
        var list = new ProblemList();
        list.Load(Read());
        foreach (var origin in origins) list.Replace(origin, problems.Where(problem => problem.Origin == origin));
        Write(list.Items());
    }

    public void Write(IEnumerable<Problem> problems)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        Workspace.Write(Path, JsonSerializer.Serialize(problems, Workspace.Json));
    }
}
