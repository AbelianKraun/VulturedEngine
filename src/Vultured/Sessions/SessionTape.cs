namespace Vultured;

/// <summary>A session being recorded or played again: the frames, and every answer in them that does not come from the game itself.</summary>
internal abstract class SessionTape : IDisposable
{
    /// <summary>Frames between two samples of where the nodes are.</summary>
    protected const int SampleFrames = 60;

    protected SessionTape(SessionStart start, ScriptedInput input)
    {
        (Start, Input) = (start, input);
        (Width, Height) = (start.Width, start.Height);
        State = new(start.Checked);
    }

    public SessionStart Start { get; }
    /// <summary>The devices the game reads.</summary>
    public ScriptedInput Input { get; }
    public abstract SessionStorage Storage { get; }
    protected SessionSum State { get; }

    /// <summary>What the host keeps from the game in this frame.</summary>
    public SessionBlocks Blocks { get; protected set; }
    /// <summary>The size of the picture in units of the window.</summary>
    public int Width { get; protected set; }
    public int Height { get; protected set; }
    /// <summary>This frame is the first after a pause.</summary>
    public bool Resumed { get; protected set; }
    /// <summary>Real seconds of the frames so far.</summary>
    public double Seconds { get; protected set; }
    public long Frame { get; protected set; }
    /// <summary>The time the game sees, which a replay repeats.</summary>
    public DateTimeOffset Now => Start.Created.AddSeconds(Seconds);

    /// <summary>
    /// The answer to a question that this computer and not the game decides. <paramref name="live"/> is what it says now; a
    /// replay answers what the recording has.
    /// </summary>
    public abstract bool Decide(SessionDecision decision, bool live);

    /// <summary>After everything a frame does, with the scenes that run.</summary>
    public abstract void EndFrame(IReadOnlyList<AppServices> scenes);

    /// <summary>A script threw, which ends the game.</summary>
    public virtual void Fail(string error) { }

    protected bool ChecksNow => Frame > 0 && Frame % Start.CheckInterval == 0;
    protected bool SamplesNow => ChecksNow && Frame / Start.CheckInterval % Math.Max(1, SampleFrames / Start.CheckInterval) == 0;

    public virtual void Dispose() { }
}

/// <summary>Writes a session. Each frame is with the system before the game runs it, so a crash in it leaves it in the file.</summary>
internal sealed class SessionWriter : SessionTape
{
    private readonly Stream _to;
    private readonly int _limit;
    private readonly SessionBuffer _buffer = new();
    /// <summary>What the devices did since the last frame began.</summary>
    private readonly SessionBuffer _steps = new();
    private bool _closed;

    /// <param name="limit">The most bytes, or 0 for no limit.</param>
    /// <param name="saves">The storage of the game's saves, given what records its first readings.</param>
    public SessionWriter(SessionStart start, ScriptedInput input, Stream to, int limit, Func<Action<SessionRecord>, SessionStorage> saves) : base(start, input)
    {
        (_to, _limit) = (to, limit);
        Storage = saves(Add);
        Put(SessionRecording.WriteStart(start));
        foreach (var step in input.Held()) _steps.Add(new SessionRecord.Input(step));
        input.Stepped = step => _steps.Add(new SessionRecord.Input(step));
    }

    public override SessionStorage Storage { get; }
    /// <summary>The recording has reached its limit.</summary>
    public bool Full { get; private set; }
    /// <summary>Why the recording cannot be written any more, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>Begins a frame and returns its length as the recording has it, which the game must use.</summary>
    public double BeginFrame(double delta, SessionBlocks blocks, int width, int height, bool resumed)
    {
        _buffer.Raw(_steps.Bytes);
        _steps.Clear();
        if (blocks != Blocks) Add(new SessionRecord.Blocked(Blocks = blocks));
        if ((width, height) != (Width, Height)) Add(new SessionRecord.Size(Width = width, Height = height));
        if (Resumed = resumed) Add(new SessionRecord.Resumed());
        var microseconds = double.IsFinite(delta) ? (int)Math.Round(Math.Clamp(delta, 0, 60) * 1e6) : 0;
        Add(new SessionRecord.Frame(microseconds));
        Flush();
        Frame++;
        Seconds += microseconds * 1e-6;
        return microseconds * 1e-6;
    }

    public override bool Decide(SessionDecision decision, bool live)
    {
        if (live) Add(new SessionRecord.Decided(decision));
        return live;
    }

    public override void EndFrame(IReadOnlyList<AppServices> scenes)
    {
        if (!ChecksNow) return;
        Add(new SessionRecord.Check(State.Sum(scenes)));
        if (SamplesNow) Add(State.Sample());
    }

    public void Mark(string text)
    {
        Add(new SessionRecord.Mark(text));
        Flush();
    }

    public override void Fail(string error)
    {
        Add(new SessionRecord.Failure(error));
        Flush();
    }

    private void Add(SessionRecord record)
    {
        if (!_closed) _buffer.Add(record);
    }

    private void Flush()
    {
        if (_closed || Error is not null) return;
        if (_limit > 0 && _to.Position + _buffer.Count > _limit)
        {
            Full = true;
            return;
        }
        Put(_buffer.Bytes);
        _buffer.Clear();
    }

    /// <summary>A full disk must not end the game that is recorded.</summary>
    private void Put(ReadOnlySpan<byte> bytes)
    {
        if (Error is not null) return;
        try
        {
            _to.Write(bytes);
            _to.Flush();
        }
        catch (IOException error) { Error = error.Message; }
    }

    public override void Dispose()
    {
        if (_closed) return;
        Input.Stepped = null;
        if (Full) _buffer.Clear();
        Add(new SessionRecord.End());
        Put(_buffer.Bytes);
        _closed = true;
    }
}

/// <summary>Plays a session: moves the devices as the recording has it and compares the checksums.</summary>
internal sealed class SessionReader : SessionTape
{
    private readonly SessionCursor _entries;
    private readonly Action<SessionDivergence> _diverged;
    /// <summary>A checked node that is missing was named.</summary>
    private bool _named;

    public SessionReader(SessionRecording recording, ScriptedInput input, Action<SessionDivergence> diverged) : base(recording.Start, input)
    {
        Recording = recording;
        _entries = recording.Entries();
        _diverged = diverged;
        Storage = new(recording);
        input.Locked = true;
        Move = input.Do;
    }

    public SessionRecording Recording { get; }
    /// <summary>Moves the devices. A new recording made from this one has others.</summary>
    public Action<InputStep> Move { get; set; }
    public override SessionStorage Storage { get; }
    /// <summary>The first frame that did not do the same, or null.</summary>
    public SessionDivergence? Divergence { get; private set; }

    /// <summary>Someone changed the game from outside, so it is not the recorded one from here on.</summary>
    public void Touch(string change)
    {
        if (Divergence is not null) return;
        Divergence = new(Frame, Seconds, 0, 0) { Change = change };
        _diverged(Divergence);
    }

    /// <summary>Does what the player did before the next frame and returns its length, or null at the end of the recording.</summary>
    public double? BeginFrame()
    {
        Resumed = false;
        while (_entries.Next() is { } entry)
            switch (entry)
            {
                case SessionRecord.Input input: Move(input.Step); break;
                case SessionRecord.Blocked blocked: Blocks = blocked.Blocks; break;
                case SessionRecord.Size size: (Width, Height) = (size.Width, size.Height); break;
                case SessionRecord.Resumed: Resumed = true; break;
                case SessionRecord.Frame frame:
                    Frame++;
                    Seconds += frame.Microseconds * 1e-6;
                    return frame.Microseconds * 1e-6;
            }
        return null;
    }

    public override bool Decide(SessionDecision decision, bool live)
    {
        SkipNotes();
        if (_entries.Peek() is not SessionRecord.Decided next || next.Decision != decision) return false;
        _entries.Next();
        return true;
    }

    /// <summary>What the game read or marked stands where it did so, which means nothing here.</summary>
    private void SkipNotes()
    {
        while (_entries.Peek() is SessionRecord.Saved or SessionRecord.SavedNames or SessionRecord.Mark) _entries.Next();
    }

    public override void EndFrame(IReadOnlyList<AppServices> scenes)
    {
        SkipNotes();
        // A game that took another course left answers behind.
        while (_entries.Peek() is SessionRecord.Decided) _entries.Next();
        SkipNotes();
        if (_entries.Peek() is not SessionRecord.Check check) return;
        _entries.Next();
        var sum = State.Sum(scenes);
        if (!_named && State.Missing is { } missing)
        {
            _named = true;
            Log.Warning($"The recording checks the node {missing}, which is not here. A node that a script makes needs an Id of its own that is the same each time.");
        }
        if (Divergence is null && sum != check.Sum)
        {
            Divergence = new(Frame, Seconds, check.Sum, sum);
            _diverged(Divergence);
        }
        if (_entries.Peek() is not SessionRecord.Sample sample) return;
        _entries.Next();
        if (Divergence is not { Node: null, Change: null } first || State.Compare(sample) is not { } other) return;
        Divergence = Name(first, other);
    }

    /// <summary>For a game that goes on from a save of this recording, and so close to it but not bit for bit: the first node that is off by more than eyes forgive.</summary>
    public SessionDivergence? Drift(IReadOnlyList<AppServices> scenes)
    {
        const float visible = 0.05f;
        SkipNotes();
        while (_entries.Peek() is SessionRecord.Decided or SessionRecord.Check) _entries.Next();
        if (_entries.Peek() is not SessionRecord.Sample sample) return null;
        _entries.Next();
        var sum = State.Sum(scenes);
        return State.Compare(sample, visible) is { } other ? Name(new(Frame, Seconds, 0, sum), other) : null;
    }

    private static SessionDivergence Name(SessionDivergence first, (Node Node, System.Numerics.Vector3 Recorded) other) =>
        first with { Node = other.Node.Name, RecordedPosition = other.Recorded, Position = other.Node.Transform.Position };
}
