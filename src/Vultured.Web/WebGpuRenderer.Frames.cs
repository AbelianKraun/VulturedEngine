using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

// Frame captures for App.CaptureFrame. The page writes the passes down, because it records them.
internal sealed partial class WebGpuRenderer
{
    private static readonly List<Action<FrameReport>> FrameRequests = [];
    private static (int Width, int Height) _frameSize;

    /// <summary>Captures the frame that begins after the scripts.</summary>
    internal static void RequestFrame(Action<FrameReport> taken)
    {
        FrameRequests.Add(taken);
        CaptureFrame();
    }

    /// <summary>Hands the frame out right after it is submitted.</summary>
    private static void DeliverFrame()
    {
        if (FrameRequests.Count == 0) return;
        FinishFrame();
        var report = WebFrame.Read(TakeFrame(), _frameSize.Width, _frameSize.Height);
        var requests = FrameRequests.ToArray();
        FrameRequests.Clear();
        foreach (var taken in requests) taken(report);
    }

    [JSImport("captureFrame", "vulturedWeb")]
    private static partial void CaptureFrame();
    [JSImport("finishFrame", "vulturedWeb")]
    private static partial void FinishFrame();
    [JSImport("takeFrame", "vulturedWeb")]
    private static partial string TakeFrame();
}
