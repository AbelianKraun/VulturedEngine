namespace Vultured;

// Several runs, one after another, in the window and on the device of one application. The Sandbox plays the render
// tests this way, since starting the process takes longer than most of them.
public abstract partial class Application
{
    /// <summary>How far the frame being made has come, which decides what an exception in it breaks.</summary>
    private enum FrameStage { None, Update, Collect, Draw }

    private FrameStage _stage;
    private long _previousFrame;
    private double _previousSimulationTime;
    private int _earlierValidationErrors;

    /// <summary>The frame at <see cref="ApplicationOptions.FrameLimit"/> was presented.</summary>
    internal virtual void OnFrameLimit() => Window.Close();

    /// <summary>
    /// A frame threw before anything of it reached the GPU. True goes on with the next frame; false ends the application
    /// with the exception, as one thrown while drawing always does.
    /// </summary>
    internal virtual bool OnFrameFailed(Exception error) => false;

    /// <summary>
    /// Puts back what a new process starts with, before the next run loads its scene: the clock, the input, the window, the
    /// player's options, the GUI and the statistics. The caller has unloaded the last run's scene. The options of the window
    /// and of the device keep the values the application started with.
    /// </summary>
    internal void BeginRun(ApplicationOptions options)
    {
        if (Input is not ScriptedInput input) throw new InvalidOperationException("Only an application with scripted input can start over.");
        _options = _options with
        {
            FrameLimit = options.FrameLimit, ScreenshotPath = options.ScreenshotPath, InputScript = options.InputScript, DebugView = options.DebugView,
        };
        Time.Restart();
        _earlierFrames = 0;
        (_previousFrame, _previousSimulationTime) = (0, 0);
        input.Restart(options.InputScript ?? "");
        _guiDevices.Restart();
        Gui.Restart();
        PlayerOptions.Start(null, null);
        _desktopWindow.Restart();
        Device.Streaming.Api.Reset(_options.Deterministic);
        Renderer.SimulatedSeconds = 0;
        Renderer.ForcedDebugView = options.DebugView;
        Renderer.Timings.Restart();
        _earlierValidationErrors = Device.ValidationErrorCount;
    }

    private string DescribeCamera() => FormattableString.Invariant(
        $"Camera: {Scene.MainCamera.Position:F2} yaw={Scene.MainCamera.Yaw:F3} pitch={Scene.MainCamera.Pitch:F3}");

    /// <summary>Unloads the scene of the run with <paramref name="unload"/> and logs its summary. Returns its validation errors.</summary>
    internal int EndRun(Action unload)
    {
        // Read the camera first: emptying the scene resets it.
        var camera = DescribeCamera();
        unload();
        return FinishRun(camera);
    }

    private int FinishRun(string camera)
    {
        CaptureHost.Finish();
        var errors = Device.ValidationErrorCount - _earlierValidationErrors;
        Log.Info(camera);
        Log.Info($"Last frame: {Renderer.Stats}");
        Log.Info($"Median and 95th percentile in ms:{Environment.NewLine}{Renderer.Timings.Summary()}");
        Log.Info($"Frames: {FramesRun}, validation errors: {errors}");
        return errors;
    }

    private bool SurviveFrame(Exception error)
    {
        var stage = _stage;
        _stage = FrameStage.None;
        // A frame that broke while it was drawn leaves half a command buffer and an image nobody presents.
        if (stage == FrameStage.Draw) return false;
        if (stage == FrameStage.Update) _debugUi?.EndFrame();
        return OnFrameFailed(error);
    }
}
