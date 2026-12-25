namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>
    /// Records the next frame: its passes and draws in order, with the time each pass took on the graphics card. The report
    /// arrives a few frames later, and never when the behaviour that asked is destroyed first, as with <see cref="Delay"/>.
    /// Frames that nobody asks for cost nothing.
    /// </summary>
    /// <example><code>
    /// var frame = await App.CaptureFrame();
    /// foreach (var pass in frame.Passes) Log.Info($"{pass.Name}: {pass.GpuMs:F2} ms, {pass.DrawCalls} draw calls");
    /// </code></example>
    public async Task<FrameReport> CaptureFrame()
    {
        FrameReport? report = null;
        RequestFrame(taken => report = taken);
        await Until(() => report is not null);
        return report!;
    }
}
