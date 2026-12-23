using System.Numerics;
using Vultured.Ui;

namespace Vultured;

/// <summary>A local video with asynchronous decoding. Control and binding methods run on the game thread.</summary>
public sealed class VideoPlayer : IDisposable
{
    private readonly GraphicsDevice? _graphics;
    private readonly Renderer? _renderer;
    private readonly VideoDecodeQueue<VideoFrame> _video;
    private readonly VideoDecodeQueue<VideoAudioFrame>? _audio;
    private readonly VideoAudioStream? _voice;
    private Node? _node;
    private Material? _originalMaterial;
    private Material? _material;
    private Image? _image;
    private Texture? _originalImage;
    private bool _preview = true;
    private bool _started;
    private bool _ended;
    private double _videoEnd;
    private Exception? _audioError;
    private float _rate = 1;
    private float _volume = 1;
    private string _bus = AudioMixer.MasterBus;

    internal VideoPlayer(string path, GraphicsDevice? graphics, Renderer? renderer, AudioDevice? audio)
    {
        Path = path;
        _graphics = graphics;
        _renderer = renderer;
        if (audio?.IsAvailable == true)
        {
            _voice = new VideoAudioStream(audio) { Bus = _bus };
        }
        _video = new VideoDecodeQueue<VideoFrame>(path, audio: false, 4, static decoder => decoder.ReadVideo());
        if (_voice is not null)
            _audio = new VideoDecodeQueue<VideoAudioFrame>(path, audio: true, 16, static decoder => decoder.ReadAudio());
    }

    public string Path { get; }
    public VideoTexture? Texture { get; private set; }
    public double Position { get; private set; }
    public double Duration => _video.Duration;
    public double? PresentedTimestamp { get; private set; }
    public long PresentedFrames { get; private set; }
    public long DroppedFrames { get; private set; }
    public bool IsPlaying { get; private set; }
    public bool UsesAudioClock { get; private set; }
    public bool Loop { get; set; }
    public string? Error { get; private set; }
    internal bool IsDisposed { get; private set; }
    internal int BufferedFrames => _video.Count;

    /// <summary>Raised on the game thread when playback reaches the end, including when looping.</summary>
    public event Action<VideoPlayer>? EndOfStream;

    /// <summary>Speed and audio pitch multiplier, from 0.25 to 4.</summary>
    public float PlaybackRate
    {
        get => _rate;
        set => _rate = float.IsFinite(value) ? Math.Clamp(value, 0.25f, 4f) :
            throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>The mixer bus the sound plays on, <see cref="AudioMixer.MasterBus"/> unless set.</summary>
    public string Bus
    {
        get => _bus;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _bus = value;
            if (_voice is not null) _voice.Bus = value;
        }
    }

    /// <summary>Volume of the sound before its bus, from 0 to 1.</summary>
    public float Volume
    {
        get => _volume;
        set => _volume = float.IsFinite(value) ? Math.Clamp(value, 0, 1) :
            throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>Waits asynchronously for a decoded frame after opening or seeking. Rendering presents it separately.</summary>
    public Task PrepareAsync(CancellationToken cancellationToken = default) => _video.PrepareAsync(cancellationToken);

    public void Play()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (Error is not null) return;
        if (_ended) Seek(0);
        IsPlaying = true;
    }

    public void Pause()
    {
        if (IsDisposed) return;
        IsPlaying = false;
        UsesAudioClock = false;
        _voice?.Pause();
    }

    public void Stop()
    {
        Pause();
        Seek(0);
    }

    /// <summary>Seeks in seconds and presents the resulting image even while paused.</summary>
    public void Seek(double seconds)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        Position = Math.Clamp(seconds, 0, Duration > 0 ? Duration : double.MaxValue);
        _video.Seek(Position);
        _audio?.Seek(Position);
        _voice?.Reset();
        UsesAudioClock = false;
        _preview = true;
        _started = _ended = false;
        _videoEnd = Position;
    }

    /// <summary>Uses the video as an emissive screen on a node. Pass null to restore its original material.</summary>
    public void BindMaterial(Node? node)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (ReferenceEquals(_node, node)) return;
        ReleaseMaterial();
        _node = node;
        ApplyMaterial();
    }

    /// <summary>Shows the video on a GUI image. Pass null to restore its original texture.</summary>
    public void BindImage(Image? image)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (ReferenceEquals(_image, image)) return;
        RestoreImage();
        _image = image;
        _originalImage = image?.Texture;
        if (image is not null && Texture is { } texture) image.Texture = texture;
    }

    internal void Update(double elapsed)
    {
        if (IsDisposed || Error is not null) return;
        if (_video.Error is { } error)
        {
            Error = error.Message;
            Log.Warning($"Video '{Path}': {Error}");
            Pause();
            return;
        }

        if (_preview && Duration > 0) Position = Math.Min(Position, Duration);
        if (_preview)
        {
            if (_video.Take() is { } preview)
            {
                Present(preview);
                _preview = false;
            }
            else if (!_video.Drained) return;
            else if (PresentedFrames == 0)
            {
                Error = "The video stream contains no frames.";
                Log.Warning($"Video '{Path}': {Error}");
                Pause();
                return;
            }
            else _preview = false;
        }

        if (!IsPlaying) return;
        double step = _started ? elapsed : 0;
        _started = true;
        bool audioFinished = true;
        if (_audio is { } audio && _voice is { } voice)
        {
            if (audio.Error is { } audioError && _audioError is null)
            {
                _audioError = audioError;
                Log.Warning($"Video audio '{Path}': {audioError.Message}");
            }
            var clock = voice.Update(audio, Position, PlaybackRate, Volume);
            audioFinished = audio.Drained && voice.Empty;
            // Hold at the seek point until the audio worker has either produced PCM or reached EOF.
            // A queued stream with a later start PTS lets wall time advance until that PTS.
            if (!audioFinished && voice.Empty && clock is null) step = 0;
            if (audioFinished && voice.LastPlayed is { } last && last > Position)
            {
                Position = last;
                step = 0;
            }
            UsesAudioClock = !audioFinished && clock.HasValue;
            Position = VideoTiming.Advance(Position, step, PlaybackRate, UsesAudioClock ? clock : null);
        }
        else Position = VideoTiming.Advance(Position, step, PlaybackRate, null);

        VideoFrame? latest = null;
        // Consume only the frames already buffered when this update begins.
        for (int remaining = BufferedFrames; remaining > 0 &&
            _video.Peek() is { } next && VideoTiming.IsDue(next.Pts, Position); remaining--)
        {
            if (latest is not null)
            {
                latest.Dispose();
                DroppedFrames++;
            }
            latest = _video.Take();
        }
        if (latest is not null) Present(latest);

        if (!_video.Drained || !audioFinished || !VideoTiming.IsDue(_videoEnd, Position)) return;
        Position = Math.Max(_videoEnd, _voice?.LastPlayed ?? 0);
        IsPlaying = false;
        _ended = true;
        UsesAudioClock = false;
        if (Loop) Play();
        EndOfStream?.Invoke(this);
    }

    private void Present(VideoFrame frame)
    {
        PresentedTimestamp = frame.Pts;
        PresentedFrames++;
        _videoEnd = frame.Pts + frame.Duration;
        if (_graphics is null)
        {
            frame.Dispose();
            return;
        }
        var current = Texture;
        if (current is null || current.Width != frame.Width || current.Height != frame.Height)
        {
            VideoTexture replacement;
            try { replacement = new VideoTexture(_graphics, frame.Width, frame.Height); }
            catch
            {
                frame.Dispose();
                throw;
            }
            ReleaseMaterial();
            if (_image is { } image && (current is null || ReferenceEquals(image.Texture, current)))
                image.Texture = replacement;
            current?.Dispose();
            Texture = current = replacement;
            current.Present(frame);
            ApplyMaterial();
        }
        else current.Present(frame);
    }

    private void ApplyMaterial()
    {
        if (_node?.MeshRenderer is not { } target || Texture is not { } texture || _renderer is null) return;
        _originalMaterial = target.Material;
        _material = _renderer.CreateMaterial(texture, baseColor: new Vector4(0, 0, 0, 1),
            emissive: texture);
        _material.EmissiveColor = Vector3.One;
        target.Material = _material;
    }

    private void ReleaseMaterial()
    {
        if (_material is null) return;
        if (_node?.MeshRenderer is { } target && ReferenceEquals(target.Material, _material)) target.Material = _originalMaterial;
        _material.Dispose();
        _originalMaterial = _material = null;
    }

    private void RestoreImage()
    {
        if (_image is { } image && Texture is { } texture && ReferenceEquals(image.Texture, texture))
            image.Texture = _originalImage;
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        IsPlaying = false;
        ReleaseMaterial();
        RestoreImage();
        Texture?.Dispose();
        Texture = null;
        _voice?.Dispose();
        _audio?.Dispose();
        _video.Dispose();
        EndOfStream = null;
    }
}
