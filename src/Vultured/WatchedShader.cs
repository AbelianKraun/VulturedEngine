namespace Vultured;

/// <summary>
/// A shader's text and what it compiled to. The text comes from a file, watched for changes, or from a package or a
/// surface graph, which do not change. File watcher callbacks only mark the source dirty; compilation and publication
/// happen on the render thread. Materials with the same shader asset share one: see <see cref="Share"/>.
/// </summary>
internal sealed class WatchedShader<T> : IDisposable
{
    private readonly FileSystemWatcher? _watcher;
    private readonly Func<string, T> _compile;
    private readonly Action<T> _retire;
    private readonly Func<string, T>? _fallback;
    private string? _attemptedSource;
    private string? _compilationError;
    private DateTime _lastWrite;
    private int _dirty;
    private int _users = 1;

    public string Path { get; }
    public T Current { get; private set; }
    public int Version { get; private set; } = 1;
    public string? Error { get; private set; }
    /// <summary>Runs when the last user disposes it.</summary>
    public Action? Released { get; init; }

    /// <param name="fallback">
    /// What draws instead of a source that does not compile. Without one the first error is thrown, and a later one keeps the last good version.
    /// </param>
    /// <param name="read">Reads text that is not a file at <paramref name="path"/>, once; null watches the file.</param>
    public WatchedShader(string path, Func<string, T> compile, Action<T> retire, Func<string, T>? fallback = null, Func<string>? read = null)
    {
        Path = read is null ? System.IO.Path.GetFullPath(path) : path;
        _compile = compile;
        _retire = retire;
        _fallback = fallback;
        _watcher = read is null ? Watch() : null;
        try
        {
            if (_watcher is not null) _lastWrite = File.GetLastWriteTimeUtc(Path);
            _attemptedSource = read is null ? File.ReadAllText(Path) : read();
            Current = _compile(_attemptedSource);
        }
        catch (Exception error) when (_fallback is not null
            && error is (VulkanException or IOException or UnauthorizedAccessException or InvalidDataException))
        {
            Fail(error);
            Current = _fallback!(_attemptedSource ?? "");
        }
        catch
        {
            _watcher?.Dispose();
            throw;
        }
    }

    private FileSystemWatcher? Watch()
    {
        var folder = System.IO.Path.GetDirectoryName(Path)!;
        if (_fallback is not null && !Directory.Exists(folder)) return null;
        var watcher = new FileSystemWatcher(folder, System.IO.Path.GetFileName(Path))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
        };
        watcher.Changed += (_, _) => MarkDirty();
        watcher.Created += (_, _) => MarkDirty();
        watcher.Deleted += (_, _) => MarkDirty();
        watcher.Renamed += (_, _) => MarkDirty();
        watcher.Error += (_, _) => MarkDirty();
        try { watcher.EnableRaisingEvents = true; }
        catch
        {
            watcher.Dispose();
            throw;
        }
        return watcher;
    }

    private void MarkDirty() => Interlocked.Exchange(ref _dirty, 1);

    public void Poll()
    {
        if (_watcher is null) return;
        var dirty = Interlocked.Exchange(ref _dirty, 0) != 0;
        try
        {
            var lastWrite = File.GetLastWriteTimeUtc(Path);
            if (!dirty && lastWrite == _lastWrite && Error == _compilationError) return;
            var source = File.ReadAllText(Path);
            _lastWrite = lastWrite;
            if (source == _attemptedSource)
            {
                Error = _compilationError;
                return;
            }
            _attemptedSource = source;
            T replacement;
            try { replacement = _compile(source); }
            catch (VulkanException ex)
            {
                Fail(ex);
                if (_fallback is not null) Publish(_fallback(source));
                return;
            }
            Error = _compilationError = null;
            Publish(replacement);
            Log.Write(LogLevel.Info, $"Reloaded custom shader '{Path}' (version {Version}).", new(LogTopic.Shader, File: Path, Resolved: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReportError($"Custom shader '{Path}': {ex.Message}");
        }
    }

    private void Publish(T replacement)
    {
        var previous = Current;
        Current = replacement;
        Version++;
        _retire(previous);
    }

    private void Fail(Exception error)
    {
        var message = $"Custom shader '{Path}': {error.Message}";
        ReportError(message);
        _compilationError = message;
    }

    private void ReportError(string message)
    {
        if (message != Error) Log.Write(_fallback is null ? LogLevel.Warning : LogLevel.Error, message, new(LogTopic.Shader, File: Path));
        Error = message;
    }

    /// <summary>One more user, who disposes it too.</summary>
    public WatchedShader<T> Share()
    {
        _users++;
        return this;
    }

    public void Dispose()
    {
        if (--_users > 0) return;
        _watcher?.Dispose();
        Released?.Invoke();
        _retire(Current);
    }
}
