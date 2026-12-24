using System.Diagnostics;

namespace Vultured;

/// <summary>
/// Records a clip: the renderer fills buffers, and a thread of its own encodes them. A buffer nobody has emptied in time
/// drops a frame instead of holding up the game.
/// </summary>
internal sealed class ClipRecorder : IClipTake, IFrameSink
{
    /// <summary>Two frames are on the graphics card, one is being encoded and the others wait for it.</summary>
    private const int Buffers = 8;

    private abstract record Job;
    private sealed record FrameJob(Readback Pixels, long Index) : Job;
    private sealed record SaveJob(Action<CaptureResult?, string?> Done, string Name) : Job;
    private sealed record EndJob(Action<CaptureResult?, string?>? Done) : Job;

    private readonly DesktopCaptures _host;
    private readonly ClipSettings _settings;
    private readonly string _directory, _name;
    private readonly double? _keep;
    private readonly Action<string> _failed;
    private readonly bool _wait;
    private readonly Readback[] _buffers;
    private readonly Stack<Readback> _free;
    private readonly Queue<Job> _jobs = [];
    private readonly object _lock = new();
    private readonly AudioTap? _tap;
    private readonly Thread _thread;
    private readonly long _began = Stopwatch.GetTimestamp();
    private double _time;
    private long _last = -1;
    private int _frames, _dropped, _onCard;
    private long _captureTicks, _encodeTicks;
    private volatile string _encoder = "";
    private volatile bool _over;
    private EndJob? _end;

    public int Width { get; }
    public int Height { get; }
    public bool IncludeHud => _settings.IncludeHud;

    public ClipRecorder(DesktopCaptures host, GraphicsDevice device, ClipSettings settings, int width, int height, string directory,
        double? keep, bool wait, bool audio, Action<string> failed)
    {
        (_host, _settings, Width, Height, _directory, _keep, _wait, _failed) = (host, settings, width, height, directory, keep, wait, failed);
        _name = NewName();
        _buffers = new Readback[Buffers];
        for (var index = 0; index < Buffers; index++) _buffers[index] = new(device, width, height, Return);
        _free = new(_buffers);
        if (audio) _tap = new();
        _thread = new(Run) { IsBackground = true, Name = "Clip encoder", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    public AudioTap? Tap => _tap;
    public double Seconds => _time;

    public ClipStats Stats
    {
        get
        {
            var frames = Math.Max(1, Volatile.Read(ref _frames));
            return new(_encoder, _frames, Volatile.Read(ref _dropped), Milliseconds(Volatile.Read(ref _captureTicks)) / frames, Milliseconds(Volatile.Read(ref _encodeTicks)) / frames);

            static double Milliseconds(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
        }
    }

    /// <summary>Moves the clock of the clip on. A repeatable run counts its frames, every other the time.</summary>
    public void Advance(double seconds) => _time = _wait ? _time + seconds : Stopwatch.GetElapsedTime(_began).TotalSeconds;

    public bool Wants(out long index)
    {
        // A frame may come half a frame early, so a game at the clip's rate gives every frame although its times waver.
        var place = _time * _settings.FrameRate;
        index = Math.Max(_last + 1, (long)Math.Round(place));
        return _end is null && !_over && place >= _last + 0.5;
    }

    public Readback? Rent()
    {
        Readback? buffer;
        lock (_lock)
        {
            while (_wait && _free.Count == 0 && !_over) Monitor.Wait(_lock);
            if (!_free.TryPop(out buffer)) _dropped++;
        }
        _last = Math.Max(_last + 1, (long)Math.Round(_time * _settings.FrameRate));
        if (buffer is not null) _onCard++;
        return buffer;
    }

    public void Spent(long ticks) => Volatile.Write(ref _captureTicks, _captureTicks + ticks);

    public void Taken(Readback pixels, long index)
    {
        _onCard--;
        Interlocked.Increment(ref _frames);
        Queue(new FrameJob(pixels, index));
        EndWhenIdle();
    }

    public void Save(Action<CaptureResult?, string?> done)
    {
        if (_keep is not null) Queue(new SaveJob(done, NewName()));
        else End(done);
    }

    public void Cancel() => End(null);

    /// <summary>Ends the recording and keeps its file, although no one waits for it.</summary>
    public void Complete() => End(_keep is null ? static (_, _) => { } : null);

    private string NewName() => _settings.FileName ?? CaptureNames.Now(_host.Game);

    private void End(Action<CaptureResult?, string?>? done)
    {
        if (_over || _end is not null)
        {
            done?.Invoke(null, "The clip had ended already.");
            return;
        }
        _end = new(done);
        EndWhenIdle();
    }

    /// <summary>The clip ends once the graphics card has given back the frames it still works on.</summary>
    private void EndWhenIdle()
    {
        if (_end is null || _onCard > 0) return;
        _host.Leave(this);
        Queue(_end);
        // A repeatable run hears of the file in the same frame every time.
        if (_wait) Join();
    }

    /// <summary>Waits for the file, at the end of the application.</summary>
    public void Join() => _thread.Join(TimeSpan.FromSeconds(30));

    /// <summary>Frees the buffers. Runs on the game's thread after the encoder's has ended.</summary>
    public void Free()
    {
        foreach (var buffer in _buffers) buffer.Dispose();
    }

    private void Return(Readback buffer)
    {
        lock (_lock)
        {
            _free.Push(buffer);
            Monitor.PulseAll(_lock);
        }
    }

    private void Queue(Job job)
    {
        lock (_lock)
        {
            _jobs.Enqueue(job);
            Monitor.PulseAll(_lock);
        }
    }

    private Job Next()
    {
        lock (_lock)
        {
            while (_jobs.Count == 0) Monitor.Wait(_lock);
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
                var job = Next();
                switch (job)
                {
                    case FrameJob frame:
                        var began = Stopwatch.GetTimestamp();
                        try
                        {
                            writer ??= Open();
                            Hear(writer);
                            writer.Video(frame.Pixels.Span, frame.Index);
                        }
                        finally { frame.Pixels.Release(); }
                        Volatile.Write(ref _encodeTicks, _encodeTicks + Stopwatch.GetTimestamp() - began);
                        break;
                    case SaveJob save:
                        done = save.Done;
                        if (writer is not ClipKeeper keeper) throw new InvalidOperationException("Nothing has been recorded yet.");
                        var kept = keeper.Save(_directory, save.Name);
                        Answer(done, new(kept.Path, Width, Height, kept.Bytes)
                        {
                            Seconds = kept.Seconds, Frames = kept.Frames, DroppedFrames = _dropped, Encoder = writer.Name,
                        });
                        done = null;
                        break;
                    case EndJob end:
                        done = end.Done;
                        if (done is null) return;
                        if (writer is null) throw new InvalidOperationException("The clip ended before a frame was drawn.");
                        Hear(writer);
                        var (path, bytes) = writer.Finish();
                        Answer(done, new(path, Width, Height, bytes)
                        {
                            Seconds = (double)(_last + 1) / _settings.FrameRate, Frames = _frames, DroppedFrames = _dropped, Encoder = writer.Name,
                        });
                        return;
                }
            }
        }
        catch (Exception error)
        {
            var message = $"The clip could not be recorded: {error.Message}";
            var answer = done;
            _host.Post(() =>
            {
                if (answer is not null) answer(null, message);
                else _failed(message);
            });
        }
        finally
        {
            lock (_lock)
            {
                _over = true;
                foreach (var job in _jobs)
                    if (job is SaveJob { Done: var waiting }) _host.Post(() => waiting(null, "The clip ended before it was saved."));
                    else if (job is EndJob { Done: { } ending }) _host.Post(() => ending(null, "The clip broke off."));
                _jobs.Clear();
                Monitor.PulseAll(_lock);
            }
            try { writer?.Dispose(); }
            catch (Exception error) { Log.Warning($"The clip's encoder did not close: {error.Message}"); }
            _host.Post(() => _host.Retire(this));
        }
    }

    private void Hear(IClipWriter writer)
    {
        if (_tap?.Read() is { Length: > 0 } sound) writer.Audio(sound);
    }

    private void Answer(Action<CaptureResult?, string?> done, CaptureResult result)
    {
        Log.Info(FormattableString.Invariant($"Clip: {result.Path} ({result.Width}x{result.Height}, {result.Seconds:0.0} s, {result.Frames} frames, {result.DroppedFrames} dropped, {result.Encoder})"));
        _host.Post(() => done(result, null));
    }

    private IClipWriter Open()
    {
        IClipWriter writer;
        if (_settings.Format == ClipFormat.Images) writer = new ClipImageWriter(Width, Height, _directory, _name, _settings.Audio);
        else
        {
            try
            {
                writer = _keep is { } seconds ? new ClipKeeper(_settings, Width, Height, seconds) : new ClipFileWriter(_settings, Width, Height, _directory, _name);
            }
            catch (Exception error) when (_settings.Format == ClipFormat.Auto && _keep is null && error is NotSupportedException or DllNotFoundException)
            {
                Log.Warning($"{error.Message} The clip becomes a folder of pictures.");
                writer = new ClipImageWriter(Width, Height, _directory, _name, _settings.Audio);
            }
        }
        _encoder = writer.Name;
        return writer;
    }
}
