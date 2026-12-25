namespace Vultured.Editor;

/// <summary>What the open scenes look for on disk every second, without reading a file that did not change.</summary>
internal sealed class SceneFiles(Workspace project)
{
    private readonly Dictionary<string, (DateTime Written, long Length, string Revision)> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _unreadable = new(StringComparer.OrdinalIgnoreCase);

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

    /// <summary>Loads a file that changed. After a failure it does nothing until the file changes again, so the failure is told once.</summary>
    public void Follow(string name, string revision, Action load)
    {
        if (_unreadable.GetValueOrDefault(name) == revision) return;
        try { load(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _unreadable[name] = revision;
            throw new InvalidDataException($"{name} changed on disk and could not be read: {error.GetBaseException().Message}");
        }
        _unreadable.Remove(name);
    }
}
