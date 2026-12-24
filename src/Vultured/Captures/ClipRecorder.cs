using System.Diagnostics;

namespace Vultured;

/// <summary>
/// Records a clip: the renderer fills buffers, and a <see cref="ClipThread"/> encodes them. A buffer nobody has emptied in
/// time drops a frame instead of holding up the game.
/// </summary>
internal sealed class ClipRecorder : IClipTake, IFrameSink
{
    /// <summary>Two frames are on the graphics card, one is being encoded and the others wait for it.</summary>
    private const int Buffers = 8;

    private readonly DesktopCaptures _host;
    private readonly ClipSettings _settings;
    private readonly bool _keeps, _wait;
    private readonly Readback[] _buffers;
    private readonly Stack<Readback> _free;
    private readonly object _lock = new();
    private readonly ClipThread _thread;
    private readonly long _began = Stopwatch.GetTimestamp();
    private double _time;
    private long _last = -1, _captureTicks;
    private int _frames, _dropped, _onCard;
    private bool _over, _ending;
    private Action<CaptureResult?, string?>? _done;

    public int Width { get; }
    public int Height { get; }
    public bool IncludeHud => _settings.IncludeHud;

    public ClipRecorder(DesktopCaptures host, GraphicsDevice device, ClipSettings settings, int width, int height, string directory,
        double? keep, bool wait, bool audio, Action<string> failed)
    {
        (_host, _settings, Width, Height, _keeps, _wait) = (host, settings, width, height, keep is not null, wait);
        _buffers = new Readback[Buffers];
        for (var index = 0; index < Buffers; index++) _buffers[index] = new(device, width, height, Return);
        _free = new(_buffers);
        if (audio) Tap = new();
        _thread = new(new(settings, width, height, directory, NewName())
        {
            Keep = keep, Tap = Tap, Post = host.Post, Failed = failed, Over = Stop, Dropped = () => Volatile.Read(ref _dropped),
        });
    }

    public AudioTap? Tap { get; }
    public double Seconds => _time;

    public ClipStats Stats
    {
        get
        {
            var frames = Math.Max(1, _frames);
            return new(_thread.Encoder, _frames, Volatile.Read(ref _dropped), Milliseconds(_captureTicks) / frames, Milliseconds(_thread.EncodeTicks) / frames);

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
        return !_ending && !_thread.IsOver && place >= _last + 0.5;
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

    public void Spent(long ticks) => _captureTicks += ticks;

    public void Taken(Readback pixels, long index)
    {
        _onCard--;
        _frames++;
        _thread.Frame(pixels, index);
        EndWhenIdle();
    }

    public void Save(Action<CaptureResult?, string?> done)
    {
        if (_keeps) _thread.Save(NewName(), done);
        else End(done);
    }

    public void Cancel() => End(null);

    /// <summary>Ends the recording and keeps its file, although no one waits for it.</summary>
    public void Complete() => End(_keeps ? null : static (_, _) => { });

    private string NewName() => _settings.FileName ?? CaptureNames.Now(_host.Game);

    private void End(Action<CaptureResult?, string?>? done)
    {
        if (_ending)
        {
            done?.Invoke(null, "The clip had ended already.");
            return;
        }
        (_ending, _done) = (true, done);
        EndWhenIdle();
    }

    /// <summary>The clip ends once the graphics card has given back the frames it still works on.</summary>
    private void EndWhenIdle()
    {
        if (!_ending || _onCard > 0) return;
        _host.Leave(this);
        _thread.End(_done);
        // A repeatable run hears of the file in the same frame every time.
        if (_wait) Join();
    }

    /// <summary>Waits for the file, at the end of the application.</summary>
    public void Join() => _thread.Join();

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

    /// <summary>The thread has ended: nobody waits for a buffer any more.</summary>
    private void Stop()
    {
        lock (_lock)
        {
            _over = true;
            Monitor.PulseAll(_lock);
        }
        _host.Post(() => _host.Retire(this));
    }
}
