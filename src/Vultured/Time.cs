namespace Vultured;

/// <summary>Frame timing, advanced once per frame by the application.</summary>
public sealed class Time
{
    private float _fpsWindowSeconds;
    private int _fpsWindowFrames;

    /// <summary>Seconds since the previous frame.</summary>
    public float Delta { get; private set; }

    /// <summary>Seconds since the application started running.</summary>
    public double Total { get; private set; }

    /// <summary>Frames presented so far.</summary>
    public long FrameCount { get; private set; }

    /// <summary>Frames per second, averaged over the last half second.</summary>
    public float FramesPerSecond { get; private set; }

    /// <summary>
    /// Longest step a single frame may report. A stall such as loading or dragging the window
    /// would otherwise reach game code as one huge step and make things jump.
    /// </summary>
    public float MaxDelta { get; set; } = 0.1f;

    /// <summary>
    /// When set, every frame lasts exactly this long and <see cref="Total"/> is the presented frame count times it,
    /// whatever the real frame rate. Gives reproducible runs.
    /// </summary>
    public float? FixedStep { get; set; }

    internal void Advance(double deltaSeconds)
    {
        if (FixedStep is { } step)
        {
            Delta = step;
            Total = FrameCount * (double)step;
        }
        else
        {
            deltaSeconds = Math.Min(deltaSeconds, MaxDelta);
            Delta = (float)deltaSeconds;
            Total += deltaSeconds;
        }

        _fpsWindowSeconds += Delta;
        _fpsWindowFrames++;
        if (_fpsWindowSeconds >= 0.5f)
        {
            FramesPerSecond = _fpsWindowFrames / _fpsWindowSeconds;
            _fpsWindowSeconds = 0;
            _fpsWindowFrames = 0;
        }
    }

    internal void CountFrame() => FrameCount++;
}
