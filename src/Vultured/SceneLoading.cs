namespace Vultured;

public enum SceneLoadMode { Replace, Additive }

/// <summary>Queues scene transitions for a host. Loading workers prepare CPU data and the frame thread activates it.</summary>
public sealed class SceneLoading : IDisposable
{
    private sealed record Request(string Name, SceneLoadMode Mode, bool Remove, bool Background,
        SaveGames.Restore? Restore, TaskCompletionSource Completion);

    private readonly System.Collections.Concurrent.ConcurrentQueue<Request> _requests = new();
    private readonly object _requestGate = new();
    private readonly Func<string, Scene> _read;
    private readonly Action<string, Scene, SceneLoadMode> _activate;
    private readonly Action<string> _remove;
    private readonly HashSet<string> _loaded = new(StringComparer.Ordinal);
    private Task<Scene>? _preparing;
#if VULTURED_BROWSER
    private bool _yielded;
#endif
    private bool _disposed;

    public SceneLoading(IEnumerable<string> names, Func<string, Scene> read,
        Action<string, Scene, SceneLoadMode> activate, Action<string> remove)
    {
        Available = Array.AsReadOnly(names.Distinct(StringComparer.Ordinal).ToArray());
        _read = read;
        _activate = activate;
        _remove = remove;
    }

    public IReadOnlyList<string> Available { get; }
    public IReadOnlyCollection<string> Loaded => _loaded.ToArray();
    public string? Active { get; private set; }
    /// <summary>The save whose state the scene being activated takes, if a save loads it.</summary>
    internal SaveGames.Restore? Restoring { get; private set; }
    /// <summary>The session that decides in which frame a scene read in the background is ready.</summary>
    internal PlaySession? Session { get; init; }
    public bool HasPending => !_requests.IsEmpty;
    public string? Loading => _requests.TryPeek(out var request) && request.Background ? request.Name : null;

    /// <summary>Schedules a transition on the next frame. The task completes after activation.</summary>
    public Task Load(string name, SceneLoadMode mode = SceneLoadMode.Replace) => Queue(name, mode, false, false);

    internal Task Load(string name, SceneLoadMode mode, SaveGames.Restore restore) => Queue(name, mode, false, false, restore);

    /// <summary>Reads the scene in the background and activates it on the frame thread while showing a loading screen.</summary>
    public Task LoadAsync(string name, SceneLoadMode mode = SceneLoadMode.Replace) => Queue(name, mode, false, true);

    /// <summary>Queues removal of an additive scene.</summary>
    public Task Unload(string name) => Queue(name, SceneLoadMode.Additive, true, false);

    private Task Queue(string name, SceneLoadMode mode, bool remove, bool background, SaveGames.Restore? restore = null)
    {
        if (mode is not (SceneLoadMode.Replace or SceneLoadMode.Additive)) throw new ArgumentOutOfRangeException(nameof(mode));
        lock (_requestGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!Available.Contains(name, StringComparer.Ordinal))
                throw new ArgumentException($"Unknown scene '{name}'.", nameof(name));
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _requests.Enqueue(new(name, mode, remove, background, restore, completion));
            return completion.Task;
        }
    }

    /// <summary>Applies at most one scheduled transition on the calling thread.</summary>
    public void Update()
    {
        Request? request;
        while (_requests.TryPeek(out request) && request.Restore is { Superseded: true })
        {
            _requests.TryDequeue(out _);
            request.Completion.SetCanceled();
        }
        if (request is null) return;
        try
        {
            if (request.Remove)
            {
                if (Active == request.Name) throw new InvalidOperationException("Replace the active scene before unloading it.");
                if (_loaded.Contains(request.Name))
                {
                    _remove(request.Name);
                    _loaded.Remove(request.Name);
                }
            }
            else if (request.Mode == SceneLoadMode.Replace || !_loaded.Contains(request.Name))
            {
                if (request.Background)
                {
#if VULTURED_BROWSER
                    // Allow the loading state to paint before decoding on the browser thread.
                    if (!_yielded)
                    {
                        _yielded = true;
                        return;
                    }
#else
                    if (_preparing is null)
                    {
                        _preparing = Task.Run(() => _read(request.Name));
                        return;
                    }
                    if (Session is { } session)
                    {
                        // A replay may ask earlier than this computer has it, and then waits.
                        if (!session.Decide(SessionDecision.SceneRead, _preparing.IsCompleted)) return;
                    }
                    else if (!_preparing.IsCompleted) return;
#endif
                }
                var scene = _preparing is null ? _read(request.Name) : _preparing.GetAwaiter().GetResult();
                Restoring = request.Restore;
                try { _activate(request.Name, scene, request.Mode); }
                finally { Restoring = null; }
                if (request.Mode == SceneLoadMode.Replace)
                {
                    _loaded.Clear();
                    Active = request.Name;
                }
                _loaded.Add(request.Name);
            }
            _requests.TryDequeue(out _);
            _preparing = null;
#if VULTURED_BROWSER
            _yielded = false;
#endif
            request.Completion.SetResult();
        }
        catch (Exception error)
        {
            _requests.TryDequeue(out _);
            _preparing = null;
#if VULTURED_BROWSER
            _yielded = false;
#endif
            request.Completion.SetException(error);
            Log.Failure(error, $"Scene '{request.Name}': ");
        }
    }

    public void Dispose()
    {
        lock (_requestGate)
        {
            _disposed = true;
            while (_requests.TryDequeue(out var request)) request.Completion.TrySetCanceled();
        }
        if (_preparing is { } preparing)
        {
            try { preparing.GetAwaiter().GetResult(); }
            catch { /* The owning request was cancelled. */ }
            _preparing = null;
        }
    }
}
