using System.Diagnostics;

namespace Vultured.Editor;

internal sealed class ScriptChangeWatcher : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly object _gate = new();
    private readonly long _delayTicks;
    private long _lastChange;
    private bool _pending;

    /// <summary>
    /// Watches <paramref name="directory"/> recursively. By default only C# files and folders count, so asset imports
    /// under Assets/ do not trigger a script compile.
    /// </summary>
    internal ScriptChangeWatcher(string directory, TimeSpan? delay = null, Func<string, bool>? relevant = null)
    {
        relevant ??= IsSourceOrFolder;
        _delayTicks = (long)((delay ?? TimeSpan.FromMilliseconds(350)).TotalSeconds * Stopwatch.Frequency);
        _watcher = new FileSystemWatcher(directory)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
        };
        _watcher.Changed += (_, e) => { if (Relevant(e.FullPath) && !Directory.Exists(e.FullPath)) MarkChanged(); };
        // Name changes include folders moved in or out, and atomic replacement of source files.
        _watcher.Created += (_, e) => { if (Relevant(e.FullPath)) MarkChanged(); };
        _watcher.Deleted += (_, e) => { if (Relevant(e.FullPath)) MarkChanged(); };
        _watcher.Renamed += (_, e) => { if (Relevant(e.FullPath) || Relevant(e.OldFullPath)) MarkChanged(); };
        _watcher.Error += (_, _) => MarkChanged();
        _watcher.EnableRaisingEvents = true;

        bool Relevant(string path) => !path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && relevant(path);
    }

    private static bool IsSourceOrFolder(string path) =>
        Path.GetExtension(path).Equals(".cs", StringComparison.OrdinalIgnoreCase) || Directory.Exists(path) || !Path.HasExtension(path);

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

    public void Dispose()
    {
        _watcher.Dispose();
    }
}
