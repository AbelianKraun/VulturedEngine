using System.Diagnostics;

namespace Vultured.Editor;

internal sealed class ScriptChangeWatcher : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly object _gate = new();
    private readonly long _delayTicks;
    private long _lastChange;
    private bool _pending;

    internal ScriptChangeWatcher(string scripts, TimeSpan? delay = null, Func<string, bool>? relevant = null)
    {
        relevant ??= IsSource;
        _delayTicks = (long)((delay ?? TimeSpan.FromMilliseconds(350)).TotalSeconds * Stopwatch.Frequency);
        _watcher = new FileSystemWatcher(scripts)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
        };
        _watcher.Changed += (_, e) => { if (relevant(e.FullPath)) MarkChanged(); };
        // Name changes include folders moved in or out, and atomic replacement of source files.
        _watcher.Created += (_, e) => { if (!e.FullPath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) MarkChanged(); };
        _watcher.Deleted += (_, e) => { if (!e.FullPath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) MarkChanged(); };
        _watcher.Renamed += (_, e) => { if (!e.FullPath.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) MarkChanged(); };
        _watcher.Error += (_, _) => MarkChanged();
        _watcher.EnableRaisingEvents = true;
    }

    private static bool IsSource(string path) =>
        Path.GetExtension(path).Equals(".cs", StringComparison.OrdinalIgnoreCase);

    internal void MarkChanged()
    {
        lock (_gate)
        {
            _lastChange = Stopwatch.GetTimestamp();
            _pending = true;
        }
    }

    internal bool TakeReady()
    {
        lock (_gate)
        {
            if (!_pending || Stopwatch.GetTimestamp() - _lastChange < _delayTicks) return false;
            _pending = false;
            return true;
        }
    }

    public void Dispose() => _watcher.Dispose();
}
