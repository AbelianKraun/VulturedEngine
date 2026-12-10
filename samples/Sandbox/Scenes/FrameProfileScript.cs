using Vultured;

/// <summary>Keep two completed frames and report the busiest GPU event without stalling the CPU.</summary>
internal sealed class FrameProfileScript : Behaviour
{
    private FrameCapture? _capture;

    public override void Start() => _capture = App.Profiler.Capture(2);

    public override void Update(Time time)
    {
        if (_capture is not { Count: 2 } capture) return;
        var frame = capture[1];
        if (frame.Events.Count > 0)
        {
            var busiest = frame.Events.MaxBy(item => item.DurationMs);
            Log.Info($"Frame debugger: GPU frame {frame.Number}, {frame.Events.Count} events, longest event {busiest.Name}.");
        }
        Stop();
    }

    public override void Stop()
    {
        _capture?.Dispose();
        _capture = null;
    }
}
