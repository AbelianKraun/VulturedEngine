using Silk.NET.Vulkan;

namespace Vultured;

// Frame captures. A frame that nobody asked for has no recorder, and its draws go straight to the driver.
public sealed unsafe partial class Renderer
{
    private readonly List<Action<FrameReport>> _frameRequests = [];
    private readonly Queue<FrameInspection> _inspections = [];
    private readonly (FrameRecorder Recorder, Action<FrameReport>[] Taken)?[] _recorded = new (FrameRecorder, Action<FrameReport>[])?[FramesInFlight];
    private FrameRecorder? _recorder;

    /// <summary>Whether a frame capture can read the renderer's images, from <see cref="ApplicationOptions.FrameDebugger"/>.</summary>
    internal bool CanInspectFrames => _gd.Objects.Tracking;

    /// <summary>Records the next frame. <paramref name="taken"/> gets it on the render thread once the graphics card has drawn it.</summary>
    internal void CaptureFrame(Action<FrameReport> taken) => _frameRequests.Add(taken);

    /// <summary>Records the next frame that no other inspection uses, and copies an image out of it.</summary>
    internal void InspectFrame(FrameInspection inspection)
    {
        if (CanInspectFrames) _inspections.Enqueue(inspection);
        else inspection.Failed("The application was started without the frame debugger, so its images cannot be read.");
    }

    /// <summary>Runs before the frame is prepared, so that the recorder learns which node each instance belongs to.</summary>
    private void BeginRecorder(CommandBuffer commands)
    {
        _inspections.TryDequeue(out var inspection);
        _recorder = _frameRequests.Count == 0 && inspection is null ? null : new(_gd, commands, _swapchain.Extent, _pipelineLayout, inspection);
        _profiler.Recorder = _recorder;
    }

    /// <summary>Lets the recorder see what is recorded until the result is disposed.</summary>
    private VulkanHooks.Session? ListenToFrame() => _recorder is { } recorder ? _gd.Hooks.Listen(recorder) : null;

    /// <summary>Runs once the frame is submitted.</summary>
    private void FinishRecorder()
    {
        if (_recorder is not { } recorder) return;
        _recorded[_frameIndex] = (recorder, [.. _frameRequests]);
        _frameRequests.Clear();
        _recorder = null;
        _profiler.Recorder = null;
    }

    /// <summary>Hands out the capture of a frame that the graphics card is done with.</summary>
    private void DeliverFrame(int slot)
    {
        if (_recorded[slot] is not { } recorded) return;
        _recorded[slot] = null;
        using var recorder = recorded.Recorder;
        foreach (var taken in recorded.Taken) taken(recorder.Report);
        recorder.Deliver();
    }

    private void DisposeRecorders()
    {
        foreach (var recorded in _recorded) recorded?.Recorder.Dispose();
        Array.Clear(_recorded);
    }
}
