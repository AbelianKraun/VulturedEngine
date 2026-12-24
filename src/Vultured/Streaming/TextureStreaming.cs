using System.Numerics;

namespace Vultured;

public sealed partial class AppServices
{
    /// <summary>
    /// The memory of the loaded textures: <c>App.Textures.Budget</c>, <c>Used</c>, <c>Request(texture)</c> for all of one
    /// texture, <c>Prefetch(position, direction)</c> before a cut and <c>await App.Textures.WaitUntilSharp()</c>.
    /// </summary>
    public TextureStreaming Textures { get => field ??= FindTextures(); internal set; }
}

/// <summary>A streamed texture as it is now, or a loaded one that stays whole.</summary>
/// <param name="Key">The asset key; null for an image inside a model.</param>
/// <param name="Loaded">The finest mip level in memory; 0 is the whole texture.</param>
/// <param name="Wanted">The finest level the cameras see, or what would do while none sees it.</param>
/// <param name="Target">The level it is meant to have within the budget.</param>
/// <param name="Bytes">The memory it takes now.</param>
/// <param name="FullBytes">The memory of the whole texture.</param>
/// <param name="Reason">Why it stays whole; null for a texture that streams.</param>
public readonly record struct TextureResidency(string? Key, int Width, int Height, int Levels, int Loaded, int Wanted, int Target,
    long Bytes, long FullBytes, int Priority, string? Reason);

/// <summary>A script's hold on the whole of a texture, from <see cref="TextureStreaming.Request"/>. Dispose it to let the texture stream again.</summary>
public sealed class TextureRequest : IDisposable
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Action? _release;

    internal TextureRequest(Texture texture, Action? release)
    {
        Texture = texture;
        _release = release;
    }

    public Texture Texture { get; }
    /// <summary>Completes when the whole texture is in memory, or when that will not happen: check <see cref="IsReady"/>.</summary>
    public Task Ready => _ready.Task;
    public bool IsReady { get; private set; }
    public bool IsDisposed { get; private set; }

    internal void Finish(bool whole)
    {
        IsReady = whole;
        _ready.TrySetResult();
    }

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        _release?.Invoke();
        _release = null;
        _ready.TrySetResult();
    }
}

/// <summary>
/// Streams the mip levels of the textures that materials show. Each texture loads its smallest levels with its scene; the
/// larger ones follow on another thread, by the size the cameras see it at, and leave again when the memory runs out. Textures
/// that anything but a material reads, such as the GUI, stay whole. The browser player loads every texture whole, at the size
/// its export reduced it to: there the memory reads 0, waits and requests complete at once and the rest does nothing.
/// </summary>
public sealed class TextureStreaming
{
    /// <summary>What the desktop player's streamer does for the members below. Null in the browser and without a window.</summary>
    internal interface IBackend
    {
        IReadOnlyList<TextureResidency> List();
        void Request(TextureRequest request);
        void Release(TextureRequest request);
    }

    /// <param name="Seconds">How long it holds, counted from the end of the frame it was asked for in: that one may have loaded a scene.</param>
    internal sealed record Prefetched(Vector3 Position, Vector3 Direction, float Seconds) { public double? Until { get; set; } }
    private sealed record Waiter(TaskCompletionSource<bool> Done, float Seconds) { public double? Until { get; set; } }

    private readonly IBackend? _backend;
    private readonly List<Prefetched> _prefetched = [];
    private readonly List<Waiter> _waiters = [];
    private long? _budget;
    private double _seconds;
    private long _tick = Environment.TickCount64;

    internal TextureStreaming(IBackend? backend) => _backend = backend;

    /// <summary>Whether this player streams. False in the browser and without a window.</summary>
    public bool Available => _backend is not null;

    /// <summary>False loads every texture whole, whatever the budget.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Bytes the textures may take. It follows <see cref="QualityTier.TextureMemory"/> and the memory of the graphics card
    /// until a script sets it; <see cref="ResetBudget"/> goes back. Textures that stay whole count too, and nothing makes them
    /// smaller. When every texture fits whole, every texture is whole.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long Budget
    {
        get => _budget ?? AutomaticBudget;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _budget = value;
        }
    }

    /// <summary>Whether a script set <see cref="Budget"/>.</summary>
    public bool HasOwnBudget => _budget is not null;
    public void ResetBudget() => _budget = null;

    /// <summary>
    /// Loads and drops levels before the frame that needs them, however long that takes, so equal runs draw equal pictures.
    /// On in a deterministic run.
    /// </summary>
    public bool Synchronous { get; set; }

    /// <summary>The most bytes copied to the graphics card in one frame, 8 MiB unless set. A larger level arrives over several frames.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is below 64 KiB.</exception>
    public int UploadBytesPerFrame
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 64 * 1024);
            field = value;
        }
    } = DefaultUpload;

    private const int DefaultUpload = 8 * 1024 * 1024;

    /// <summary>Bytes the loaded textures take. This and the numbers below are those of the last frame.</summary>
    public long Used { get; internal set; }
    /// <summary>The part of <see cref="Used"/> that streams.</summary>
    public long Streamed { get; internal set; }
    /// <summary>Bytes it would take to show everything in view sharp.</summary>
    public long Wanted { get; internal set; }
    /// <summary>Textures that stream, and loaded ones that stay whole.</summary>
    public int StreamedCount { get; internal set; }
    public int ResidentCount { get; internal set; }
    /// <summary>Textures with levels on their way.</summary>
    public int Loading { get; internal set; }
    /// <summary>Bytes copied to the graphics card in the last frame, and the milliseconds the frame spent on streaming.</summary>
    public long Uploaded { get; internal set; }
    public double Milliseconds { get; internal set; }
    /// <summary>The most <see cref="Milliseconds"/> of a frame since the last <see cref="ResetPeak"/>.</summary>
    public double PeakMilliseconds { get; internal set; }
    public void ResetPeak() => PeakMilliseconds = 0;

    /// <summary>Whether every texture in view is as sharp as the budget lets it be.</summary>
    public bool IsSharp { get; internal set; } = true;

    /// <summary>Every texture loaded from an asset, those that stream first.</summary>
    public IReadOnlyList<TextureResidency> List() => _backend?.List() ?? [];

    /// <summary>Loads all of a texture and keeps it until the request is disposed. Requests can take the memory over the budget.</summary>
    public TextureRequest Request(Texture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        TextureRequest request = null!;
        request = new(texture, _backend is null ? null : () => _backend.Release(request));
        if (_backend is null) request.Finish(whole: true);
        else _backend.Request(request);
        return request;
    }

    /// <summary>
    /// Loads what the main camera would see from another place, for a cut or a teleport about to happen. Those textures count
    /// as in view for <paramref name="seconds"/>. The nodes there have to be in the scene and visible.
    /// </summary>
    public void Prefetch(Vector3 position, Vector3 direction, float seconds = 3)
    {
        if (!(direction.LengthSquared() > 0)) throw new ArgumentException("The camera needs a direction to look in.", nameof(direction));
        if (!(seconds > 0)) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (_backend is null) return;
        _prefetched.Add(new(position, Vector3.Normalize(direction), seconds));
        IsSharp = false;
    }

    /// <summary>
    /// Completes when what the cameras and <see cref="Prefetch"/> see is as sharp as the budget lets it be: true, or false when
    /// <paramref name="seconds"/> pass first.
    /// </summary>
    public Task<bool> WaitUntilSharp(float seconds = 5)
    {
        if (!(seconds >= 0)) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (_backend is null) return Task.FromResult(true);
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiters.Add(new(done, seconds));
        return done.Task;
    }

    // What the streamer reads and reports

    /// <summary>How much larger than the screen the picture is that is about to be taken.</summary>
    internal float PictureScale { get; set; } = 1;
    internal long AutomaticBudget { get; set; } = long.MaxValue;
    internal IReadOnlyList<Prefetched> Places => _prefetched;

    /// <summary>Whether a script waits for an answer, which has to come from this frame.</summary>
    internal bool IsWaiting => _waiters.Count + _prefetched.Count > 0;

    /// <summary>Ends a frame in which the streamer looked at everything the cameras see.</summary>
    internal void EndFrame()
    {
        var tick = Environment.TickCount64;
        // Equal runs have to end their waits in the same frame, so there a frame counts as a sixtieth of a second.
        _seconds += Synchronous ? 1 / 60d : (tick - _tick) / 1000d;
        _tick = tick;
        _waiters.RemoveAll(waiter =>
        {
            if (!IsSharp && _seconds < (waiter.Until ??= _seconds + waiter.Seconds)) return false;
            waiter.Done.TrySetResult(IsSharp);
            return true;
        });
        _prefetched.RemoveAll(place => _seconds >= (place.Until ??= _seconds + place.Seconds));
    }

    /// <summary>Back to the state of a new game: what a script set ends with its session.</summary>
    internal void Reset(bool synchronous)
    {
        _budget = null;
        Enabled = true;
        UploadBytesPerFrame = DefaultUpload;
        Synchronous = synchronous;
        _prefetched.Clear();
        foreach (var waiter in _waiters) waiter.Done.TrySetResult(false);
        _waiters.Clear();
        PictureScale = 1;
        PeakMilliseconds = 0;
    }
}
