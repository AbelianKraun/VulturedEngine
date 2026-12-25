namespace Vultured.Editor;

/// <summary>What the open scenes look for on disk every second, without reading a file that did not change.</summary>
internal sealed class SceneFiles(Workspace project)
{
    private readonly Dictionary<string, (DateTime Written, long Length, string Revision)> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Failure> _unreadable = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="Waits">Whether nothing changed since that could let the file load.</param>
    private sealed record Failure(string Revision, string Message, bool Waits);

    public bool Exists(string name) => File.Exists(project.ScenePath(name));

    /// <summary>The revision of the file of a scene, or null when it has none.</summary>
    public string? Revision(string name)
    {
        var file = new FileInfo(project.ScenePath(name));
        if (!file.Exists) return null;
        var (written, length) = (file.LastWriteTimeUtc, file.Length);
        if (_known.TryGetValue(name, out var known) && (known.Written, known.Length) == (written, length)) return known.Revision;
        var revision = project.GetRevision(name);
        _known[name] = (written, length, revision);
        return revision;
    }

    /// <summary>Loads a file that changed. After a failure it does nothing until the file or the assets change, and the same failure is told once.</summary>
    public void Follow(string name, string revision, Action load)
    {
        var last = _unreadable.GetValueOrDefault(name) is { } failure && failure.Revision == revision ? failure : null;
        if (last is { Waits: true }) return;
        try { load(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            var message = $"{name} changed on disk and could not be read: {error.GetBaseException().Message}";
            _unreadable[name] = new(revision, message, Waits: true);
            if (message == last?.Message) return;
            throw new InvalidDataException(message);
        }
        _unreadable.Remove(name);
    }

    /// <summary>The assets changed, so a scene that named a missing one may load now.</summary>
    public void Retry()
    {
        foreach (var (name, failure) in _unreadable.ToArray()) _unreadable[name] = failure with { Waits = false };
    }
}
