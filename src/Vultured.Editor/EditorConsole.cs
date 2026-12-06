namespace Vultured.Editor;

internal readonly record struct ConsoleEntry(long Sequence, DateTime Time, LogLevel Level, string Message);

/// <summary>A console line: an entry, or with collapsing the first of <see cref="Count"/> identical entries.</summary>
internal readonly record struct ConsoleRow(ConsoleEntry Entry, int Count);

/// <summary>Messages per level toggle; debug messages count as info.</summary>
internal readonly record struct ConsoleCounts(int Info, int Warnings, int Errors);

internal sealed record ConsoleFilter(bool Info = true, bool Warnings = true, bool Errors = true, string Search = "", bool Collapse = false)
{
    public bool Shows(LogLevel level) => level switch
    {
        >= LogLevel.Error => Errors,
        LogLevel.Warning => Warnings,
        _ => Info,
    };
}

/// <summary>
/// The editor's log: a bounded ring buffer that keeps the newest <c>capacity</c> messages. Safe to write from any thread,
/// since scripts compile and export on background jobs.
/// </summary>
internal sealed class EditorConsole
{
    private readonly Lock _lock = new();
    private readonly ConsoleEntry[] _entries;
    private int _start;
    private int _count;
    private long _sequence;
    private long _version;
    private int _info, _warnings, _errors;

    public EditorConsole(int capacity = 1000)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _entries = new ConsoleEntry[capacity];
    }

    /// <summary>Changes whenever a message is added or the console is cleared.</summary>
    public long Version { get { lock (_lock) return _version; } }

    public ConsoleCounts Counts { get { lock (_lock) return new(_info, _warnings, _errors); } }

    public void Add(LogLevel level, string message)
    {
        lock (_lock)
        {
            var entry = new ConsoleEntry(_sequence++, DateTime.Now, level, message);
            if (_count < _entries.Length) _entries[(_start + _count++) % _entries.Length] = entry;
            else
            {
                Count(_entries[_start].Level, -1);
                _entries[_start] = entry;
                _start = (_start + 1) % _entries.Length;
            }
            Count(level, 1);
            _version++;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _start = _count = _info = _warnings = _errors = 0;
            _version++;
        }
    }

    /// <summary>The buffered messages, oldest first.</summary>
    public ConsoleEntry[] Entries()
    {
        lock (_lock)
        {
            var entries = new ConsoleEntry[_count];
            for (var index = 0; index < _count; index++) entries[index] = _entries[(_start + index) % _entries.Length];
            return entries;
        }
    }

    /// <summary>The rows <paramref name="filter"/> shows, oldest first; collapsed rows keep their first occurrence's place.</summary>
    public ConsoleRow[] View(ConsoleFilter filter)
    {
        var matching = Entries().Where(entry => filter.Shows(entry.Level) && TextFilter.Matches(entry.Message, filter.Search));
        if (!filter.Collapse) return [.. matching.Select(entry => new ConsoleRow(entry, 1))];
        var rows = new List<ConsoleRow>();
        var index = new Dictionary<(LogLevel, string), int>();
        foreach (var entry in matching)
        {
            if (index.TryGetValue((entry.Level, entry.Message), out var row)) rows[row] = rows[row] with { Count = rows[row].Count + 1 };
            else
            {
                index.Add((entry.Level, entry.Message), rows.Count);
                rows.Add(new(entry, 1));
            }
        }
        return [.. rows];
    }

    /// <summary>A log sink that writes to <paramref name="previous"/> and then to this console.</summary>
    public Action<LogLevel, string> Forwarding(Action<LogLevel, string> previous) => (level, message) =>
    {
        previous(level, message);
        Add(level, message);
    };

    /// <summary>Routes <see cref="Log"/> through this console until disposed, keeping the previous sink.</summary>
    public IDisposable Capture()
    {
        var previous = Log.Sink;
        Log.Sink = Forwarding(previous);
        return new Restore(() => Log.Sink = previous);
    }

    private void Count(LogLevel level, int delta)
    {
        switch (level)
        {
            case >= LogLevel.Error: _errors += delta; break;
            case LogLevel.Warning: _warnings += delta; break;
            default: _info += delta; break;
        }
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        private Action? _restore = restore;

        public void Dispose()
        {
            _restore?.Invoke();
            _restore = null;
        }
    }
}
