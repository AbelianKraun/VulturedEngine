namespace Vultured;

/// <summary>
/// The game clock, advanced once per frame by the application; scripts reach it as <see cref="AppServices.Time"/>. Everything
/// the engine simulates reads <see cref="Delta"/> and <see cref="Total"/>, which <see cref="Scale"/> slows down or stops.
/// </summary>
public sealed class Time
{
    private readonly Time? _game;
    private float _scale = 1;
    private bool _scaled;
    private int _holds;

    public Time() { }

    /// <summary>The clock a FixedUpdate receives: it counts fixed steps, and its scale is that of <paramref name="game"/>.</summary>
    internal Time(Time? game) => _game = game;

    private float _fpsWindowSeconds;
    private int _fpsWindowFrames;

    /// <summary>Game seconds since the previous frame: <see cref="UnscaledDelta"/> times <see cref="Scale"/>. In FixedUpdate, the length of the step.</summary>
    public float Delta { get; private set; }

    /// <summary>Game seconds since the application started running, which slow down and stop with <see cref="Scale"/>.</summary>
    public double Total { get; private set; }

    /// <summary>Seconds since the previous frame whatever the <see cref="Scale"/>, for menus and cameras that move while the game is paused.</summary>
    public float UnscaledDelta { get; private set; }

    /// <summary>Seconds since the application started running, whatever the <see cref="Scale"/>.</summary>
    public double UnscaledTotal { get; private set; }

    /// <summary>
    /// How fast game time runs: 1 is normal, 0.25 slow motion, 0 pauses. A change applies from the next frame and stays
    /// across scene loads. It scales physics, FixedUpdate, animation, tweens, particles, trails, water, fluids, cloth,
    /// navigation, weather, the time of day and timers. Scripts' Update and LateUpdate, the GUI, input, sound and video
    /// keep running at normal speed. Physics runs at most 8 steps a frame, so it falls behind at very high scales.
    /// </summary>
    public float Scale
    {
        get => _game?.Scale ?? _scale;
        set
        {
            if (!float.IsFinite(value) || value < 0)
                throw new ArgumentOutOfRangeException(nameof(value), value, "The time scale must be zero or a positive number.");
            if (_game is null) _scale = value;
            else _game.Scale = value;
        }
    }

    /// <summary>
    /// Whether a <see cref="Recorder"/> or a <see cref="Replay"/> shows another moment, so that the game stands still:
    /// <see cref="Delta"/> is 0 as with a <see cref="Scale"/> of 0, and <see cref="UnscaledDelta"/> goes on.
    /// </summary>
    public bool IsHeld => _game?.IsHeld ?? _holds > 0;

    /// <summary>What cameras move by: they go on while a recording is shown, but not while the game is paused.</summary>
    internal float CameraDelta => IsHeld ? UnscaledDelta : Delta;

    internal void Hold()
    {
        _holds++;
        Delta = 0;
    }

    internal void Release() => _holds--;

    /// <summary>Frames presented so far.</summary>
    public long FrameCount { get; private set; }

    /// <summary>Frames per second, averaged over the last half second.</summary>
    public float FramesPerSecond { get; private set; }

    /// <summary>
    /// Longest unscaled step a single frame may report. A stall such as loading or dragging the window
    /// would otherwise reach game code as one huge step and make things jump.
    /// </summary>
    public float MaxDelta { get; set; } = 0.1f;

    /// <summary>
    /// When set, every frame lasts exactly this long before scaling and <see cref="UnscaledTotal"/> is the presented frame count times it,
    /// whatever the real frame rate. Gives reproducible runs.
    /// </summary>
    public float? FixedStep { get; set; }

    internal void Advance(double deltaSeconds)
    {
        var previous = UnscaledTotal;
        if (FixedStep is { } step)
        {
            UnscaledDelta = step;
            UnscaledTotal = FrameCount * (double)step;
        }
        else
        {
            deltaSeconds = Math.Min(deltaSeconds, MaxDelta);
            UnscaledDelta = (float)deltaSeconds;
            UnscaledTotal += deltaSeconds;
        }
        var scale = _holds > 0 ? 0 : _scale;
        Delta = UnscaledDelta * scale;
        // Until the first change of scale both totals are the same number, so reproducible runs stay exact.
        _scaled |= scale != 1;
        Total = _scaled ? Total + (UnscaledTotal - previous) * scale : UnscaledTotal;

        _fpsWindowSeconds += UnscaledDelta;
        _fpsWindowFrames++;
        if (_fpsWindowSeconds >= 0.5f)
        {
            FramesPerSecond = _fpsWindowFrames / _fpsWindowSeconds;
            _fpsWindowSeconds = 0;
            _fpsWindowFrames = 0;
        }
    }

    /// <summary>
    /// Advances the game by exactly <paramref name="gameSeconds"/> whatever the <see cref="Scale"/>, for a host that steps a
    /// paused game. A held clock stays held.
    /// </summary>
    internal void AdvanceGame(float gameSeconds)
    {
        if (_holds > 0)
        {
            Advance(gameSeconds);
            return;
        }
        UnscaledDelta = Delta = gameSeconds;
        UnscaledTotal = FixedStep is { } step ? FrameCount * (double)step : UnscaledTotal + gameSeconds;
        Total += gameSeconds;
        // From here the two totals are different numbers.
        _scaled = true;
    }

    internal void CountFrame() => FrameCount++;

    /// <summary>Counts from zero again at normal speed, as in a new process.</summary>
    internal void Restart()
    {
        (_scale, _scaled) = (1, false);
        (Delta, UnscaledDelta, Total, UnscaledTotal, FrameCount) = (0, 0, 0, 0, 0);
        (FramesPerSecond, _fpsWindowSeconds, _fpsWindowFrames) = (0, 0, 0);
    }

    /// <summary>Advances a FixedUpdate clock by one step.</summary>
    internal void Step(float seconds)
    {
        FrameCount++;
        Delta = UnscaledDelta = seconds;
        Total = UnscaledTotal = FrameCount * (double)seconds;
    }
}
