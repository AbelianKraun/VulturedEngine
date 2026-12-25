using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured;

/// <summary>Which nodes a save keeps, set as the Saveable component. See <see cref="SaveGames"/>.</summary>
public sealed record SaveableSettings
{
    /// <summary>Position, rotation and scale. A body, vehicle or character on the node moves with it.</summary>
    public bool Transform { get; init; } = true;
    /// <summary><see cref="Node.Visible"/>.</summary>
    public bool Visible { get; init; } = true;
    /// <summary>Linear and angular velocity of a dynamic body or vehicle. The browser simulates none.</summary>
    public bool Velocity { get; init; } = true;
    /// <summary>What has come off a Breakable, where it lies, and the damage it has taken.</summary>
    public bool Breakage { get; init; } = true;
    /// <summary>How a character with a Ragdoll lies. One that stands comes back animated.</summary>
    public bool Ragdoll { get; init; } = true;
    /// <summary>Where the node's state machine and behaviour tree are, and their blackboards.</summary>
    public bool Logic { get; init; } = true;
    /// <summary>The fields of the node's behaviours, and what the ones that are <see cref="ISaveable"/> write.</summary>
    public bool Scripts { get; init; } = true;
}

/// <summary>How a <see cref="SceneRuntime"/> takes part in saves. Without a scene catalog, a load restores the running scene in place.</summary>
internal sealed record SaveHost(SaveGames Games, string? Scene = null, bool Additive = false);

/// <summary>
/// Save slots, reached as <c>App.Saves</c> and shared by every scene of a session. A slot holds <see cref="Data"/>, the
/// loaded scenes and the state of their nodes with a Saveable component. Call it on the frame thread; slot files are
/// written in the background, in call order, and a failed write keeps the slot's previous contents.
/// <para>
/// Loading a slot replaces <see cref="Data"/>, loads the saved scenes and runs Start of their scripts, so Start already
/// reads the loaded data. Then the state applies, before the first Update: transforms and visibility of all nodes, their
/// bodies, the fields of their scripts, and <see cref="ISaveable.ReadState"/> last. Prefab instances with a Saveable root
/// come back too, under the IDs they had.
/// </para>
/// </summary>
public sealed class SaveGames
{
    internal const string Folder = "saves/";
    internal const string SettingsName = "settings";
    /// <summary>Changed settings wait this long, so dragging a volume slider does not write a file every frame.</summary>
    private const double SettingsDelay = 0.5;

    /// <param name="Saveable">The nodes the scene file gives a Saveable component. One that is gone when the game saves stays gone.</param>
    private sealed record Running(SaveHost Host, Scene Scene, AppServices App, ScriptSession Scripts, Guid[] Saveable);

    private readonly record struct Session(SaveSection Data, double Played, string? Current);

    /// <summary>A load on its way through the scene loader.</summary>
    internal sealed class Restore(SaveFile file)
    {
        public SaveFile File { get; } = file;
        /// <summary>The additive scenes, queued once the active one runs.</summary>
        public List<Task> Additive { get; } = [];
        /// <summary>Another scene replaced the active one since, so the additive ones still to come are not wanted.</summary>
        public bool Superseded { get; set; }
        public TaskCompletionSource<SaveInfo> InPlace { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly ISaveStorage _storage;
    private readonly SceneLoading? _loader;
    private readonly List<Running> _running = [];
    private readonly List<(SaveInfo Info, TaskCompletionSource<SaveInfo> Completion)> _deferred = [];
    private Task _writes = Task.CompletedTask;
    private Restore? _restoring;
    private Restore? _inPlace;
    private SaveSection? _settings;
    private double? _settingsDue;
    private double? _clock;
    private double _played;
    private int _starting;
    /// <summary>What a load took the place of, until the scenes it belongs to have stopped.</summary>
    private (Scene Scene, Session Session)? _replaced;
    private bool _replacing;
    private bool _closed;

    /// <param name="loader">The scene catalog a load goes through; null restores the running scene in place.</param>
    internal SaveGames(ISaveStorage storage, SceneLoading? loader = null)
    {
        _storage = storage;
        _loader = loader;
    }

    internal string Location => _storage.Location;

    /// <summary>
    /// The values that go into the next save. Starts empty, and <see cref="Load"/> replaces it, so read this property
    /// again after a load instead of keeping its sections.
    /// </summary>
    public SaveSection Data { get; private set; } = new([]);

    /// <summary>The version of what this game writes to saves. Raise it when the meaning changes and handle old saves in <see cref="Migrate"/>.</summary>
    public int Version { get; set; } = 1;

    /// <summary>Brings a save with a lower version up to date before it loads. An exception here fails the load and changes nothing.</summary>
    public Action<SaveMigration>? Migrate { get; set; }

    /// <summary>Real time played in this game, whatever the time scale, carried on by <see cref="Load"/>.</summary>
    public TimeSpan PlayTime => TimeSpan.FromSeconds(_played);

    /// <summary>The slot last saved or loaded, or null for a new game.</summary>
    public string? Current { get; private set; }

    /// <summary>The player's options, as <c>App.Settings</c>.</summary>
    internal SaveSection Settings => _settings ??= new(ReadSettings(), () => _settingsDue ??= (_clock ?? 0) + SettingsDelay);

    /// <summary>Forgets <see cref="Data"/> and the play time for a new game. The slots stay.</summary>
    public void Reset()
    {
        Data = new([]);
        _played = 0;
        Current = null;
    }

    /// <summary>
    /// Saves the game as it is now under <paramref name="slot"/>, replacing what it held. The task completes when the
    /// slot is written and fails when it cannot be; the error is also logged. Called from Start, it saves once the scene
    /// has started.
    /// </summary>
    /// <param name="slot">1–64 letters, digits, spaces, hyphens or underscores. Upper and lower case name the same slot.</param>
    /// <param name="title">Text for the game's list of saves.</param>
    /// <param name="thumbnail">An image file for the list of saves, such as a small PNG. Vultured does not capture one.</param>
    /// <exception cref="ArgumentException">The slot name is not valid.</exception>
    public Task<SaveInfo> Save(string slot, string? title = null, byte[]? thumbnail = null)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        CheckSlot(slot);
        var info = new SaveInfo(slot) { Title = title, Thumbnail = thumbnail };
        if (!Settled)
        {
            var completion = new TaskCompletionSource<SaveInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
            _deferred.Add((info, completion));
            return completion.Task;
        }
        return SaveNow(info);
    }

    /// <summary>
    /// Loads <paramref name="slot"/> on the next frame. The task completes when its scenes run with the saved state. It
    /// fails, and the game goes on as it was, when the slot is missing or damaged, comes from a newer version of the game
    /// or names a scene the game no longer has; the error is also logged.
    /// </summary>
    /// <exception cref="ArgumentException">The slot name is not valid.</exception>
    public Task<SaveInfo> Load(string slot)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        CheckSlot(slot);
        try
        {
            return Begin(Open(slot));
        }
        catch (Exception error)
        {
            Log.Error($"Save '{slot}' cannot be loaded. {error.Message}");
            return Task.FromException<SaveInfo>(error);
        }
    }

    private Task<SaveInfo> Begin(SaveFile file)
    {
        var restore = new Restore(file);
        if (_loader is null)
        {
            _inPlace?.InPlace.TrySetCanceled();
            _inPlace = restore;
            return restore.InPlace.Task;
        }
        foreach (var scene in file.Scenes)
            if (!_loader.Available.Contains(scene.Name, StringComparer.Ordinal))
                throw new InvalidDataException($"The game has no scene '{scene.Name}'.");
        return Finish(restore, _loader.Load(file.Scenes[0].Name!, SceneLoadMode.Replace, restore));
    }

    /// <summary>The state of every node of the running scenes, for a session that starts here.</summary>
    internal string CaptureEverything()
    {
        var first = _running.FindLastIndex(running => !running.Host.Additive);
        if (first < 0) throw new InvalidOperationException("There is no running scene.");
        var scenes = _running.Skip(first).Select(running => Capture(running, everything: true)).ToArray();
        return new SaveFile(new(Current ?? "") { SavedAt = Now(), PlayTime = PlayTime, Version = Version, Scene = scenes[0].Name }, Data, scenes).Write();
    }

    /// <summary>Loads what <see cref="CaptureEverything"/> wrote.</summary>
    internal Task RestoreEverything(string state)
    {
        var file = SaveFile.Read(state);
        foreach (var scene in file.Scenes) scene.Unpack();
        return Begin(file);
    }

    /// <summary>What a save has as its time. A replay sets the time of its recording.</summary>
    internal Func<DateTimeOffset> Now { get; init; } = static () => DateTimeOffset.UtcNow;

    private static async Task<SaveInfo> Finish(Restore restore, Task active)
    {
        // Off the calling script, whose own scene the load ends.
        await active.ConfigureAwait(false);
        await Task.WhenAll(restore.Additive).ConfigureAwait(false);
        return restore.File.Info;
    }

    /// <summary>Deletes a slot. False when there was none.</summary>
    /// <exception cref="ArgumentException">The slot name is not valid.</exception>
    public Task<bool> Delete(string slot)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        CheckSlot(slot);
        return Enqueue($"Save '{slot}' cannot be deleted.", () => _storage.Delete(Key(slot)));
    }

    public bool Exists(string slot)
    {
        CheckSlot(slot);
        Drain();
        return _storage.List(Folder).Contains(slot.ToLowerInvariant());
    }

    /// <summary>Every slot, newest first. A damaged one is listed last, with its <see cref="SaveInfo.Error"/>.</summary>
    public IReadOnlyList<SaveInfo> List()
    {
        Drain();
        // A file somebody put there under another kind of name is no slot: nothing could load it.
        return [.. _storage.List(Folder).Where(IsSlot).Select(name =>
        {
            try { return ReadFile(name).Info; }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return new SaveInfo(name) { Error = error.Message };
            }
        }).OrderByDescending(info => info.SavedAt)];
    }

    /// <summary>Advances the play time, restores a scene in place and writes changed settings. Once per frame, before the scripts.</summary>
    internal void Update(Time time)
    {
        if (_clock is { } last && time.UnscaledTotal > last) _played += time.UnscaledTotal - last;
        _clock = time.UnscaledTotal;
        if (_inPlace is { } restore && Leading() is { } running)
        {
            _inPlace = null;
            var previous = State;
            Use(restore.File);
            try
            {
                Apply(running, restore.File.Scenes[0]);
                restore.InPlace.SetResult(restore.File.Info);
            }
            catch (Exception error)
            {
                State = previous;
                Log.Error($"Save '{restore.File.Info.Slot}' cannot be loaded. {error}");
                restore.InPlace.SetException(error);
            }
        }
        SaveDeferred();
        if (time.UnscaledTotal >= _settingsDue) WriteSettings();
    }

    /// <summary>
    /// Runs Start of a scene's scripts and lets the scene take part in saves from then on. During a load it also puts the
    /// saved data in place before Start and applies the saved state after it. When a script throws, the data goes back.
    /// A host that replaces the active scene then ends the old ones inside <see cref="Replace"/>.
    /// </summary>
    internal void Start(SaveHost host, Scene scene, AppServices app, ScriptSession scripts)
    {
        // A script can bring an additive scene of the save in by itself, before the load gets to it.
        var restore = _loader?.Restoring ?? (host.Additive && Restoring ? _restoring : null);
        var previous = State;
        var replaces = restore is not null && !host.Additive;
        if (replaces) Use(restore!.File);
        var running = new Running(host, scene, app, scripts,
            [.. Scene.AuthoredNodes(scene.Root).Where(node => node.Components?.Saveable is not null).Select(node => node.Id)]);
        _starting++;
        try
        {
            scripts.Start();
            if (restore?.File.Scenes.FirstOrDefault(saved => saved.Name == host.Scene) is { } state) Apply(running, state);
        }
        catch
        {
            if (replaces)
            {
                // While the loaded data is still in place, so what they write as they stop goes with it.
                scripts.Dispose();
                State = previous;
            }
            throw;
        }
        finally { _starting--; }
        _running.Add(running);
        if (!host.Additive)
        {
            _restoring?.Superseded = true;
            _restoring = restore;
        }
        if (replaces)
        {
            _replaced = (scene, previous);
            foreach (var additive in restore!.File.Scenes.Skip(1))
                restore.Additive.Add(_loader!.Load(additive.Name!, SceneLoadMode.Additive, restore));
        }
        SaveDeferred();
    }

    /// <summary>
    /// Ends the scenes that the one started last takes the place of, with <paramref name="end"/>. Until they are gone the
    /// game is still theirs: their scripts see the data from before a load, and a save from Stop holds their scenes.
    /// </summary>
    internal void Replace(Action end)
    {
        var incoming = _running[^1];
        var loaded = State;
        _running.RemoveAt(_running.Count - 1);
        if (_replaced is { } replaced) State = replaced.Session;
        _replacing = true;
        try { end(); }
        finally
        {
            _replacing = false;
            if (_replaced is not null) State = loaded;
            _replaced = null;
            _running.Add(incoming);
        }
    }

    /// <summary>Takes a scene out of later saves, after its scripts stopped.</summary>
    internal void Remove(Scene scene)
    {
        _running.RemoveAll(running => running.Scene == scene);
        // The host could not finish the scene that a load brought in, so the old game goes on.
        if (_replaced is not { } replaced || replaced.Scene != scene) return;
        State = replaced.Session;
        _replaced = null;
        _restoring!.Superseded = true;
        _restoring = null;
    }

    private Session State
    {
        get => new(Data, _played, Current);
        set => (Data, _played, Current) = value;
    }

    private void Use(SaveFile file) => State = new(file.Data, file.Info.PlayTime.TotalSeconds, file.Info.Slot);

    /// <summary>A load still brings additive scenes back.</summary>
    private bool Restoring => _restoring?.Additive.TrueForAll(task => task.IsCompleted) == false;

    /// <summary>False while a save would miss part of the game.</summary>
    private bool Settled => _replacing || _starting == 0 && !Restoring;

    private void SaveDeferred()
    {
        if (_deferred.Count == 0 || !Settled) return;
        foreach (var (info, completion) in _deferred.ToArray())
            _ = Complete(SaveNow(info), completion);
        _deferred.Clear();

        static async Task Complete(Task<SaveInfo> save, TaskCompletionSource<SaveInfo> completion)
        {
            try { completion.SetResult(await save.ConfigureAwait(false)); }
            catch (Exception error) { completion.SetException(error); }
        }
    }

    /// <summary>The active scene. While a new one replaces it, both are here and the later one counts.</summary>
    private Running? Leading() => _running.FindLast(running => !running.Host.Additive);

    private Task<SaveInfo> SaveNow(SaveInfo info)
    {
        string text;
        try
        {
            var first = _running.FindLastIndex(running => !running.Host.Additive);
            if (first < 0) throw new InvalidOperationException("The active scene has already ended. Save from the Stop of one of its own scripts.");
            var scenes = _running.Skip(first).Select(running => Capture(running, everything: false)).ToArray();
            info = info with { SavedAt = Now(), PlayTime = PlayTime, Version = Version, Scene = scenes[0].Name };
            text = new SaveFile(info, Data, scenes).Write();
        }
        catch (Exception error)
        {
            Log.Error($"Save '{info.Slot}' failed. {error}");
            return Task.FromException<SaveInfo>(error);
        }
        Current = info.Slot;
        return Enqueue($"Save '{info.Slot}' failed.", () =>
        {
            _storage.Write(Key(info.Slot), text);
            return info;
        });
    }

    private static readonly SaveableSettings Everything = new();

    private static SavedScene Capture(Running running, bool everything)
    {
        var nodes = new List<SavedNode>();
        var prefabs = running.App.SpawnedPrefabs;
        var expected = running.Saveable.ToList();
        var present = new HashSet<Guid>();
        foreach (var node in Scene.AuthoredNodes(running.Scene.Root))
        {
            present.Add(node.Id);
            if ((everything && node.Parent is not null ? Everything : node.Components?.Saveable) is not { } settings) continue;
            var spawn = prefabs?.Describe(node);
            if (spawn is not null)
                expected.AddRange(prefabs!.Members(node).Where(member => member.Components?.Saveable is not null).Select(member => member.Id));
            nodes.Add(new(node.Id, node.Name)
            {
                Spawn = spawn,
                Pose = settings.Transform ? new(node.OwnPose.Position, node.OwnPose.Rotation, node.Transform.Scale) : null,
                Visible = settings.Visible ? node.Visible : null,
                Motion = settings.Velocity ? running.App.ReadMotion(node) : null,
                Breakage = settings.Breakage && node.Components?.Breakable is not null ? running.App.GetBreakable(node)?.WriteState() ?? [] : null,
                Ragdoll = settings.Ragdoll && node.Components?.CharacterRagdoll is not null ? running.App.GetCharacterRagdoll(node)?.WriteState() ?? [] : null,
                Logic = settings.Logic ? running.App.WriteLogic(node) : null,
                Scripts = settings.Scripts ? [.. running.Scripts.On(node).Select(script =>
                {
                    var state = script is ISaveable ? new SaveSection([]) : null;
                    if (state is not null) ((ISaveable)script).WriteState(state);
                    return new SavedScript(script.GetType().FullName!, BehaviourFields.Capture(script), state?.Json);
                })] : [],
            });
        }
        return new(running.Host.Scene, [.. nodes], [.. expected.Where(id => !present.Contains(id))]) { Complete = everything, GroundMarks = running.Scene.GroundMarks.Capture() };
    }

    /// <summary>
    /// Brings the scene's nodes to those the save knows: its spawned prefabs instead of the ones there now, which Start may
    /// have made, and without the nodes that were gone. Returns them by ID.
    /// </summary>
    private static Dictionary<Guid, Node> Repopulate(Running running, SavedScene saved)
    {
        var nodes = new Dictionary<Guid, Node>();
        if (running.App.SpawnedPrefabs is not { } prefabs)
        {
            Index(running.Scene.Root);
            return nodes;
        }
        prefabs.DespawnSaveable(all: saved.Complete);
        Index(running.Scene.Root);
        // A saved parent comes before its children, so an instance can stand under another one.
        foreach (var item in saved.Nodes)
        {
            if (item.Spawn is not { } spawn) continue;
            var parent = spawn.Parent is { } id ? nodes.GetValueOrDefault(id) : running.Scene.Root;
            if (parent is null)
            {
                Log.Warning($"Saved instance '{item.Name}' of '{spawn.Prefab}' is left out because its parent is not in the scene.");
                continue;
            }
            try { Index(prefabs.Respawn(spawn, parent, root => Place(root, item))); }
            catch (FileNotFoundException error)
            {
                Log.Warning($"Saved instance '{item.Name}' is left out. {error.Message}");
            }
        }
        foreach (var id in saved.Removed)
            if (nodes.GetValueOrDefault(id) is { } node) running.App.Destroy(node);
        if (saved.Complete)
        {
            var kept = saved.Nodes.Select(node => node.Id).ToHashSet();
            // One whose parent went has gone with it.
            foreach (var node in Scene.AuthoredNodes(running.Scene.Root).ToArray())
                if (node.Parent is not null && !kept.Contains(node.Id) && running.Scripts.InScene(node)) running.App.Destroy(node);
        }
        nodes.Clear();
        Index(running.Scene.Root);
        return nodes;

        void Index(Node root)
        {
            foreach (var node in Scene.AuthoredNodes(root)) nodes.TryAdd(node.Id, node);
        }
    }

    private static void Place(Node node, SavedNode saved)
    {
        if (saved.Pose is { } pose)
            (node.Transform.Position, node.Transform.Rotation, node.Transform.Scale) = (pose.Position, pose.Rotation, pose.Scale);
        if (saved.Visible is { } visible) node.Visible = visible;
    }

    private static void Apply(Running running, SavedScene saved)
    {
        running.Scene.GroundMarks.Restore(saved.TakeGroundMarks());
        var nodes = Repopulate(running, saved);
        var found = new List<(Node Node, SavedNode Saved)>();
        foreach (var item in saved.Nodes)
        {
            if (nodes.TryGetValue(item.Id, out var node)) found.Add((node, item));
            else if (item.Spawn is null) Log.Warning($"Saved node '{item.Name}' is not in the scene, so its state is ignored.");
        }

        foreach (var (node, item) in found) Place(node, item);
        // World poses are right only now, once every parent is in place.
        foreach (var (node, item) in found) running.App.RestoreMotion(node, item.Pose is not null, item.Motion);
        foreach (var (node, item) in found)
        {
            if (item.Breakage is not { } breakage || running.App.GetBreakable(node) is not { } breakable) continue;
            breakable.ReadState(breakage.Count == 0 ? null : breakage);
            // One that lay in pieces had no body to take its speed.
            running.App.RestoreMotion(node, moved: false, item.Motion);
        }

        foreach (var (node, item) in found)
            if (item.Ragdoll is { } ragdoll) running.App.GetCharacterRagdoll(node)?.ReadState(ragdoll.Count == 0 ? null : ragdoll);

        var scripts = new List<(Behaviour Script, SavedScript Saved)>();
        foreach (var (node, item) in found)
        {
            var remaining = running.Scripts.On(node).ToList();
            foreach (var script in item.Scripts)
            {
                var index = remaining.FindIndex(candidate => candidate.GetType().FullName == script.Type);
                if (index < 0)
                {
                    Log.Warning($"Node '{node.Name}': the saved state of {script.Type} is ignored because the node does not run it.");
                    continue;
                }
                scripts.Add((remaining[index], script));
                remaining.RemoveAt(index);
            }
        }
        foreach (var (script, item) in scripts)
            if (item.Fields is { } fields) BehaviourFields.Restore(script, fields);
        foreach (var (script, item) in scripts)
            if (item.State is { } state && script is ISaveable saveable) saveable.ReadState(new(state));
        // Last, because a task that goes on may ask the scripts.
        foreach (var (node, item) in found)
            if (item.Logic is { } logic) running.App.ReadLogic(node, logic);
    }

    /// <summary>Reads a slot and brings it to the current version.</summary>
    private SaveFile Open(string slot)
    {
        Drain();
        var file = ReadFile(slot.ToLowerInvariant());
        foreach (var scene in file.Scenes) scene.Unpack();
        if (file.Info.Version > Version)
            throw new InvalidDataException($"It has version {file.Info.Version}, newer than this game's {Version}.");
        if (file.Info.Version == Version) return file;
        if (Migrate is { } migrate) migrate(new(file));
        else Log.Warning($"Save '{slot}' has version {file.Info.Version} and loads unchanged, because App.Saves.Migrate is not set.");
        return file with { Info = file.Info with { Version = Version, Scene = file.Scenes[0].Name } };
    }

    /// <summary>The slot's text as saved, for tools; null when there is none.</summary>
    internal string? ReadText(string slot)
    {
        CheckSlot(slot);
        Drain();
        return _storage.Read(Key(slot));
    }

    /// <summary>Reads a slot by its file's name, which decides over the name written inside: files get copied and renamed.</summary>
    private SaveFile ReadFile(string name)
    {
        var file = SaveFile.Read(_storage.Read(Folder + name) ?? throw new FileNotFoundException($"There is no save '{name}'."));
        return string.Equals(file.Info.Slot, name, StringComparison.OrdinalIgnoreCase) ? file : file with { Info = file.Info with { Slot = name } };
    }

    private JsonObject ReadSettings()
    {
        try
        {
            if (_storage.Read(SettingsName) is not { } text) return [];
            var settings = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("It holds no values.");
            _ = settings.Count; // Repeated names only throw on first use.
            return settings;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Error($"The player settings in {_storage.Location} cannot be read, so the game starts with its defaults. {error.Message}");
            return [];
        }
    }

    private void WriteSettings()
    {
        _settingsDue = null;
        var text = _settings!.Json.ToJsonString();
        _ = Enqueue("The player settings cannot be saved.", () =>
        {
            _storage.Write(SettingsName, text);
            return true;
        });
    }

    internal bool DeleteSettings() => _storage.Delete(SettingsName);

    /// <summary>Runs file work after the work already queued. A failure is logged and fails only its own task.</summary>
    private Task<T> Enqueue<T>(string failure, Func<T> work)
    {
        // Browser storage is synchronous, and there is one thread. A session has to complete the task in the same frame each time.
#if !VULTURED_BROWSER
        if (_storage is SessionStorage)
#endif
        {
            try { return Task.FromResult(Run()); }
            catch (Exception error) { return Task.FromException<T>(error); }
        }
#if !VULTURED_BROWSER
        var task = _writes.ContinueWith(_ => Run(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        _writes = task;
        return task;
#endif

        T Run()
        {
            try { return work(); }
            catch (Exception error)
            {
                Log.Error($"{failure} {error.Message}");
                throw;
            }
        }
    }

    /// <summary>Waits for queued writes, so a read sees them. A failed write reported itself.</summary>
    private void Drain()
    {
#if !VULTURED_BROWSER
        Task.WaitAny(_writes);
#endif
    }

    private static string Key(string slot) => Folder + slot.ToLowerInvariant();

    private static void CheckSlot(string slot)
    {
        ArgumentNullException.ThrowIfNull(slot);
        if (!IsSlot(slot))
            throw new ArgumentException("Name a slot with 1–64 letters, digits, spaces, hyphens or underscores.", nameof(slot));
    }

    private static bool IsSlot(string name) =>
        name.Length is > 0 and <= 64 && name == name.Trim() && name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_');

    /// <summary>Writes changed settings now instead of a moment later, for a host that may not get another chance.</summary>
    internal void Flush()
    {
        if (_settingsDue is not null) WriteSettings();
    }

    /// <summary>Writes pending settings and waits for the disk. The host calls it once its scenes are gone.</summary>
    internal void Close()
    {
        if (_closed) return;
        _closed = true;
        Flush();
        _inPlace?.InPlace.TrySetCanceled();
        foreach (var (_, completion) in _deferred) completion.TrySetCanceled();
        _deferred.Clear();
        Drain();
        if (_storage is SessionStorage) SessionStorage.Flush();
    }
}
