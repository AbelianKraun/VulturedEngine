using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vultured.Editor;

/// <summary>A recovery copy on disk. <see cref="Error"/> is set when the file cannot be read as a scene.</summary>
/// <param name="Live">The editor that wrote the copy is still running, so the edits are not lost.</param>
internal sealed record RecoveryCopy(string Id, string Scene, DateTime SavedAt, string? BaseRevision, bool Live, string? Error = null)
{
    /// <summary>When the scene file was last written, or null when it is missing.</summary>
    public DateTime? FileSavedAt { get; init; }

    /// <summary>The scene file is not the version these edits were made on.</summary>
    public bool FileChanged { get; init; }

    public bool Newer => Error is null && (FileSavedAt is not { } saved || SavedAt > saved);

    /// <summary>What an editor that opens the project offers to restore.</summary>
    public bool Offered => Newer && !Live;
}

/// <summary>What restoring a copy would change, by node name.</summary>
internal sealed record RecoveryChanges(string[] Added, string[] Removed, string[] Changed, string[] Settings)
{
    public override string ToString()
    {
        var parts = new[] { Part("Added", Added), Part("Removed", Removed), Part("Changed", Changed), Part("Settings", Settings) }
            .Where(part => part is not null).ToArray();
        return parts.Length == 0 ? "Same content as the scene file." : string.Join("\n", parts);
    }

    private static string? Part(string label, string[] names) => names.Length switch
    {
        0 => null,
        <= 6 => $"{label}: {string.Join(", ", names)}",
        _ => $"{label}: {string.Join(", ", names.Take(6))} and {names.Length - 6} more",
    };
}

/// <summary>
/// The recovery copies of a project. Every editor writes into a folder of its own and holds a lock file in it, so
/// a folder whose lock is free was left by an editor that crashed. A clean close deletes the folder.
/// </summary>
internal sealed class SceneRecovery(Workspace project, string folder) : IDisposable
{
    private const string Extension = ".recovery.json";
    private const string LockName = ".lock";

    private sealed record Document(int Version, string Scene, DateTime SavedAt, string BaseRevision, JsonElement Content);

    private readonly string _session = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
    private FileStream? _lock;
    // File work runs in order on the thread pool, so a removal always follows the write it cancels.
    private Task _queue = Task.CompletedTask;

    private string SessionFolder => Path.Combine(folder, _session);

    /// <summary>
    /// The folder for <paramref name="preference"/>: Library/Recovery when empty, otherwise a folder for this project inside it.
    /// </summary>
    public static string ResolveFolder(Workspace project, string preference)
    {
        if (string.IsNullOrWhiteSpace(preference)) return Path.Combine(project.PathOnDisk, "Library", "Recovery");
        var chosen = Path.GetFullPath(preference.Trim(), project.PathOnDisk);
        var relative = Path.GetRelativePath(project.PathOnDisk, chosen).Split(Path.DirectorySeparatorChar)[0];
        if (relative.Equals("Assets", StringComparison.OrdinalIgnoreCase) || relative.Equals("Scenes", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Keep recovery copies outside Assets and Scenes.");
        var path = OperatingSystem.IsWindows() ? project.PathOnDisk.ToUpperInvariant() : project.PathOnDisk;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..8];
        return Path.Combine(chosen, $"{Workspace.ProjectStem(Path.GetFileName(project.PathOnDisk))}-{hash}");
    }

    /// <summary>Every recovery copy of the project: offered ones first, then the newest. Includes unreadable copies and those of running editors.</summary>
    public IReadOnlyList<RecoveryCopy> List()
    {
        if (!Directory.Exists(folder)) return [];
        var copies = new List<RecoveryCopy>();
        foreach (var session in Directory.GetDirectories(folder))
        {
            var live = IsLive(session);
            foreach (var path in Directory.GetFiles(session, "*" + Extension)) copies.Add(Describe(path, live));
        }
        return copies.OrderByDescending(copy => copy.Offered).ThenByDescending(copy => copy.SavedAt).ToArray();
    }

    public Scene ReadScene(RecoveryCopy copy) =>
        project.ReadScene(copy.Scene, Read(CopyPath(copy)).Content.GetRawText());

    public RecoveryChanges Compare(RecoveryCopy copy)
    {
        var restored = ReadScene(copy);
        var saved = copy.FileSavedAt is null ? null : project.Load(copy.Scene).Scene;
        var after = SceneEditState.Capture(restored);
        var before = saved is null ? new SceneEditState() : SceneEditState.Capture(saved);
        var changed = before.Keys.Union(after.Keys)
            .Where(key => before.GetValueOrDefault(key) != after.GetValueOrDefault(key)).ToArray();
        var names = new Dictionary<Guid, string>();
        foreach (var scene in new[] { saved, restored })
            if (scene is not null)
                foreach (var node in SceneEditing.Traverse(scene.Root)) names[node.Id] = node.Name;
        string[] Nodes(Func<SceneEditKey, bool> filter) => changed.Where(key => key.Part != SceneEditPart.Settings && filter(key))
            .Select(key => key.Node).Distinct().Select(id => names[id]).ToArray();
        bool In(SceneEditState state, SceneEditKey key) => state.ContainsKey(new(SceneEditPart.Node, key.Node));
        return new(Nodes(key => !In(before, key)), Nodes(key => !In(after, key)), Nodes(key => In(before, key) && In(after, key)),
            changed.Where(key => key.Part == SceneEditPart.Settings).Select(key => key.Setting!).Distinct().ToArray());
    }

    /// <summary>
    /// Writes a copy left by a crash to its scene file and removes the copy. A file that changed since those edits began
    /// needs <paramref name="overwrite"/>. Returns the new revision.
    /// </summary>
    public string Restore(RecoveryCopy copy, bool overwrite = false)
    {
        CheckAbandoned(copy);
        if (copy.Error is not null) throw new InvalidDataException($"Recovery copy '{copy.Id}' is unreadable: {copy.Error}");
        var scene = ReadScene(copy);
        var exists = File.Exists(project.ScenePath(copy.Scene));
        var current = exists ? project.GetRevision(copy.Scene) : null;
        if (exists && current != copy.BaseRevision && !overwrite)
            throw new InvalidOperationException(
                $"Scene '{copy.Scene}' changed on disk after these edits began. Compare them, then pass overwrite to replace the file.");
        var revision = project.Save(copy.Scene, scene, current);
        Discard(copy);
        return revision;
    }

    public void Discard(RecoveryCopy copy)
    {
        CheckAbandoned(copy);
        var path = CopyPath(copy);
        File.Delete(path);
        DeleteIfEmpty(Path.GetDirectoryName(path)!);
    }

    /// <summary>Makes a copy left by a crash this editor's own, after its edits were restored into the open scene.</summary>
    public void Adopt(RecoveryCopy copy)
    {
        CheckAbandoned(copy);
        var path = CopyPath(copy);
        Enqueue(() =>
        {
            OpenSession();
            File.Move(path, SessionPath(copy.Scene), overwrite: true);
            DeleteIfEmpty(Path.GetDirectoryName(path)!);
        }).GetAwaiter().GetResult();
    }

    /// <summary>Replaces this editor's copy of <paramref name="scene"/> in the background.</summary>
    public Task Write(string scene, string json, string baseRevision)
    {
        var savedAt = DateTime.UtcNow;
        return Enqueue(() =>
        {
            OpenSession();
            using var content = JsonDocument.Parse(json);
            Workspace.Write(SessionPath(scene), JsonSerializer.Serialize(
                new Document(1, scene, savedAt, baseRevision, content.RootElement), Workspace.Json), durable: true);
        });
    }

    /// <summary>Deletes this editor's copy of <paramref name="scene"/> in the background, after any pending write.</summary>
    public Task Remove(string scene) => Enqueue(() =>
    {
        if (_lock is null) return;
        File.Delete(SessionPath(scene));
        if (Directory.GetFiles(SessionFolder, "*" + Extension).Length == 0) DeleteSession();
    });

    /// <summary>Deletes this editor's copies: the scenes were saved, or the user chose to lose the changes.</summary>
    public void Close() => Enqueue(DeleteSession).GetAwaiter().GetResult();

    /// <summary>Releases the lock and keeps the copies, as a crash does. Call <see cref="Close"/> first on a clean exit.</summary>
    public void Dispose()
    {
        Enqueue(() => { }).GetAwaiter().GetResult();
        _lock?.Dispose();
        _lock = null;
    }

    private Task Enqueue(Action action)
    {
        var task = _queue.ContinueWith(_ => action(), TaskScheduler.Default);
        _queue = task;
        return task;
    }

    private void OpenSession()
    {
        if (_lock is not null) return;
        Directory.CreateDirectory(SessionFolder);
        // Projects made before the template ignored Library/, and folders the user chose, stay out of Git too.
        var ignore = Path.Combine(folder, ".gitignore");
        if (!File.Exists(ignore)) File.WriteAllText(ignore, "*\n");
        _lock = new FileStream(Path.Combine(SessionFolder, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private void DeleteSession()
    {
        if (_lock is null) return;
        _lock.Dispose();
        _lock = null;
        Directory.Delete(SessionFolder, recursive: true);
    }

    // A prefab's name is a path, so the file name escapes its folders. Scene names have no character to escape.
    private string SessionPath(string scene) => Path.Combine(SessionFolder, Uri.EscapeDataString(scene) + Extension);

    private string CopyPath(RecoveryCopy copy) => Path.Combine(folder, copy.Id + Extension);

    private static void CheckAbandoned(RecoveryCopy copy)
    {
        if (copy.Live)
            throw new InvalidOperationException($"Scene '{copy.Scene}' is open with unsaved changes in a running editor. Save or close it there.");
    }

    private static bool IsLive(string session)
    {
        var path = Path.Combine(session, LockName);
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (FileNotFoundException) { return false; }
        catch (IOException) { return true; }
    }

    private static void DeleteIfEmpty(string session)
    {
        if (Directory.GetFiles(session, "*" + Extension).Length == 0) Directory.Delete(session, recursive: true);
    }

    private static Document Read(string path)
    {
        var document = JsonSerializer.Deserialize<Document>(Workspace.Read(path), Workspace.Json);
        if (document is not { Version: 1, Content.ValueKind: JsonValueKind.Object })
            throw new InvalidDataException("Not a supported recovery copy.");
        return document;
    }

    private RecoveryCopy Describe(string path, bool live)
    {
        var file = Path.GetFileName(path)[..^Extension.Length];
        var id = $"{Path.GetFileName(Path.GetDirectoryName(path))}/{file}";
        var scene = Uri.UnescapeDataString(file);
        DateTime? fileSavedAt = null;
        try
        {
            var source = project.ScenePath(scene);
            if (File.Exists(source)) fileSavedAt = File.GetLastWriteTimeUtc(source);
            var document = Read(path);
            Workspace.Decode(document.Content.GetRawText());
            return new(id, scene, document.SavedAt, document.BaseRevision, live)
            {
                FileSavedAt = fileSavedAt,
                FileChanged = fileSavedAt is not null && project.GetRevision(scene) != document.BaseRevision,
            };
        }
        // Whatever is wrong with one file must not hide the other copies.
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new(id, scene, File.GetLastWriteTimeUtc(path), null, live, error.GetBaseException().Message)
            {
                FileSavedAt = fileSavedAt,
            };
        }
    }
}
