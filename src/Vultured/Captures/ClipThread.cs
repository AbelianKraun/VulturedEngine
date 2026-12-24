using System.Diagnostics;

namespace Vultured;

/// <summary>A frame for a clip, in memory that goes back to its owner.</summary>
internal interface IClipFrame
{
    /// <summary>Tightly packed RGBA rows, the top one first.</summary>
    ReadOnlySpan<byte> Span { get; }
    /// <summary>Gives the memory back. Any thread may call it.</summary>
    void Release();
}

/// <summary>What a <see cref="ClipThread"/> records and whom it tells.</summary>
internal sealed record ClipThreadOptions(ClipSettings Settings, int Width, int Height, string Directory, string Name)
{
    /// <summary>Holds only that many last seconds, for <see cref="ClipThread.Save"/>.</summary>
    public double? Keep { get; init; }
    public AudioTap? Tap { get; init; }
    /// <summary>Runs an answer on the game's thread.</summary>
    public required Action<Action> Post { get; init; }
    /// <summary>The recording broke off by itself, with the reason.</summary>
    public required Action<string> Failed { get; init; }
    /// <summary>The thread takes nothing more. Runs on it.</summary>
    public Action? Over { get; init; }
    /// <summary>Frames that found no room.</summary>
    public Func<int> Dropped { get; init; } = static () => 0;
}

/// <summary>Encodes a clip on a thread of its own and answers what is asked of it, in order.</summary>
internal sealed class ClipThread
{
    /// <summary>Seconds the sound may be behind the picture, for the blocks in which the mixer works, before silence fills the gap.</summary>
    private const double SoundSlack = 0.1;

    private abstract record Job;
    private sealed record FrameJob(IClipFrame Pixels, long Index) : Job;
    private sealed record SaveJob(Action<CaptureResult?, string?> Done, string Name) : Job;
    private sealed record EndJob(Action<CaptureResult?, string?>? Done) : Job;

    private readonly ClipThreadOptions _options;
    private readonly ClipSettings _settings;
    private readonly Queue<Job> _jobs = [];
    private readonly Thread _thread;
    private long _last = -1, _encodeTicks, _heard;
    private int _frames;
    private volatile string _encoder = "";
    private volatile bool _over;

    public ClipThread(ClipThreadOptions options)
    {
        (_options, _settings) = (options, options.Settings);
        _thread = new(Run) { IsBackground = true, Name = "Clip encoder", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>What encodes the picture, or empty before the first frame.</summary>
    public string Encoder => _encoder;
    public long EncodeTicks => Volatile.Read(ref _encodeTicks);
    public bool IsOver => _over;

    /// <param name="index">When it shows, in frames of the clip's rate.</param>
    public void Frame(IClipFrame pixels, long index)
    {
        if (!Queue(new FrameJob(pixels, index))) pixels.Release();
    }

    /// <summary>Writes the seconds it holds to a file and goes on. One that fails leaves the recording as it is.</summary>
    public void Save(string name, Action<CaptureResult?, string?> done)
    {
        if (!Queue(new SaveJob(done, name))) done(null, "The recording has ended.");
    }

    /// <param name="done">Hears of the file; null throws the recording away.</param>
    public void End(Action<CaptureResult?, string?>? done)
    {
        if (!Queue(new EndJob(done))) done?.Invoke(null, "The recording has ended.");
    }

    public void Join() => _thread.Join(TimeSpan.FromSeconds(30));

    private bool Queue(Job job)
    {
        lock (_jobs)
        {
            if (_over) return false;
            _jobs.Enqueue(job);
            Monitor.PulseAll(_jobs);
            return true;
        }
    }

    private Job Next()
    {
        lock (_jobs)
        {
            while (_jobs.Count == 0) Monitor.Wait(_jobs);
            return _jobs.Dequeue();
        }
    }

    private void Run()
    {
        IClipWriter? writer = null;
        Action<CaptureResult?, string?>? done = null;
        try
        {
            while (true)
            {
                switch (Next())
                {
                    case FrameJob frame:
                        var began = Stopwatch.GetTimestamp();
                        try
                        {
                            writer ??= Open();
                            Hear(writer, (double)frame.Index / _settings.FrameRate);
                            writer.Video(frame.Pixels.Span, frame.Index);
                        }
                        finally { frame.Pixels.Release(); }
                        _last = frame.Index;
                        _frames++;
                        Volatile.Write(ref _encodeTicks, _encodeTicks + Stopwatch.GetTimestamp() - began);
                        break;
                    case SaveJob save:
                        Save(writer as ClipKeeper, save);
                        break;
                    case EndJob end:
                        done = end.Done;
                        if (done is null) return;
                        if (writer is null) throw new InvalidOperationException("The clip ended before a frame was drawn.");
                        Hear(writer, 0);
                        var (path, bytes) = writer.Finish();
                        Answer(done, Result(path, bytes, writer) with { Seconds = (double)(_last + 1) / _settings.FrameRate, Frames = _frames });
                        return;
                }
            }
        }
        catch (Exception error)
        {
            var message = Reason(error);
            var answer = done;
            _options.Post(() =>
            {
                if (answer is not null) answer(null, message);
                else _options.Failed(message);
            });
        }
        finally
        {
            lock (_jobs)
            {
                _over = true;
                foreach (var job in _jobs)
                    if (job is FrameJob { Pixels: var pixels }) pixels.Release();
                    else if (job is SaveJob { Done: var waiting }) _options.Post(() => waiting(null, "The recording ended before it was saved."));
                    else if (job is EndJob { Done: { } ending }) _options.Post(() => ending(null, "The clip broke off."));
                _jobs.Clear();
            }
            try { writer?.Dispose(); }
            catch (Exception error) { Log.Warning($"The clip's encoder did not close: {error.Message}"); }
            _options.Over?.Invoke();
        }
    }

    private void Save(ClipKeeper? keeper, SaveJob job)
    {
        try
        {
            if (keeper is null) throw new InvalidOperationException("Nothing has been recorded yet.");
            var kept = keeper.Save(_options.Directory, job.Name);
            Answer(job.Done, Result(kept.Path, kept.Bytes, keeper) with { Seconds = kept.Seconds, Frames = kept.Frames });
        }
        // A full disk or a taken name costs this file, not the seconds that follow.
        catch (Exception error)
        {
            var message = Reason(error);
            _options.Post(() => job.Done(null, message));
        }
    }

    private static string Reason(Exception error) => $"The clip could not be recorded: {error.Message}";

    /// <summary>
    /// Gives the writer the sound so far. The mixer rests while the editor pauses the game, and the tap loses sound while a
    /// minimized window draws no frames, so silence takes the place of what is missing up to <paramref name="until"/>.
    /// </summary>
    private void Hear(IClipWriter writer, double until)
    {
        if (_options.Tap is not { } tap) return;
        if (tap.Read() is { Length: > 0 } sound)
        {
            writer.Audio(sound);
            _heard += sound.Length / 2;
        }
        var missing = (long)(until * AudioRenderer.SampleRate) - _heard;
        if (missing <= SoundSlack * AudioRenderer.SampleRate) return;
        writer.Silence(missing);
        _heard += missing;
    }

    private CaptureResult Result(string path, long bytes, IClipWriter writer) =>
        new(path, _options.Width, _options.Height, bytes) { DroppedFrames = _options.Dropped(), Encoder = writer.Name };

    private void Answer(Action<CaptureResult?, string?> done, CaptureResult result)
    {
        Log.Info(FormattableString.Invariant($"Clip: {result.Path} ({result.Width}x{result.Height}, {result.Seconds:0.0} s, {result.Frames} frames, {result.DroppedFrames} dropped, {result.Encoder})"));
        _options.Post(() => done(result, null));
    }

    private IClipWriter Open()
    {
        var (width, height, directory, name) = (_options.Width, _options.Height, _options.Directory, _options.Name);
        IClipWriter writer;
        if (_settings.Format == ClipFormat.Images) writer = new ClipImageWriter(width, height, directory, name, _settings.Audio);
        else
        {
            try
            {
                writer = _options.Keep is { } seconds ? new ClipKeeper(_settings, width, height, seconds) : new ClipFileWriter(_settings, width, height, directory, name);
            }
            catch (Exception error) when (_settings.Format == ClipFormat.Auto && _options.Keep is null && error is NotSupportedException or DllNotFoundException)
            {
                Log.Warning($"{error.Message} The clip becomes a folder of pictures.");
                writer = new ClipImageWriter(width, height, directory, name, _settings.Audio);
            }
        }
        _encoder = writer.Name;
        return writer;
    }
}
