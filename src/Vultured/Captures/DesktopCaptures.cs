using System.Collections.Concurrent;

namespace Vultured;

/// <summary>Takes pictures and clips of an application's window, or of the editor's App view.</summary>
internal sealed class DesktopCaptures : ICaptureHost, IDisposable
{
    private readonly Application _application;
    private readonly ConcurrentQueue<Action> _answers = new();
    private readonly List<ClipRecorder> _recorders = [];
    private readonly List<Task> _writing = [];

    public DesktopCaptures(Application application, Func<Silk.NET.Vulkan.Format, Canvas2D> canvas)
    {
        _application = application;
        application.Renderer.CreateShotCanvas = canvas;
    }

    public string Game => _application.Name;

    public (int Width, int Height) Screen
    {
        get
        {
            var size = _application.Canvas.Size * _application.Canvas.Scale;
            return (Math.Max(1, (int)MathF.Round(size.X)), Math.Max(1, (int)MathF.Round(size.Y)));
        }
    }

    public void TakePicture(PictureSettings settings, Texture? logo, string? directory, Action<CaptureResult?, string?> done)
    {
        var (width, height) = settings.IncludeHud ? Screen : settings.Size(Screen.Width, Screen.Height);
        var name = settings.FileName ?? CaptureNames.Now(Game);
        _application.Renderer.TakePicture(new()
        {
            Width = width, Height = height, Supersampled = settings.Supersampled, IncludeHud = settings.IncludeHud,
            Overlay = settings.Frame.Draws ? canvas => PhotoFrameArt.Draw(canvas, canvas.Size, settings.Frame, logo) : null,
            Failed = error => Post(() => done(null, error)),
            Taken = pixels =>
            {
                void Write()
                {
                    try
                    {
                        var rgba = pixels.Span.ToArray();
                        // The picture is opaque; whatever the surface left in alpha is not content.
                        for (var index = 3; index < rgba.Length; index += 4) rgba[index] = 255;
                        var path = CaptureFiles.Free(directory!, name, ".png");
                        PngEncoder.Save(path, pixels.Width, pixels.Height, rgba);
                        var result = new CaptureResult(path, pixels.Width, pixels.Height, new FileInfo(path).Length);
                        Log.Info($"Picture: {path} ({result.Width}x{result.Height})");
                        Post(() => done(result, null));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or OutOfMemoryException)
                    {
                        Post(() => done(null, $"The picture could not be saved: {error.Message}"));
                    }
                    finally { Post(pixels.Release); }
                }

                // A repeatable run hears of the file in the same frame every time.
                if (_application.IsDeterministic) Write();
                else _writing.Add(Task.Run(Write));
            },
        });
    }

    public IClipTake Record(ClipSettings settings, string? directory, double? keep, Action<string> failed)
    {
        var (width, height) = settings.Size(Screen.Width, Screen.Height);
        var recorder = new ClipRecorder(this, _application.Device, settings, width, height, directory!,
            keep, _application.IsDeterministic, settings.Audio, failed);
        _recorders.Add(recorder);
        _application.Renderer.AddSink(recorder);
        if (recorder.Tap is { } tap) _application.Audio.Renderer.AddTap(tap);
        return recorder;
    }

    /// <summary>The recorder takes no more frames.</summary>
    internal void Leave(ClipRecorder recorder)
    {
        _application.Renderer.RemoveSink(recorder);
        if (recorder.Tap is { } tap) _application.Audio.Renderer.RemoveTap(tap);
    }

    /// <summary>The recorder's thread has ended.</summary>
    internal void Retire(ClipRecorder recorder)
    {
        Leave(recorder);
        _recorders.Remove(recorder);
        recorder.Free();
    }

    /// <summary>Runs something on the game's thread. Any thread may call it.</summary>
    internal void Post(Action answer) => _answers.Enqueue(answer);

    /// <summary>Answers what is done, before the scripts run.</summary>
    public void Update(double seconds)
    {
        _writing.RemoveAll(static task => task.IsCompleted);
        while (_answers.TryDequeue(out var answer)) answer();
        foreach (var recorder in _recorders) recorder.Advance(seconds);
    }

    /// <summary>Completes the files under way, at the end of the application or of a session in the editor.</summary>
    public void Finish()
    {
        if (_recorders.Count == 0 && _writing.Count == 0 && _answers.IsEmpty) return;
        _application.Renderer.FlushCaptures();
        Update(0);
        foreach (var recorder in _recorders.ToArray())
        {
            recorder.Complete();
            recorder.Join();
        }
        Task.WaitAll([.. _writing]);
        Update(0);
    }

    public void Dispose() => Finish();
}
