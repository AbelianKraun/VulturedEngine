using Silk.NET.Input;

namespace Vultured;

/// <summary>How <see cref="PlaySession.Record"/> records.</summary>
public sealed record SessionSettings
{
    /// <summary>
    /// A file on the disk that gets every frame before the game runs it, so a crash leaves a recording up to the crash. Without
    /// one the recording stays in memory. The browser has no files and ignores it. When the disk is full, the recording ends and
    /// the game goes on.
    /// </summary>
    public string? File { get; init; }
    /// <summary>Starts the scene over as the game begins it, instead of with the state of this moment.</summary>
    public bool FromStart { get; init; }
    /// <summary>Frames between two checksums. 1 finds the exact frame in which a replay goes another way; a larger number costs less.</summary>
    public int CheckInterval { get; init; } = 1;
    /// <summary>
    /// The nodes the checksums cover, with everything below them. Empty for all nodes of the running scenes. The replay finds them
    /// by their <see cref="Node.Id"/>, so a node that a script makes needs one that is the same each time.
    /// </summary>
    public IReadOnlyList<Node> Check { get; init; } = [];
    /// <summary>The most memory a recording without a file takes. It ends there.</summary>
    public int MaxBytes { get; init; } = 64 << 20;

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(CheckInterval, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxBytes, 1024);
        ArgumentNullException.ThrowIfNull(Check);
    }
}

/// <summary>The first frame of a replay after which the game was not as in the recording.</summary>
/// <param name="Frame">Its number, from 1.</param>
/// <param name="Seconds">When it was, from the start of the recording.</param>
/// <param name="Recorded">The checksum in the recording.</param>
/// <param name="Replayed">The checksum now.</param>
public sealed record SessionDivergence(long Frame, double Seconds, int Recorded, int Replayed)
{
    /// <summary>The name of the first node that stands elsewhere, known up to a second later. Null when the positions agree.</summary>
    public string? Node { get; init; }
    public System.Numerics.Vector3? RecordedPosition { get; init; }
    public System.Numerics.Vector3? Position { get; init; }
    /// <summary>What was changed in the editor during the replay, when that is the reason. The checksums are 0 then.</summary>
    public string? Change { get; init; }

    public override string ToString() => FormattableString.Invariant($"frame {Frame} ({Seconds:0.000} s)")
        + (Change is null ? "" : $", where the editor changed the game: {Change}")
        + (Node is null ? "" : FormattableString.Invariant($", node '{Node}' at {Position:0.####} instead of {RecordedPosition:0.####}"));
}

/// <summary>How a replay ended.</summary>
/// <param name="Finished">Whether it came to the end of the recording.</param>
/// <param name="Divergence">The first frame that went another way, or null when every checksum agreed.</param>
public sealed record SessionResult(bool Finished, double Seconds, long Frames, SessionDivergence? Divergence)
{
    /// <summary>The replay did exactly what the recording has, to its end.</summary>
    public bool Matches => Finished && Divergence is null;
}

public enum PlaySessionState { Idle, Recording, Replaying }

/// <summary>What runs the scenes of a session, as <see cref="PlaySession"/> needs it.</summary>
internal interface ISessionStage
{
    /// <summary>The devices of whoever plays.</summary>
    IInputContext Devices { get; }
    ISaveStorage Saves { get; }
    /// <summary>The services of the running scenes, the active one first.</summary>
    IReadOnlyList<AppServices> Scenes { get; }
    /// <summary>What the running game would start with.</summary>
    SessionStart Describe();
    /// <summary>A save of everything in the running scenes, or null for a host whose scenes can only start from their beginning.</summary>
    string? CaptureState();
    /// <summary>Ends the running game and starts it over between two frames, with the devices, the saves and the answers of the session's tape.</summary>
    void Restart(SessionStart start);
}

/// <summary>
/// Records what a player does and plays it again, as <c>App.Session</c>. A recording holds the input, the length of every
/// frame, the seed of <see cref="AppServices.Random"/> and what the game read from its saves; the game itself makes
/// everything else happen again. So both begin by starting the scene over, and the behaviours with it: one that wants to
/// know looks at <see cref="State"/> in its Start.
/// </summary>
public sealed class PlaySession
{
    private readonly ScriptEvent<SessionResult> _ended = new();
    private readonly ScriptEvent<SessionDivergence> _diverged = new();
    private Action? _pending;
    private InputMirror? _mirror;
    private MemoryStream? _memory;
    private FileStream? _file;
    private Random? _random;
    private (double At, string? File)? _branch;
    /// <summary>What is left of an older recording, which plays this one in place of a player.</summary>
    private SessionReader? _source;
    private bool _resumed;
    /// <summary>The recording was changed from outside, which was said.</summary>
    private bool _touched;
    /// <summary>The scripts of the game before this one hear that they end.</summary>
    private bool _ending;

    internal PlaySession() { }

    /// <summary>What runs the game, or null for a host that cannot start it over.</summary>
    internal ISessionStage? Stage { get; set; }
    internal SessionTape? Tape { get; private set; }
    /// <summary>The devices the game reads since its last start with a tape, or null while it reads the real ones.</summary>
    internal ScriptedInput? Input { get; private set; }

    public PlaySessionState State => Tape switch
    {
        SessionWriter => PlaySessionState.Recording,
        SessionReader => PlaySessionState.Replaying,
        _ => PlaySessionState.Idle,
    };

    /// <summary>Real seconds of the recording or replay so far.</summary>
    public double Seconds => Tape?.Seconds ?? 0;
    /// <summary>Its frames so far.</summary>
    public long Frame => Tape?.Frame ?? 0;
    /// <summary>The recording made or played last.</summary>
    public SessionRecording? Last { get; private set; }
    /// <summary>The first frame of the running or last replay that went another way than the recording, or null.</summary>
    public SessionDivergence? Divergence { get; private set; }
    /// <summary>How the last replay ended, or null before one did.</summary>
    public SessionResult? Result { get; private set; }

    /// <summary>A replay ended. A handler that a behaviour adds goes away with it.</summary>
    public event Action<SessionResult> Ended { add => _ended.Add(value); remove => _ended.Remove(value); }
    /// <summary>A replay went another way than its recording, for the first time.</summary>
    public event Action<SessionDivergence> Diverged { add => _diverged.Add(value); remove => _diverged.Remove(value); }

    /// <summary>A recording ended, whoever ended it.</summary>
    internal event Action<SessionRecording>? Recorded;
    /// <summary>The first moment at which a trimmed recording stood noticeably elsewhere than the one it comes from, or null.</summary>
    internal SessionDivergence? Drift { get; private set; }
    /// <summary>This frame is the first after a pause, and what happened on the devices meanwhile was not for the game.</summary>
    internal bool Resumed { get; private set; }

    /// <summary>The seed of <see cref="Random"/>.</summary>
    internal int Seed { get; set; } = Environment.TickCount;
    internal Random Random => _random ??= new(Seed);

    /// <summary>
    /// Records from the next frame on. The scenes start over with the state of this moment, as a save of every node would
    /// bring it back: what a behaviour keeps to itself comes along only if it is <see cref="ISaveable"/>. A recording that
    /// runs already ends.
    /// </summary>
    /// <exception cref="InvalidOperationException">Nothing here can start the game over.</exception>
    /// <exception cref="IOException"><see cref="SessionSettings.File"/> cannot be written.</exception>
    /// <exception cref="UnauthorizedAccessException"><see cref="SessionSettings.File"/> cannot be written.</exception>
    public void Record(SessionSettings? settings = null)
    {
        settings ??= new();
        settings.Validate();
        var stage = Host;
        if (_ending) return;
        if (settings.File is { } file && !OperatingSystem.IsBrowser()) Probe(file);
        _pending = () =>
        {
            var state = settings.FromStart ? null : stage.CaptureState();
            Stop();
            var start = stage.Describe() with
            {
                State = state, CheckInterval = settings.CheckInterval, Checked = [.. settings.Check.Select(node => node.Id)],
            };
            BeginRecording(start, settings.File, settings.MaxBytes);
            stage.Restart(start);
        };
    }

    /// <summary>Tells the caller now, and not the frame that starts over, when a file cannot be written.</summary>
    private void Probe(string file)
    {
        file = Path.GetFullPath(file);
        // The recording that runs into this file ends before the next one begins.
        if (string.Equals(_file?.Name, file, StringComparison.OrdinalIgnoreCase)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var isNew = !File.Exists(file);
        using (new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read)) { }
        if (isNew) File.Delete(file);
    }

    /// <summary>
    /// Plays a recording from its start. The game reads the recorded input and saves until the end, and the player's again
    /// after it. The player's own save files stay as they are, also after the end: a save fails there until the game starts over.
    /// </summary>
    /// <param name="startAt">Runs through the first seconds as fast as the computer can.</param>
    /// <exception cref="InvalidOperationException">Nothing here can start the game over.</exception>
    public void Replay(SessionRecording recording, double startAt = 0)
    {
        ArgumentNullException.ThrowIfNull(recording);
        ArgumentOutOfRangeException.ThrowIfNegative(startAt);
        var stage = Host;
        if (_ending) return;
        _pending = () =>
        {
            Stop();
            BeginReplay(recording, startAt);
            stage.Restart(recording.Start);
        };
    }

    /// <summary>Ends the recording, and returns it, or the replay, which returns null. The game goes on with the player's input.</summary>
    public SessionRecording? Stop()
    {
        if (_ending) return null;
        _pending = null;
        switch (Tape)
        {
            case SessionWriter writer:
                writer.Dispose();
                Tape = null;
                _source = null;
                AttachPlayer();
                if (Take() is not { } recording) return null;
                Last = recording;
                Log.Info(FormattableString.Invariant($"Session recorded: {Last.Duration:0.00} s, {Last.Frames} frames, {Last.Bytes / 1024.0:0.0} KB"));
                Recorded?.Invoke(Last);
                return Last;
            case SessionReader:
                EndReplay(finished: false);
                break;
        }
        return null;
    }

    /// <summary>Names this moment in the recording, such as "the door is stuck".</summary>
    public void Mark(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (!_ending) (Tape as SessionWriter)?.Mark(text);
    }

    private ISessionStage Host => Stage ?? throw new InvalidOperationException("Sessions need a player that can start the game over.");

    // For the host

    /// <summary>
    /// Ends the game that ran before a session, in <see cref="ISessionStage.Restart"/>. What its scripts ask of the session on their
    /// way out would change the one that begins, and does nothing.
    /// </summary>
    internal void EndGame(Action end)
    {
        _ending = true;
        try { end(); }
        finally { _ending = false; }
        // Its last random numbers are not those of the new game.
        _random = null;
    }

    /// <summary>Whether the replay still runs to where the viewer wants to start.</summary>
    internal bool Skipping => Tape is SessionReader && Seconds < (_branch?.At ?? StartAt);
    internal double StartAt { get; set; }

    /// <summary>Begins to record a game that the host starts right after.</summary>
    internal void BeginRecording(SessionStart start, string? file, int maxBytes = 0)
    {
        var source = _source;
        var storage = source?.Storage;
        Stream to;
        if (file is not null && !OperatingSystem.IsBrowser())
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            // Nothing waits in this process for a frame that may crash it.
            to = _file = new FileStream(file, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, bufferSize: 0);
        }
        else to = _memory = new MemoryStream();
        Input = NewDevices();
        if (source is not null)
        {
            foreach (var step in source.Input.Held()) Input.Do(step);
            source.Move = Input.Apply;
        }
        var stage = Host;
#if VULTURED_BROWSER
        if (source is null)
            foreach (var step in ((ScriptedInput)stage.Devices).Held()) Input.Do(step);
#endif
        Tape = new SessionWriter(start, Input, to, _file is null ? maxBytes : 0,
            record => storage is null ? new(stage.Saves, record) : new(storage, record));
        (Seed, _random, Divergence, _touched) = (start.Seed, null, null, false);
        if (source is null) AttachPlayer();
    }

    /// <summary>The editor changed the running game, which no recording holds. A replay goes another way from here.</summary>
    internal void Touch(string change)
    {
        if (Tape is SessionReader reader) reader.Touch(change);
        else if (Tape is SessionWriter && !_touched)
        {
            _touched = true;
            Log.Warning($"The recording does not hold what the editor changes, so its replay will go another way: {change}.");
        }
    }

    /// <summary>Begins to replay in a game that the host starts right after.</summary>
    internal void BeginReplay(SessionRecording recording, double startAt = 0)
    {
        _mirror?.Dispose();
        _mirror = null;
        Input = NewDevices();
        (Last, Divergence, Result, StartAt) = (recording, null, null, startAt);
        (Seed, _random) = (recording.Seed, null);
        if (recording.Platform != Platform)
            Log.Warning($"The session was recorded on {recording.Platform}. Here, on {Platform}, physics may take another course.");
        Tape = new SessionReader(recording, Input, divergence =>
        {
            Divergence = divergence;
            Log.Warning($"The replay goes another way than the recording from {divergence}.");
            _diverged.Raise(divergence);
        });
    }

    /// <summary>
    /// Replays to <paramref name="at"/> and records from there on: the state of that moment, then the rest of the input. It
    /// makes a short recording out of the end of a long one.
    /// </summary>
    internal void Trim(SessionRecording recording, double at, string? file)
    {
        var stage = Host;
        _pending = () =>
        {
            Stop();
            BeginTrim(recording, at, file);
            stage.Restart(recording.Start);
        };
    }

    /// <summary>Begins <see cref="Trim"/> in a game that the host starts right after.</summary>
    internal void BeginTrim(SessionRecording recording, double at, string? file)
    {
        BeginReplay(recording);
        (_branch, Drift) = ((at, file), null);
    }

    private static ScriptedInput NewDevices() =>
#if VULTURED_BROWSER
        new();
#else
        new("", null, reportGamepad: false);
#endif

    internal static string Platform => OperatingSystem.IsBrowser() ? "Browser"
        : $"{(OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : OperatingSystem.IsAndroid() ? "Android" : "Linux")} {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}";

    private void AttachPlayer()
    {
        if (Input is null || Stage is null) return;
        Input.Locked = false;
        _mirror?.Dispose();
#if VULTURED_BROWSER
        _mirror = null;
#else
        _mirror = new(Stage.Devices, Input);
#endif
    }

    /// <summary>Starts the game over if somebody asked for it. The host calls it between two frames, where it can.</summary>
    internal void Prepare()
    {
        if (_branch is { } branch && Tape is SessionReader reader && Seconds >= branch.At)
        {
            var stage = Host;
            reader.EndFrame(stage.Scenes);
            var start = reader.Start with { State = stage.CaptureState(), Seed = Random.Next(), Width = reader.Width, Height = reader.Height, Created = reader.Now };
            (_branch, _source, Tape) = (null, reader, null);
            BeginRecording(start, branch.File);
            stage.Restart(start);
        }
        if (_pending is not { } pending) return;
        _pending = null;
        pending();
    }

    /// <summary>
    /// Begins a frame of the game: hands it the input since the last one and returns how long it lasts. Null when a replay
    /// has come to its end, so that this frame is the player's.
    /// </summary>
    internal double? BeginFrame(double delta, SessionBlocks blocks, int width, int height)
    {
        Tape?.EndFrame(Host.Scenes);
        Resumed = false;
        switch (Tape)
        {
            case SessionReader reader:
                if (reader.BeginFrame() is { } recorded)
                {
                    Resumed = reader.Resumed;
                    Divergence = reader.Divergence;
                    return recorded;
                }
                EndReplay(finished: true);
                return null;
            case SessionWriter writer:
                if (_source is { } source)
                {
                    Drift ??= source.Drift(Host.Scenes);
                    if (source.BeginFrame() is { } next)
                    {
                        delta = next;
                        (blocks, width, height) = (source.Blocks, source.Width, source.Height);
                        _resumed |= source.Resumed;
                    }
                    else
                    {
                        Stop();
                        return null;
                    }
                }
                _mirror?.Flush();
                delta = writer.BeginFrame(delta, blocks, width, height, _resumed);
                (Resumed, _resumed) = (_resumed, false);
                if (writer.Error is { } error) Log.Error($"The session recording ends here, because its file cannot be written. {error}");
                else if (writer.Full) Log.Warning("The session recording has reached its size limit and ends here. Record into a file for a longer one.");
                else return delta;
                Stop();
                return delta;
            default:
                _mirror?.Flush();
                (Resumed, _resumed) = (_resumed, false);
                return delta;
        }
    }

    /// <summary>The game stands still in a pause of the editor, so what happens on the devices is not for it.</summary>
    internal void Pause()
    {
        _mirror?.Discard();
        _resumed = true;
    }

    /// <summary>The host's own answer, or that of the replay.</summary>
    internal bool Decide(SessionDecision decision, bool live) => Tape?.Decide(decision, live) ?? live;

    internal bool Blocks(SessionBlocks what, bool live) => Tape?.Blocks.HasFlag(what) ?? live;

    private void EndReplay(bool finished)
    {
        var reader = (SessionReader)Tape!;
        Tape = null;
        reader.Storage.Close();
        _branch = null;
        Divergence = reader.Divergence;
        Result = new(finished, reader.Seconds, reader.Frame, Divergence);
        Input!.Locked = false;
#if VULTURED_BROWSER
        // The page moves these devices itself, and presses again what is held.
        Input.ResetPointerAndKeys();
        foreach (var pad in Input.Gamepads.ToArray()) Input.DisconnectGamepad(pad.Index);
#endif
        AttachPlayer();
        var end = reader.Recording.IsComplete ? "" : " The recording breaks off there: the game crashed or was ended.";
        if (finished) Log.Info(FormattableString.Invariant($"Session replayed: {reader.Seconds:0.00} s, {reader.Frame} frames, ")
            + (Divergence is null ? "the same as the recording." : $"another way from {Divergence}.") + end);
        _ended.Raise(Result);
    }

    /// <summary>What was recorded, or null when the disk gave up before a recording could be read back.</summary>
    private SessionRecording? Take()
    {
        using var stream = (Stream?)_file ?? _memory!;
        (_file, _memory) = (null, null);
        try
        {
            stream.Position = 0;
            return SessionRecording.Load(stream);
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            Log.Error($"The session recording cannot be read back. {error.Message}");
            return null;
        }
    }

    /// <summary>The running game threw <paramref name="error"/> and ends.</summary>
    internal void Fail(Exception error) => Tape?.Fail(error.GetBaseException().ToString());

    /// <summary>The host ends the game, and the next one reads the real devices.</summary>
    internal void Leave()
    {
        Stop();
        _mirror?.Dispose();
        (_mirror, Input) = (null, null);
    }
}
