namespace Vultured;

/// <summary>What a host does for <see cref="Captures"/>. It answers on the game's thread.</summary>
internal interface ICaptureHost
{
    (int Width, int Height) Screen { get; }
    /// <summary>What names a file without a name of its own.</summary>
    string Game { get; }
    void TakePicture(PictureSettings settings, Texture? logo, string? directory, Action<CaptureResult?, string?> done);
    /// <summary>Starts to record. With <paramref name="keep"/> the recording holds only that many last seconds.</summary>
    /// <param name="failed">It broke off by itself.</param>
    IClipTake Record(ClipSettings settings, string? directory, double? keep, Action<string> failed);
}

/// <summary>A recording in progress.</summary>
internal interface IClipTake
{
    double Seconds { get; }
    ClipStats Stats { get; }
    /// <summary>Writes the file. It ends the recording, except one that holds the last seconds, which goes on.</summary>
    void Save(Action<CaptureResult?, string?> done);
    /// <summary>Ends the recording without a file.</summary>
    void Cancel();
}

/// <summary>
/// Pictures and video clips of the game, as <c>App.Captures</c>. They show the game's picture without the editor or
/// debug UI around it, and work the same in the desktop player and the browser, which offers the files as downloads.
/// The recording goes on when the game loads another scene.
/// </summary>
public sealed class Captures
{
    private readonly ICaptureHost? _host;
    private readonly Func<string?>? _saves;
    private readonly ScriptEvent<CaptureResult> _pictureSaved = new(), _clipSaved = new();
    private readonly ScriptEvent<string> _failed = new();
    private IClipTake? _clip, _kept;

    /// <param name="saves">The folder of the game's saves.</param>
    internal Captures(ICaptureHost? host, Func<string?>? saves = null) => (_host, _saves) = (host, saves);

    /// <summary>A folder of your choice in place of the ones of <see cref="CaptureFolder"/>, or null. The browser has no folders.</summary>
    public string? Directory { get; set; }

    /// <summary>A picture is on the disk. A handler that a behaviour adds goes away with it, as for the other events.</summary>
    public event Action<CaptureResult> PictureSaved { add => _pictureSaved.Add(value); remove => _pictureSaved.Remove(value); }
    /// <summary>A clip is on the disk.</summary>
    public event Action<CaptureResult> ClipSaved { add => _clipSaved.Add(value); remove => _clipSaved.Remove(value); }
    /// <summary>A picture or clip could not be made, with the reason.</summary>
    public event Action<string> Failed { add => _failed.Add(value); remove => _failed.Remove(value); }

    /// <summary>Pictures asked for and not saved yet.</summary>
    public int PendingPictures { get; private set; }
    public bool TakingPicture => PendingPictures > 0;

    /// <summary>Takes a picture of the next frames and saves it as a PNG, without a menu. The game goes on while the file is written.</summary>
    /// <returns>The saved file. The task fails with an <see cref="IOException"/> that says why when there is none.</returns>
    /// <exception cref="ArgumentException">A setting is out of range.</exception>
    /// <exception cref="InvalidOperationException">The scene runs without a screen.</exception>
    public Task<CaptureResult> TakePicture(PictureSettings? settings = null) => TakePicture(settings, Task.CompletedTask);

    // Pictures that wait for something, such as textures on their way.
    private readonly List<(Task Ready, Action Take)> _waiting = [];

    /// <summary>Takes the pictures whose wait is over, or all that wait.</summary>
    internal void TakeWaiting(bool all = false)
    {
        for (var index = 0; index < _waiting.Count;)
        {
            var (ready, take) = _waiting[index];
            if (!all && !ready.IsCompleted) index++;
            else
            {
                _waiting.RemoveAt(index);
                take();
            }
        }
    }

    /// <summary>The size a picture gets, as a share of the height of the screen.</summary>
    internal float HeightOf(PictureSettings settings)
    {
        var (width, height) = Host.Screen;
        return settings.IncludeHud ? 1 : settings.Size(width, height).Height / (float)Math.Max(1, height);
    }

    /// <param name="ready">What the picture waits for; <see cref="TakeWaiting"/> looks.</param>
    internal Task<CaptureResult> TakePicture(PictureSettings? settings, Task ready)
    {
        settings ??= new();
        settings.Validate();
        var host = Host;
        var logo = settings.Frame.Logo is { } key ? Logo(key) : null;
        PendingPictures++;
        return Answer(_pictureSaved, done =>
        {
            if (ready.IsCompleted) Take();
            else _waiting.Add((ready, Take));

            void Take() => host.TakePicture(settings, logo, Folder(settings.Folder), (result, error) =>
            {
                PendingPictures--;
                done(result, error);
            });
        });
    }

    /// <summary>Gives the textures under Assets/ of the active scene.</summary>
    internal Func<string, Texture?>? ResolveLogo { get; set { (field, _logo) = (value, null); } }
    private (string Key, Texture? Texture)? _logo;

    /// <summary>The texture of a logo, or null, with a warning, when the game does not have it.</summary>
    internal Texture? Logo(string key)
    {
        if (_logo is { } known && known.Key == key) return known.Texture;
        Texture? texture = null;
        try { texture = ResolveLogo?.Invoke(key); }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException)
        {
            Log.Warning($"The photo goes without its logo '{key}': {error.Message}");
        }
        _logo = (key, texture);
        return texture;
    }

    public bool IsRecording => _clip is not null;
    /// <summary>Length of the running clip in seconds.</summary>
    public double ClipSeconds => _clip?.Seconds ?? 0;
    /// <summary>The running clip, or else the one that <see cref="KeepLast"/> holds.</summary>
    public ClipStats Stats => (_clip ?? _kept)?.Stats ?? default;

    /// <summary>Starts to record the game with its sound, until <see cref="StopClip"/>.</summary>
    /// <exception cref="InvalidOperationException">A clip is running already, or the scene runs without a screen.</exception>
    public void StartClip(ClipSettings? settings = null)
    {
        settings ??= new();
        settings.Validate();
        if (_clip is not null) throw new InvalidOperationException("A clip is being recorded already. Stop it first.");
        IClipTake? take = null;
        take = Host.Record(settings, Folder(settings.Folder, video: true), null, error =>
        {
            if (_clip == take) _clip = null;
            Fail(error);
        });
        _clip = take;
    }

    /// <summary>Ends the clip and saves it.</summary>
    /// <returns>The saved file, as for <see cref="TakePicture"/>.</returns>
    /// <exception cref="InvalidOperationException">No clip is running.</exception>
    public Task<CaptureResult> StopClip()
    {
        var clip = _clip ?? throw new InvalidOperationException("No clip is being recorded.");
        _clip = null;
        return Answer(_clipSaved, clip.Save);
    }

    /// <summary>Ends the clip without saving it.</summary>
    public void CancelClip()
    {
        _clip?.Cancel();
        _clip = null;
    }

    /// <summary>Seconds that <see cref="KeepLast"/> holds, or 0.</summary>
    public float KeptSeconds { get; private set; }

    /// <summary>
    /// Records all the time and holds the last seconds in memory, for <see cref="SaveLast"/> after something worth keeping.
    /// It can run beside a clip. Calling it again starts afresh with the new settings.
    /// </summary>
    /// <param name="seconds">From 1 to 300; 0 stops.</param>
    public void KeepLast(float seconds, ClipSettings? settings = null)
    {
        settings ??= new();
        settings.Validate();
        if (seconds != 0 && !(seconds is >= 1 and <= 300)) throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "Keep from 1 to 300 seconds, or 0 to stop.");
        if (seconds > 0 && settings.Format == ClipFormat.Images) throw new ArgumentException("The last seconds cannot be kept as pictures.", nameof(settings));
        _kept?.Cancel();
        _kept = null;
        KeptSeconds = 0;
        if (seconds == 0) return;
        IClipTake? take = null;
        take = Host.Record(settings, Folder(settings.Folder, video: true), seconds, error =>
        {
            if (_kept == take) (_kept, KeptSeconds) = (null, 0);
            Fail(error);
        });
        (_kept, KeptSeconds) = (take, seconds);
    }

    /// <summary>Saves the last seconds that <see cref="KeepLast"/> holds, and goes on holding.</summary>
    /// <returns>The saved file, as for <see cref="TakePicture"/>.</returns>
    /// <exception cref="InvalidOperationException"><see cref="KeepLast"/> is not running.</exception>
    public Task<CaptureResult> SaveLast() => _kept is { } kept ? Answer(_clipSaved, kept.Save)
        : throw new InvalidOperationException("Call KeepLast before SaveLast.");

    /// <summary>The session that owns this ends: a running clip is saved, and nothing is kept.</summary>
    internal void Close()
    {
        if (IsRecording) _ = StopClip();
        _kept?.Cancel();
        (_kept, KeptSeconds) = (null, 0);
    }

    private ICaptureHost Host => _host ?? throw new InvalidOperationException("Captures need a screen, which this host does not have.");

    private string? Folder(CaptureFolder folder, bool video = false) => Directory ?? CaptureFiles.Folder(folder, _host?.Game ?? "Vultured", _saves, video);

    private Task<CaptureResult> Answer(ScriptEvent<CaptureResult> saved, Action<Action<CaptureResult?, string?>> start)
    {
        // Awaiting scripts go on after the event, each in its own context.
        var source = new TaskCompletionSource<CaptureResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Whoever does not await the task still hears of a failure through the event.
        _ = source.Task.ContinueWith(static task => _ = task.Exception, TaskScheduler.Default);
        start((result, error) =>
        {
            if (result is not null)
            {
                saved.Raise(result);
                source.TrySetResult(result);
                return;
            }
            Fail(error!);
            source.TrySetException(new IOException(error));
        });
        return source.Task;
    }

    private void Fail(string error)
    {
        Log.Warning(error);
        _failed.Raise(error);
    }
}
