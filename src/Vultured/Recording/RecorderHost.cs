namespace Vultured;

public sealed partial class AppServices
{
    private RecorderHost? _recorders;
    internal RecorderHost Recorders => _recorders ??= new(this, _scene, _scripts);
    /// <summary>The follower of a node that has a Path follower component.</summary>
    internal Func<Node, Splines.SplineFollower?>? FollowerOf { get; init; }
    /// <summary>The tweens of a node's Tween component.</summary>
    internal Func<Node, Animation.ITween[]>? TweensOf { get; init; }

    internal Behaviour[] RecordableScripts(Node node) => _scripts() is { } session ? [.. session.On(node).Where(static script => script is IRecordable)] : [];

    /// <summary>
    /// The scene's recorder: <c>App.Recorder.Start()</c> keeps the last minute of the game, <see cref="Recorder.Rewind"/>
    /// runs it back and <see cref="Recorder.Resume"/> lets the game go on from there.
    /// </summary>
    public Recorder Recorder => Recorders.Main;

    /// <summary>Another recorder with a memory and nodes of its own. It ends with the scene, or when you dispose it.</summary>
    public Recorder CreateRecorder(RecorderSettings? settings = null) => Recorders.Create(settings ?? new());

    /// <summary>
    /// Plays a recording: as a ghost beside the game, on the nodes it was taken from, or as the whole scene while the game
    /// stands still. It ends with the scene, or with <see cref="Replay.Stop"/>.
    /// </summary>
    /// <exception cref="ArgumentException">None of the recorded nodes is in the scene, or a setting is out of range.</exception>
    public Replay Replay(Recording recording, ReplaySettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(recording);
        return Recorders.Play(recording, settings ?? new());
    }
}

/// <summary>The recorders and replays of one scene, on its fixed steps and frames.</summary>
internal sealed class RecorderHost : IDisposable
{
    private readonly AppServices _app;
    private readonly Scene _scene;
    private readonly Func<ScriptSession> _scripts;
    private readonly List<Recorder> _recorders = [];
    private readonly List<Replay> _replays = [];
    private readonly HashSet<Node> _ghosts = [];
    private bool _disposed;

    public RecorderHost(AppServices app, Scene scene, Func<ScriptSession> scripts)
    {
        (_app, _scene, _scripts) = (app, scene, scripts);
        app.Own(this);
    }

    public Recorder Main => field is { IsDisposed: false } main ? main : field = Create(new());
    public AppServices App => _app;
    public Scene Scene => _scene;
    public ScriptScheduler Scheduler => _scripts().Scheduler;
    public int GhostEdits { get; private set; }

    public bool InScene(Node node) => _scripts() is { } session ? session.InScene(node) : IsBelow(node, _scene.Root);

    public static bool IsBelow(Node node, Node other)
    {
        for (var above = node.Parent; above is not null; above = above.Parent)
            if (above == other) return true;
        return false;
    }

    public Recorder Create(RecorderSettings settings)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        settings.Validate();
        var recorder = new Recorder(this, settings);
        _recorders.Add(recorder);
        return recorder;
    }

    public void Forget(Recorder recorder) => _recorders.Remove(recorder);

    public Replay Play(Recording recording, ReplaySettings settings)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        settings.Validate();
        var replay = new Replay(this, recording, settings);
        _replays.Add(replay);
        return replay;
    }

    public void Forget(Replay replay) => _replays.Remove(replay);

    /// <summary>
    /// Ends what shows another moment of the nodes of <paramref name="stage"/> while the game stands still. Two would each take
    /// the picture of the other for the present, and the one that ends last would leave the game there.
    /// </summary>
    public void GiveWay(StateStage stage)
    {
        foreach (var recorder in _recorders.ToArray()) recorder.GiveWay(stage);
        foreach (var replay in _replays.ToArray()) replay.GiveWay(stage);
    }

    public bool IsGhost(Node node) => _ghosts.Contains(node);

    public void SetGhost(Node node, bool ghost)
    {
        if (ghost ? _ghosts.Add(node) : _ghosts.Remove(node)) GhostEdits++;
    }

    /// <summary>After a fixed step of everything the scene simulates.</summary>
    public void Step(float seconds)
    {
        for (var index = 0; index < _recorders.Count; index++) _recorders[index].Step(seconds);
    }

    /// <summary>After the frame's steps, when the nodes are where the simulation shows them.</summary>
    public void Update(Time time)
    {
        if (_recorders.Count > 0) Scheduler.Remember = _recorders.Max(static recorder => recorder.Reach);
        foreach (var recorder in _recorders.ToArray()) recorder.Update(time);
        foreach (var replay in _replays.ToArray()) replay.Update(time);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var recorder in _recorders.ToArray()) recorder.Close();
        foreach (var replay in _replays.ToArray()) replay.Close();
        _recorders.Clear();
        _replays.Clear();
    }
}
