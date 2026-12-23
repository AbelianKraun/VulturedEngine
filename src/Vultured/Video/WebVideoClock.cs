namespace Vultured;

/// <summary>The browser's video elements, implemented by the web player with <c>HTMLVideoElement</c>.</summary>
internal interface IWebVideo
{
    /// <summary>Creates a paused element for the encoded file. It stays muted until the page enables audio.</summary>
    void Add(string id, string file, byte[] bytes);
    void Remove(string id);
    /// <summary>Whether the element should play, restart at its end, its volume (0 to 1) and its rate.</summary>
    void Control(string id, bool playing, bool loop, float volume, float rate);
    void Seek(string id, double seconds);
    /// <summary>Plays the element's sound on a mixer bus.</summary>
    void Route(string id, string bus);
    /// <summary>One snapshot of <see cref="WebVideoClock.Stride"/> values per element, in the order of <paramref name="ids"/> (separated by '\n').</summary>
    double[] Read(string ids);
}

/// <summary>
/// The script-facing state of one browser video, kept in step with its element: commands go to the element at once and
/// one snapshot a frame brings back its time, size, end count and error. Shared with the desktop build for tests.
/// </summary>
internal sealed class WebVideoClock(IWebVideo backend, string id, string path)
{
    /// <summary>
    /// Values per snapshot: ready state, current time, duration, ends reached, width, height, error code, seeking, dropped
    /// frames, a key that changes with each presented picture, and that picture's media time.
    /// </summary>
    internal const int Stride = 11;

    private int _endings;
    private double _shown = double.NaN;
    private bool _loop;
    private float _volume = 1;
    private float _rate = 1;
    private TaskCompletionSource? _prepared;
    private bool _ready;

    internal string Id => id;
    public double Position { get; private set; }
    public double Duration { get; private set; }
    public double? PresentedTimestamp { get; private set; }
    public long PresentedFrames { get; private set; }
    public long DroppedFrames { get; private set; }
    public bool IsPlaying { get; private set; }
    public string? Error { get; private set; }
    /// <summary>The size of the presented frame; 0 until the element has one.</summary>
    public int Width { get; private set; }
    public int Height { get; private set; }

    public bool Loop
    {
        get => _loop;
        set
        {
            _loop = value;
            Send();
        }
    }

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = float.IsFinite(value) ? Math.Clamp(value, 0, 1) : throw new ArgumentOutOfRangeException(nameof(value));
            Send();
        }
    }

    public float PlaybackRate
    {
        get => _rate;
        set
        {
            _rate = float.IsFinite(value) ? Math.Clamp(value, 0.25f, 4f) : throw new ArgumentOutOfRangeException(nameof(value));
            Send();
        }
    }

    public Task PrepareAsync(CancellationToken cancellationToken)
    {
        if (_ready) return Task.CompletedTask;
        return (_prepared ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task.WaitAsync(cancellationToken);
    }

    public void Play()
    {
        if (Error is not null) return;
        IsPlaying = true;
        Send();
    }

    public void Pause()
    {
        IsPlaying = false;
        Send();
    }

    public void Seek(double seconds)
    {
        if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        Position = Math.Clamp(seconds, 0, Duration > 0 ? Duration : double.MaxValue);
        _ready = false;
        backend.Seek(id, Position);
    }

    /// <summary>Applies this frame's snapshot of the element; true when it reached its end since the last one.</summary>
    internal bool Apply(ReadOnlySpan<double> state)
    {
        var (readyState, time, duration, endings) = ((int)state[0], state[1], state[2], (int)state[3]);
        var (width, height, error, seeking) = ((int)state[4], (int)state[5], (int)state[6], state[7] != 0);
        DroppedFrames = (long)state[8];
        if (double.IsFinite(duration) && duration > 0) Duration = duration;
        if (error != 0 && Error is null)
        {
            Error = error switch
            {
                2 => "The browser could not download the video.",
                3 => "The browser could not decode the video.",
                4 => "The browser does not support the video's format. Use WebM (VP8 or VP9) or MP4 (H.264).",
                _ => "The browser stopped loading the video.",
            };
            Log.Warning($"Video '{path}': {Error}");
            IsPlaying = false;
            return false;
        }
        if (seeking || readyState < 2) return false;
        Position = time;
        (Width, Height) = (width, height);
        if (state[9] != _shown)
        {
            _shown = state[9];
            PresentedTimestamp = state[10];
            PresentedFrames++;
        }
        if (!_ready)
        {
            _ready = true;
            _prepared?.TrySetResult();
            _prepared = null;
        }
        if (endings == _endings) return false;
        _endings = endings;
        // The element restarts itself when it loops, so the stream only stops when it does not.
        if (!_loop) IsPlaying = false;
        return true;
    }

    private void Send() => backend.Control(id, IsPlaying, _loop, _volume, _rate);
}
