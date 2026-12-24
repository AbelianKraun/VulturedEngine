using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using Vultured;

/// <summary>
/// The scenes one process plays one after another (<c>--batch</c>), as tools/render-test.ps1 does. The file is a JSON
/// array with a <see cref="Entry"/> per run, which carries the command line the Sandbox would take for it alone. What
/// becomes of each run goes to its own log and to a line of the result file as soon as the run is over, so a process
/// that dies loses only the run it was in.
/// </summary>
internal sealed class SceneBatch : IDisposable
{
    /// <param name="Log">Takes what the run logs; warnings and errors go beside it, to <c>.err</c>.</param>
    /// <param name="LocalData">Folder for the run's saves and settings; null uses the user's.</param>
    internal sealed record Entry(string Name, string[] Args, string Log, string? LocalData = null);

    /// <param name="Status"><c>ok</c> or <c>crashed</c>.</param>
    /// <param name="Step">Where it crashed: <c>load</c>, <c>frame</c> or <c>unload</c>.</param>
    /// <param name="Before">The run before this one in the process.</param>
    /// <param name="LiveAllocations">GPU allocations left once the scene was unloaded.</param>
    internal sealed record Result(string Name, string Status, string? Step, string? Error, string? Before, long Frames,
        int ValidationErrors, double LoadSeconds, double FrameSeconds, double UnloadSeconds, long LiveAllocations);

    private const string LocalDataVariable = "VULTURED_LOCAL_APP_DATA";
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly (Entry Entry, SandboxOptions Options)[] _runs;
    private readonly string _results;
    private readonly string? _localData = Environment.GetEnvironmentVariable(LocalDataVariable);
    private readonly Action<LogLevel, string> _console = Log.Sink;
    private readonly Stopwatch _clock = new();
    private StreamWriter? _log, _errors;
    private int _index = -1;
    private string _step = "load";
    private bool _open;
    private double _loaded, _played;

    private SceneBatch((Entry, SandboxOptions)[] runs, string results)
    {
        (_runs, _results) = (runs, results);
        File.WriteAllText(results, "");
        Log.Sink = Write;
    }

    /// <summary>What the process starts with: the window and the device keep these options for every run.</summary>
    public SandboxOptions First => _runs[0].Options;

    public static SceneBatch? TryRead(string path, out string? error)
    {
        var entries = JsonSerializer.Deserialize<Entry[]>(File.ReadAllText(path), Json);
        error = entries is { Length: > 0 } ? null : $"{path} lists no runs.";
        var runs = new List<(Entry, SandboxOptions)>();
        foreach (var entry in entries ?? [])
        {
            if (!SandboxOptions.TryParse(entry.Args, out var options, out var problem)) error ??= $"{entry.Name}: {problem}";
            else if (options.Frames is null) error ??= $"{entry.Name}: a run of a batch needs --frames.";
            else if (options.Batch is not null || options.CycleScenes is not null) error ??= $"{entry.Name}: --batch and --cycle-scenes cannot be part of a batch.";
            else if (runs.Count > 0 && !options.SharesProcessWith(runs[0].Item2))
                error ??= $"{entry.Name}: its window or device options differ from those of {entries![0].Name}, which one process cannot change.";
            runs.Add((entry, options));
        }
        return error is null ? new([.. runs], path + ".results") : null;
    }

    /// <summary>Begins the next run, whose scene the caller then loads. Null after the last one.</summary>
    public SandboxOptions? Next()
    {
        if (_index + 1 == _runs.Length) return null;
        var (entry, options) = _runs[++_index];
        _log = new(entry.Log) { AutoFlush = true };
        _errors = new(entry.Log + ".err") { AutoFlush = true };
        Environment.SetEnvironmentVariable(LocalDataVariable, entry.LocalData ?? _localData);
        (_open, _step, _loaded, _played) = (true, "load", 0, 0);
        _console(LogLevel.Info, $"Batch {_index + 1}/{_runs.Length}: {entry.Name}");
        _clock.Restart();
        return options;
    }

    public void Loaded() => (_step, _loaded) = ("frame", _clock.Elapsed.TotalSeconds);
    public void Played() => (_step, _played) = ("unload", _clock.Elapsed.TotalSeconds);

    /// <summary>Writes down the run under way, if there is one. A run that crashed gives its <paramref name="error"/>.</summary>
    public void Finish(long frames, int validationErrors, long liveAllocations, Exception? error = null)
    {
        if (!_open) return;
        if (error is not null) Log.Error($"{_runs[_index].Entry.Name} crashed in its {_step} step: {error}");
        var (end, frame) = (_clock.Elapsed.TotalSeconds, _played > 0 ? _played : _clock.Elapsed.TotalSeconds);
        var result = new Result(_runs[_index].Entry.Name, error is null ? "ok" : "crashed", error is null ? null : _step, error?.Message,
            _index > 0 ? _runs[_index - 1].Entry.Name : null, frames, validationErrors,
            _loaded, _loaded > 0 ? frame - _loaded : 0, _played > 0 ? end - _played : 0, liveAllocations);
        File.AppendAllText(_results, JsonSerializer.Serialize(result, Json) + Environment.NewLine);
        Close();
    }

    private void Write(LogLevel level, string message)
    {
        var writer = level >= LogLevel.Warning ? _errors : _log;
        if (writer is null) _console(level, message);
        // The Vulkan messenger and asset loads log from their own threads.
        else lock (writer) writer.WriteLine($"[{level}] {message}");
    }

    private void Close()
    {
        _open = false;
        _log?.Dispose();
        _errors?.Dispose();
        (_log, _errors) = (null, null);
        Environment.SetEnvironmentVariable(LocalDataVariable, _localData);
    }

    public void Dispose()
    {
        Close();
        Log.Sink = _console;
    }
}
