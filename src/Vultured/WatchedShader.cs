namespace Vultured;

/// <summary>File watcher callbacks only mark the source dirty. Compilation and publication happen on the render thread.</summary>
internal sealed class WatchedShader<T> : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly Func<string, T> _compile;
    private readonly Action<T> _retire;
    private string _attemptedSource;
    private string? _compilationError;
    private DateTime _lastWrite;
    private int _dirty;

    public string Path { get; }
    public T Current { get; private set; }
    public int Version { get; private set; } = 1;
    public string? Error { get; private set; }

    public WatchedShader(string path, Func<string, T> compile, Action<T> retire)
    {
        Path = System.IO.Path.GetFullPath(path);
        _compile = compile;
        _retire = retire;
        _watcher = new FileSystemWatcher(System.IO.Path.GetDirectoryName(Path)!, System.IO.Path.GetFileName(Path))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
        };
        _watcher.Changed += (_, _) => MarkDirty();
        _watcher.Created += (_, _) => MarkDirty();
        _watcher.Deleted += (_, _) => MarkDirty();
        _watcher.Renamed += (_, _) => MarkDirty();
        _watcher.Error += (_, _) => MarkDirty();
        try
        {
            _watcher.EnableRaisingEvents = true;
            _lastWrite = File.GetLastWriteTimeUtc(Path);
            _attemptedSource = File.ReadAllText(Path);
            Current = _compile(_attemptedSource);
        }
        catch
        {
            _watcher.Dispose();
            throw;
        }
    }

    private void MarkDirty() => Interlocked.Exchange(ref _dirty, 1);

    public void Poll()
    {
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
                _compilationError = $"Custom shader '{Path}': {ex.Message}";
                ReportError(_compilationError);
                return;
            }
            var previous = Current;
            Current = replacement;
            Version++;
            Error = _compilationError = null;
            _retire(previous);
            Log.Write(LogLevel.Info, $"Reloaded custom shader '{Path}' (version {Version}).", new(LogTopic.Shader, File: Path, Resolved: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReportError($"Custom shader '{Path}': {ex.Message}");
        }
    }

    private void ReportError(string message)
    {
        if (message != Error) Log.Write(LogLevel.Warning, message, new(LogTopic.Shader, File: Path));
        Error = message;
    }

    public void Dispose()
    {
        _watcher.Dispose();
        _retire(Current);
    }
}
