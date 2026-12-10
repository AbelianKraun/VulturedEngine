namespace Vultured;

/// <summary>One timestamped GPU event in command recording order. A name can occur more than once.</summary>
public readonly record struct GpuEvent(string Name, float StartMs, float DurationMs);

/// <summary>A completed GPU frame, including any gaps and overlapping scopes.</summary>
public sealed record GpuFrame(long Number, float DurationMs, IReadOnlyList<GpuEvent> Events);

/// <summary>Bounded, independent recording of GPU frames. Use on the application thread.</summary>
public sealed class FrameCapture : IDisposable
{
    private FrameTimings? _owner;
    private readonly GpuFrame?[] _frames;
    private int _next;

    internal FrameCapture(FrameTimings owner, int capacity)
    {
        if (capacity is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(capacity));
        _owner = owner;
        _frames = new GpuFrame[capacity];
    }

    public bool Paused { get; set; }
    public int Count { get; private set; }
    public int Capacity => _frames.Length;

    /// <summary>Completed frames from oldest to newest. A retained frame stays valid when the ring wraps.</summary>
    public GpuFrame this[int index] => index < 0 || index >= Count
        ? throw new ArgumentOutOfRangeException(nameof(index))
        : _frames[(_next + Capacity - Count + index) % Capacity]!;

    internal void Record(GpuFrame frame)
    {
        if (Paused) return;
        _frames[_next] = frame;
        _next = (_next + 1) % Capacity;
        Count = Math.Min(Count + 1, Capacity);
    }

    public void Clear()
    {
        Array.Clear(_frames);
        _next = Count = 0;
    }

    public void Dispose()
    {
        _owner?.StopCapture(this);
        _owner = null;
        Clear();
    }
}
