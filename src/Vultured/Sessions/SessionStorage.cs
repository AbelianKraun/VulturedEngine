namespace Vultured;

/// <summary>
/// The save files of a recorded or replayed session. What the game reads comes from memory after the first time, so a write
/// that is still on its way to the disk changes nothing. A recording keeps those first readings, and its replay has no
/// other files: it neither sees nor touches the saves of whoever plays it. The game can go on after a replay, from a state
/// that is not the player's, and a save fails there instead of vanishing with the memory.
/// </summary>
internal sealed class SessionStorage : ISaveStorage
{
    private readonly ISaveStorage? _files;
    private readonly Action<SessionRecord>? _record;
    private bool _closed;
    private readonly Dictionary<string, string?> _texts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _folders = new(StringComparer.Ordinal);
#if !VULTURED_BROWSER
    /// <summary>Of every session, because the next one reads what this one wrote.</summary>
    private static Task _writes = Task.CompletedTask;
#endif

    /// <summary>For a recording: reads and writes <paramref name="files"/>, and tells <paramref name="record"/> what they held.</summary>
    public SessionStorage(ISaveStorage files, Action<SessionRecord> record) => (_files, _record) = (files, record);

    /// <summary>For a replay.</summary>
    public SessionStorage(SessionRecording recording)
    {
        foreach (var (name, text) in recording.Saves) _texts[name] = text;
        foreach (var (folder, names) in recording.SaveNames) _folders[folder] = [.. names];
    }

    /// <summary>What the storage holds now, for a session that goes on from here with files of its own.</summary>
    public SessionStorage(SessionStorage other, Action<SessionRecord> record)
    {
        _record = record;
        _files = new Snapshot(other);
    }

    /// <summary>The replay is over.</summary>
    public void Close() => _closed = true;

    private void CheckOpen(string name)
    {
        // The settings of the replayed game are written a moment after they change, which can be after the end. Nobody asked for that.
        if (_closed && name != SaveGames.SettingsName)
            throw new IOException("The game goes on after a replay, which leaves the player's saves alone. Start the game over to save.");
    }

    public string Location => _files?.Location ?? "the session recording";

    public string[] List(string folder) => [.. Folder(folder)];

    private HashSet<string> Folder(string folder)
    {
        if (_folders.TryGetValue(folder, out var names)) return names;
        Flush();
        var found = _files?.List(folder) ?? [];
        _record?.Invoke(new SessionRecord.SavedNames(folder, found));
        _folders[folder] = names = [.. found];
        // Written before the game first looked into the folder.
        foreach (var (name, text) in _texts)
            if (text is not null && name.StartsWith(folder, StringComparison.Ordinal)) names.Add(name[folder.Length..]);
        return names;
    }

    public string? Read(string name)
    {
        if (_texts.TryGetValue(name, out var known)) return known;
        Flush();
        var text = _files?.Read(name);
        _record?.Invoke(new SessionRecord.Saved(name, text));
        return _texts[name] = text;
    }

    public void Write(string name, string text)
    {
        CheckOpen(name);
        _texts[name] = text;
        if (FolderOf(name) is { } folder && _folders.TryGetValue(folder, out var names)) names.Add(name[folder.Length..]);
        Later(() => _files!.Write(name, text), name);
    }

    public bool Delete(string name)
    {
        CheckOpen(name);
        var existed = FolderOf(name) is { } folder ? Folder(folder).Remove(name[folder.Length..]) : Read(name) is not null;
        _texts[name] = null;
        Later(() => _files!.Delete(name), name);
        return existed;
    }

    private static string? FolderOf(string name) => name.LastIndexOf('/') is >= 0 and var slash ? name[..(slash + 1)] : null;

    /// <summary>The disk may take its time, but not at the cost of the frame.</summary>
    private void Later(Action work, string name)
    {
        if (_files is null or Snapshot) return;
#if VULTURED_BROWSER
        Run();
#else
        _writes = _writes.ContinueWith(_ => Run(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
#endif

        void Run()
        {
            try { work(); }
            catch (Exception error) { Log.Error($"'{name}' cannot be written to {Location}. {error.Message}"); }
        }
    }

    /// <summary>Waits until the disk has everything.</summary>
    public static void Flush()
    {
#if !VULTURED_BROWSER
        _writes.Wait();
#endif
    }

    private sealed class Snapshot(SessionStorage of) : ISaveStorage
    {
        private readonly Dictionary<string, string?> _texts = new(of._texts, StringComparer.Ordinal);
        private readonly Dictionary<string, string[]> _folders = of._folders.ToDictionary(item => item.Key, item => item.Value.ToArray(), StringComparer.Ordinal);

        public string Location => "the session recording";
        public string[] List(string folder) => _folders.GetValueOrDefault(folder) ?? [];
        public string? Read(string name) => _texts.GetValueOrDefault(name);
        public void Write(string name, string text) => throw new NotSupportedException();
        public bool Delete(string name) => throw new NotSupportedException();
    }
}
