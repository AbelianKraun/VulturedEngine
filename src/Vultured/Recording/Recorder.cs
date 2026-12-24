namespace Vultured;

/// <summary>How much a <see cref="Recorder"/> keeps.</summary>
public sealed record RecorderSettings
{
    /// <summary>The seconds of game it keeps at most. Older ones are dropped, a second or so at a time.</summary>
    public float Seconds { get; init; } = 60;
    /// <summary>The memory it may take, in bytes; the oldest seconds go when more is needed.</summary>
    public long Budget { get; init; } = 32 * 1024 * 1024;
    /// <summary>Fixed steps from one frame of the recording to the next: 1 keeps every step, 2 every other one. Between two frames the nodes are blended.</summary>
    public int StepInterval { get; init; } = 1;

    internal void Validate()
    {
        if (!float.IsFinite(Seconds) || Seconds <= 0) throw new ArgumentOutOfRangeException(nameof(Seconds), Seconds, "A recorder keeps a positive number of seconds.");
        ArgumentOutOfRangeException.ThrowIfLessThan(Budget, 64 * 1024, nameof(Budget));
        ArgumentOutOfRangeException.ThrowIfLessThan(StepInterval, 1, nameof(StepInterval));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(StepInterval, 60, nameof(StepInterval));
    }
}

public enum RecorderState
{
    Stopped,
    Recording,
    /// <summary>The game stands still and shows the moment at <see cref="Recorder.Cursor"/>.</summary>
    Rewinding,
}

/// <summary>
/// Keeps the last stretch of the game after every fixed step: transforms and visibility, bodies with their velocities,
/// characters, vehicles, ragdolls, animators, path followers, authored tweens, the timeline, breakable objects, timers, and
/// what behaviours add through <see cref="IRecordable"/>. <see cref="Rewind"/> shows it again while the game stands still, and
/// <see cref="Resume"/> lets the game go on from the moment that is shown.
/// </summary>
/// <remarks>
/// A recorder of the whole scene also takes the sculpting of the terrain back, the dialogue variables and the conversation with
/// its line. Particles, trails, sounds, painted textures and terrain layers, terrain holes, cloth, soft bodies, fluids, cables,
/// weather, decals, ground marks, cutscenes and tweens that scripts start do not go back. They stand still while the
/// past is shown, except for sounds, which play on, and go on from the present. Nodes that were destroyed since do not come back.
/// </remarks>
public sealed class Recorder : IDisposable
{
    private readonly RecorderHost _host;
    private readonly RecordNames _names = new();
    private readonly RecordWriter _state;
    private readonly StateLog _log = new();
    private StateStage _stage;
    private (StateLayout Layout, int[] Words, SceneMoment? Scene)? _present;
    private float _step = 1f / 60;
    private int _untilNext;
    private bool _recording;
    private double _cursor;
    // How much later the scripts' clock is than the time of the recording, which goes back.
    private double _skew;
    private float _speed;
    private bool _waits;

    internal Recorder(RecorderHost host, RecorderSettings settings)
    {
        (_host, Settings) = (host, settings);
        _state = new(_names);
        _stage = new(host.App, host.Scene, host);
    }

    public RecorderSettings Settings { get; }
    public RecorderState State => _present is not null ? RecorderState.Rewinding : _recording ? RecorderState.Recording : RecorderState.Stopped;
    internal bool IsDisposed { get; private set; }

    /// <summary>Seconds of game from one frame to the next.</summary>
    private double FrameSeconds => (double)_step * Settings.StepInterval;

    /// <summary>The oldest moment it still has, in seconds since <see cref="Start"/>.</summary>
    public double Begin => _log.Empty ? 0 : _log.First * FrameSeconds;
    /// <summary>The newest moment, in seconds since <see cref="Start"/>. After <see cref="Resume"/> it is where the game went on.</summary>
    public double End => _log.Empty ? 0 : _log.Last * FrameSeconds;
    /// <summary>Seconds of game it has.</summary>
    public double Duration => End - Begin;
    /// <summary>The moment that is shown while rewinding, between <see cref="Begin"/> and <see cref="End"/>; otherwise <see cref="End"/>.</summary>
    public double Cursor => _present is null ? End : _cursor;
    public long Frames => _log.Count;
    /// <summary>The memory the recording takes now.</summary>
    public long Bytes => _log.Bytes;

    /// <summary>
    /// How fast the shown moment moves while rewinding, in seconds of game per second: -1 runs back at the speed it
    /// happened, 0 stands still and 1 runs forward again. It does not depend on <c>App.Time.Scale</c>.
    /// </summary>
    public float Speed
    {
        get => _speed;
        set => _speed = float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>The game stopped to show the past.</summary>
    public event Action? RewindStarted;
    /// <summary>The shown moment ran into the oldest one, and waits there.</summary>
    public event Action? BeginReached;
    /// <summary>The shown moment ran forward into the newest one, and waits there.</summary>
    public event Action? EndReached;
    /// <summary>The game goes on; the argument is how many seconds were taken back, 0 after <see cref="Cancel"/>.</summary>
    public event Action<double>? Resumed;

    /// <summary>Seconds of the scripts' clock from its oldest moment to now.</summary>
    internal double Reach => _log.Empty ? 0 : Duration + 1;

    /// <summary>
    /// Forgets what it has and records from the next fixed step on.
    /// </summary>
    /// <param name="nodes">The nodes to record with everything below them; none records the whole scene, with what spawns later.</param>
    public void Start(params Node[] nodes)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentNullException.ThrowIfNull(nodes);
        if (nodes.FirstOrDefault(node => !_host.InScene(node)) is { } stranger)
            throw new ArgumentException($"'{stranger.Name}' is not in the scene of this recorder.", nameof(nodes));
        Cancel();
        _stage = new(_host.App, _host.Scene, _host) { Roots = nodes.Length == 0 || nodes.Contains(_host.Scene.Root) ? null : [.. nodes] };
        _log.Clear();
        (_recording, _untilNext, _skew) = (true, 0, _host.Scheduler.Clock);
    }

    /// <summary>Records nothing more and keeps what it has, for <see cref="Capture"/> and <see cref="Rewind"/>. A rewind ends as with <see cref="Cancel"/>.</summary>
    public void Stop()
    {
        Cancel();
        _recording = false;
    }

    /// <summary>Forgets what it has. It goes on recording if it was.</summary>
    public void Clear()
    {
        Cancel();
        _log.Clear();
    }

    internal void Step(float seconds)
    {
        if (!_recording || _present is not null || _untilNext-- > 0) return;
        if (_log.Empty) _step = seconds;
        _untilNext = Settings.StepInterval - 1;
        var layout = Take();
        _log.Append(layout, _state.Words, _log.Empty ? 0 : _log.Last + 1, Scene());
        _log.Trim(Settings.Budget, (long)Math.Ceiling(Settings.Seconds / FrameSeconds) + 1);
    }

    /// <summary>What belongs to no node goes back only with all of them.</summary>
    private SceneMoment? Scene() => _stage.Roots is null ? SceneMoment.Of(_host.App) : null;

    private StateLayout Take() => _stage.Take(_state, state =>
    {
        state.Write(_host.Scheduler.Clock - _skew);
        state.Write(_host.Scene.TileSeconds);
        state.Write(_host.Scene.Timeline?.Cursor ?? -1);
        state.Write(_host.Scene.Timeline?.Playing ?? false);
    });

    /// <summary>
    /// Stops the game and runs the shown moment back from the present, at <paramref name="speed"/> times the speed it
    /// happened. While it runs back already, this only changes the speed. Does nothing when nothing is recorded.
    /// </summary>
    public void Rewind(float speed = 1)
    {
        if (!float.IsFinite(speed) || speed < 0) throw new ArgumentOutOfRangeException(nameof(speed), speed, "The speed of a rewind must be zero or a positive number.");
        if (Hold()) _speed = -speed;
    }

    /// <summary>Shows the moment at <paramref name="seconds"/> at once, and stays there when the game was running until now.</summary>
    /// <param name="seconds">Between <see cref="Begin"/> and <see cref="End"/>; what is beyond them shows the nearest.</param>
    public void Seek(double seconds)
    {
        if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        var running = _present is null;
        if (!Hold()) return;
        if (running) _speed = 0;
        _cursor = Math.Clamp(seconds, Begin, End);
        Show();
    }

    private bool Hold()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (_log.Empty) return false;
        if (_present is not null) return true;
        _host.GiveWay(_stage);
        var layout = Take();
        _present = (layout, _state.Words.ToArray(), Scene());
        (_cursor, _waits) = (End, false);
        _host.App.Time.Hold();
        RewindStarted?.Invoke();
        return _present is not null;
    }

    internal void Update(Time time)
    {
        if (_present is null) return;
        _cursor = Math.Clamp(_cursor + (double)time.UnscaledDelta * _speed, Begin, End);
        Show();
        var waits = _speed < 0 ? _cursor <= Begin : _speed > 0 && _cursor >= End;
        if (waits && !_waits) (_speed < 0 ? BeginReached : EndReached)?.Invoke();
        _waits = waits;
    }

    private double CursorFrame => _cursor / FrameSeconds;

    private void Show()
    {
        var moment = new StateMoment(_log, CursorFrame);
        // First, since ground that moves takes along what stands on it.
        _log.SceneAt(moment.Frame)?.Show(_host.App);
        Place(moment.Layout);
        moment.Show(index => Live(moment.Layout.Nodes[index]), _names, StateParts.Shown);
        Clock(moment, restore: false);
    }

    private StateSubject? Live(StateNode node) => node.Live is { } live && live.Id == node.Id ? _stage.Find(live) : null;

    /// <summary>Gives the nodes their parents of that moment, and hides the ones that were not there yet.</summary>
    private void Place(StateLayout layout)
    {
        foreach (var node in layout.Nodes)
            if (node is { Live: { Parent: { } parent } live, Above: { } above } && live.Id == node.Id && parent != above && _host.InScene(live) && _host.InScene(above)
                && above != live && !RecorderHost.IsBelow(above, live)) above.Add(live);
        foreach (var subject in _stage.Subjects)
            if (CameLater(subject.Node, layout) && (subject.Parent is not { } above || layout.Has(above.Node))) subject.Node.Visible = false;
    }

    /// <summary>Whether the game had made a node by the time it stopped, but not by the moment of a layout. What scripts make while it stands still is of now.</summary>
    private bool CameLater(Node node, StateLayout layout) => !layout.Has(node) && _present is { } present && present.Layout.Has(node);

    private void Clock(StateMoment moment, bool restore)
    {
        var state = new RecordReader(moment.Words, 0, moment.Layout.Slots[0].Length, _names);
        var clock = state.ReadDouble();
        _host.Scene.TileSeconds = state.ReadDouble();
        if (_host.Scene.Timeline is { } timeline && state.ReadFloat() is >= 0 and var cursor) timeline.Return(cursor, state.ReadBool());
        if (!restore) return;
        var back = Math.Max(0, _host.Scheduler.Clock - _skew - clock);
        _host.Scheduler.Rewind(back, _stage.Covers);
        _skew += back;
    }

    /// <summary>
    /// Lets the game go on from the moment that is shown, or from the recorded step just before it: bodies get their
    /// velocities back, timers the time they had left, and nodes that came later are destroyed. What was recorded after the
    /// moment is forgotten.
    /// </summary>
    public void Resume()
    {
        if (_present is not { } present) return;
        var back = End - _cursor;
        // Not a hair before the frame that Seek was asked for.
        var frame = Math.Clamp((long)Math.Floor(CursorFrame + 1e-6), _log.First, _log.Last);
        var moment = new StateMoment(_log, frame);
        var scene = _log.SceneAt(frame);
        scene?.Show(_host.App);
        Place(moment.Layout);
        foreach (var node in _stage.Subjects.Select(static subject => subject.Node).Where(node => CameLater(node, moment.Layout)).ToArray())
        {
            if (!_host.InScene(node) || _host.Scene.Breakables.RemoveDebris(node)) continue;
            if (node.Transient) node.Visible = true;
            else _host.App.Destroy(node);
        }
        moment.Show(index => Live(moment.Layout.Nodes[index]), _names, StateParts.Shown);
        moment.Continue(index => Live(moment.Layout.Nodes[index]), _names);
        Clock(moment, restore: true);
        if (scene is not null) _host.App.Story.Continue(scene.Story, present.Scene?.Story);
        _log.Cut(frame);
        Release(back);
    }

    /// <summary>Goes back to the present, as if nothing had been shown.</summary>
    public void Cancel()
    {
        if (_present is not { } present) return;
        var moment = new StateMoment(present.Layout, present.Words);
        present.Scene?.Show(_host.App);
        Place(present.Layout);
        moment.Show(index => Live(present.Layout.Nodes[index]), _names, StateParts.Shown);
        moment.Continue(index => Live(present.Layout.Nodes[index]), _names);
        Clock(moment, restore: false);
        Release(0);
    }

    private void Release(double back)
    {
        (_present, _speed, _untilNext) = (null, 0, 0);
        _host.App.Time.Release();
        Resumed?.Invoke(back);
    }

    /// <summary>
    /// Copies a stretch out, to play with <see cref="AppServices.Replay"/> or to save. It stays as it is while this recorder goes on.
    /// </summary>
    /// <param name="from">Seconds, as <see cref="Begin"/>; null is the oldest moment.</param>
    /// <param name="to">Seconds, as <see cref="End"/>; null is the newest moment.</param>
    /// <param name="nodes">The nodes to copy with everything below them; none copies all it recorded.</param>
    /// <exception cref="InvalidOperationException">Nothing is recorded.</exception>
    /// <exception cref="ArgumentException">The stretch is empty, or none of the nodes was recorded in it.</exception>
    public Recording Capture(double? from = null, double? to = null, params Node[] nodes)
    {
        if (_log.Empty) throw new InvalidOperationException("Nothing is recorded yet.");
        var (first, last) = (Frame(from ?? Begin), Frame(to ?? End));
        if (last <= first) throw new ArgumentException("The stretch to capture is empty.");
        return Recording.Copy(_log, _names, first, last, FrameSeconds, nodes);

        long Frame(double seconds) => double.IsFinite(seconds) ? Math.Clamp((long)Math.Round(seconds / FrameSeconds), _log.First, _log.Last)
            : throw new ArgumentException("A moment must be a finite number of seconds.");
    }

    /// <summary>Ends the rewind when it shows nodes that something else is about to hold.</summary>
    internal void GiveWay(StateStage next)
    {
        if (_present is not null && _stage != next && _stage.Meets(next)) Cancel();
    }

    internal void Close()
    {
        if (_present is not null) _host.App.Time.Release();
        (_present, _recording, IsDisposed) = (null, false, true);
        _log.Clear();
    }

    /// <summary>Ends it and frees its memory. A rewind ends as with <see cref="Cancel"/>.</summary>
    public void Dispose()
    {
        if (IsDisposed) return;
        Cancel();
        Close();
        _host.Forget(this);
    }
}
