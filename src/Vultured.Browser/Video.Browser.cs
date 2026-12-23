namespace Vultured;

/// <summary>
/// Owns the players created by one running scene, as on desktop. In the browser each player is an
/// <c>HTMLVideoElement</c>: the page decodes the file, and the renderer copies the element's frame to the player's
/// texture once per frame, when it changed.
/// </summary>
public sealed class VideoService : IDisposable
{
    private static int _nextId;
    private readonly IWebVideo _backend;
    private readonly Func<string, Stream?> _open;
    private readonly List<VideoPlayer> _players = [];
    private readonly List<VideoPlayer> _updating = [];
    private string? _ids;
    private bool _disposed;

    internal VideoService(IWebVideo backend, Func<string, Stream?> open)
    {
        _backend = backend;
        _open = open;
    }

    /// <summary>The players bound to nodes with <see cref="VideoPlayer.BindMaterial"/>.</summary>
    internal Dictionary<Node, VideoPlayer> Screens { get; } = [];

    /// <summary>
    /// Creates a paused player of a video in the game package, given its key or <c>App.AssetPath(key)</c>. Its size,
    /// duration and first frame become available on a later frame. Pick a format the browser plays, such as WebM.
    /// </summary>
    /// <exception cref="FileNotFoundException">The video is not in the game package.</exception>
    public VideoPlayer Open(string path)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var key = path.Replace('\\', '/');
        using var stream = _open(key) ?? throw new FileNotFoundException(
            "Video file does not exist in the game package. Name it in a script string literal or a scene, or list it in build.extraAssets.", path);
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        var player = new VideoPlayer(this, _backend, $"video/{++_nextId}", key, bytes.ToArray());
        _players.Add(player);
        _ids = null;
        return player;
    }

    /// <summary>Unbinds, closes and removes a player owned by this scene.</summary>
    public bool Remove(VideoPlayer player)
    {
        if (!_players.Remove(player)) return false;
        _ids = null;
        player.Dispose();
        return true;
    }

    /// <summary>Once a frame, after the scripts: reads every element's state in one call and applies it.</summary>
    internal void Update()
    {
        if (_players.RemoveAll(static player => player.IsDisposed) > 0) _ids = null;
        if (_players.Count == 0) return;
        _ids ??= string.Join('\n', _players.Select(player => player.Id));
        var states = _backend.Read(_ids);
        // An end-of-stream callback can open or remove players.
        _updating.AddRange(_players);
        try
        {
            for (var index = 0; index < _updating.Count; index++)
                _updating[index].Update(states.AsSpan(index * WebVideoClock.Stride, WebVideoClock.Stride));
        }
        finally { _updating.Clear(); }
    }

    /// <summary>The element the renderer shows on <paramref name="node"/>'s mesh, or "" when no player with a frame is bound to it.</summary>
    internal string ScreenId(Node node) =>
        Screens.TryGetValue(node, out var player) && player.Texture is not null ? player.Id : "";

    internal bool HasPlayers => _players.Count > 0;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var player in _players) player.Dispose();
        _players.Clear();
    }
}

/// <summary>
/// A video of the game package, with the desktop's controls. The browser decodes it with <c>HTMLVideoElement</c> and
/// keeps its clock: <see cref="Position"/> and the frame counters follow the element once a frame. Before the page
/// enables audio, the video plays muted.
/// </summary>
public sealed class VideoPlayer : IDisposable
{
    private readonly VideoService _service;
    private readonly IWebVideo _backend;
    private readonly WebVideoClock _clock;
    private Node? _node;
    private Vultured.Ui.Image? _image;
    private Texture? _originalImage;

    internal VideoPlayer(VideoService service, IWebVideo backend, string id, string path, byte[] bytes)
    {
        _service = service;
        _backend = backend;
        Path = path;
        _clock = new WebVideoClock(backend, id, path);
        backend.Add(id, path, bytes);
    }

    internal string Id => _clock.Id;
    /// <summary>The package key the player opened.</summary>
    public string Path { get; }
    /// <summary>The presented frame, sampleable by materials and Canvas2D; null until the first frame.</summary>
    public VideoTexture? Texture { get; private set; }
    public double Position => _clock.Position;
    /// <summary>The length in seconds; 0 until the browser has read it.</summary>
    public double Duration => _clock.Duration;
    public double? PresentedTimestamp => _clock.PresentedTimestamp;
    /// <summary>The frames shown: one per player frame in which the element's picture changed.</summary>
    public long PresentedFrames => _clock.PresentedFrames;
    /// <summary>The frames the browser's decoder dropped, from <c>getVideoPlaybackQuality</c>.</summary>
    public long DroppedFrames => _clock.DroppedFrames;
    public bool IsPlaying => _clock.IsPlaying;
    /// <summary>Always false: the browser's media clock times the picture and the sound together.</summary>
    public bool UsesAudioClock => false;
    public bool Loop { get => _clock.Loop; set => _clock.Loop = value; }
    public string? Error => _clock.Error;
    internal bool IsDisposed { get; private set; }

    /// <summary>Raised after the scripts when playback reaches the end, including when looping.</summary>
    public event Action<VideoPlayer>? EndOfStream;

    /// <summary>Speed and audio pitch multiplier, from 0.25 to 4.</summary>
    public float PlaybackRate { get => _clock.PlaybackRate; set => _clock.PlaybackRate = value; }

    /// <summary>The element's volume, from 0 to 1.</summary>
    public float Volume { get => _clock.Volume; set => _clock.Volume = value; }

    /// <summary>The mixer bus the sound plays on, <see cref="AudioMixer.MasterBus"/> unless set.</summary>
    public string Bus
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
            if (!IsDisposed) _backend.Route(Id, value);
        }
    } = AudioMixer.MasterBus;

    /// <summary>Completes on the frame the element has a picture after opening or seeking.</summary>
    public Task PrepareAsync(CancellationToken cancellationToken = default) => _clock.PrepareAsync(cancellationToken);

    public void Play()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        _clock.Play();
    }

    public void Pause()
    {
        if (!IsDisposed) _clock.Pause();
    }

    public void Stop()
    {
        Pause();
        Seek(0);
    }

    /// <summary>Seeks in seconds; the element shows the frame there even while paused.</summary>
    public void Seek(double seconds)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        _clock.Seek(seconds);
    }

    /// <summary>
    /// Shows the video on a node's mesh as an emissive screen that ignores the lights, as on desktop. Pass null to
    /// restore its material.
    /// </summary>
    public void BindMaterial(Node? node)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (ReferenceEquals(_node, node)) return;
        Unbind();
        _node = node;
        if (node is not null) _service.Screens[node] = this;
    }

    /// <summary>Shows the video on a GUI image, as on desktop. Pass null to restore its original texture.</summary>
    public void BindImage(Vultured.Ui.Image? image)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (ReferenceEquals(_image, image)) return;
        RestoreImage();
        _image = image;
        _originalImage = image?.Texture;
        if (image is not null && Texture is { } texture) image.Texture = texture;
    }

    internal void Update(ReadOnlySpan<double> state)
    {
        if (IsDisposed) return;
        var ended = _clock.Apply(state);
        if (_clock.Width > 0 && (Texture is null || Texture.Width != _clock.Width || Texture.Height != _clock.Height))
        {
            var current = Texture;
            var replacement = new VideoTexture(Id, _clock.Width, _clock.Height);
            if (_image is { } image && (current is null || ReferenceEquals(image.Texture, current))) image.Texture = replacement;
            current?.Dispose();
            Texture = replacement;
        }
        if (ended) EndOfStream?.Invoke(this);
    }

    private void Unbind()
    {
        if (_node is not null && _service.Screens.TryGetValue(_node, out var bound) && ReferenceEquals(bound, this))
            _service.Screens.Remove(_node);
        _node = null;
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
        Unbind();
        RestoreImage();
        Texture?.Dispose();
        Texture = null;
        _backend.Remove(Id);
        EndOfStream = null;
    }
}

/// <summary>
/// An sRGB video frame, sampleable by materials and Canvas2D, as on desktop. The renderer copies the element's picture
/// into it with <c>copyExternalImageToTexture</c> once per frame, when the picture changed.
/// </summary>
public sealed class VideoTexture : Texture
{
    internal VideoTexture(string videoId, int width, int height) : base(width, height, 1, srgb: true)
    {
        VideoId = videoId;
        Key = $"Video {width}x{height}";
    }

    /// <summary>The element whose picture fills the texture.</summary>
    internal string VideoId { get; }
}
