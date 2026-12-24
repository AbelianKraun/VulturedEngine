using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

/// <summary>
/// The pictures and clips of <c>App.Captures</c> in the browser, which offers each file as a download. A picture without the
/// HUD of another size than the window's is drawn at its own size for a few frames, as on desktop; MediaRecorder encodes the clips.
/// </summary>
internal sealed partial class WebCaptures(string game) : ICaptureHost
{
    /// <summary>Frames a picture of another size is drawn for, so that fog and clouds fill their history.</summary>
    private const int SettleFrames = 8;
    /// <summary>A page may use less graphics memory than a program: two 4K frames of each side.</summary>
    private const long MostPixels = 3840L * 2160 * 4;

    private sealed record Shot(int Id, PictureSettings Settings, Texture? Logo, int Width, int Height, bool Supersampled)
    {
        public int DrawnWidth => Supersampled ? Width * 2 : Width;
        public int DrawnHeight => Supersampled ? Height * 2 : Height;
    }

    private readonly Queue<Shot> _shots = [];
    private readonly Dictionary<int, Action<CaptureResult?, string?>> _pictures = [];
    private readonly Dictionary<int, Take> _takes = [];
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);
    private Shot? _shot;
    private int _frames, _next;

    public (int Width, int Height) Screen { get; private set; } = (1280, 720);
    public string Game => game;

    public void TakePicture(PictureSettings settings, Texture? logo, string? directory, Action<CaptureResult?, string?> done)
    {
        var (width, height) = settings.IncludeHud ? Screen : settings.Size(Screen.Width, Screen.Height);
        var (fitWidth, fitHeight, supersampled) = PictureLimits.Fit(width, height, settings.Supersampled, CaptureLimit(), MostPixels);
        if ((fitWidth, fitHeight) != (width, height)) Log.Warning($"A picture of {width}x{height} is more than the browser draws: it becomes {fitWidth}x{fitHeight}.");
        else if (supersampled != settings.Supersampled) Log.Warning($"A supersampled picture of {width}x{height} is more than the browser draws: it is drawn at its own size.");
        var id = ++_next;
        _pictures[id] = (result, error) => done(result is null ? null : result with { Width = fitWidth, Height = fitHeight }, error);
        _shots.Enqueue(new(id, settings, logo, fitWidth, fitHeight, supersampled));
    }

    /// <summary>The size of the picture drawn this frame. Runs before the frame draws anything.</summary>
    internal (int Width, int Height) Begin(int width, int height)
    {
        Screen = (width, height);
        if (_shot is null && _shots.TryDequeue(out _shot))
        {
            _frames = _shot.Settings.IncludeHud ? 1 : SettleFrames;
            if (!_shot.Settings.IncludeHud) CaptureSize(_shot.DrawnWidth, _shot.DrawnHeight);
        }
        return IsPhoto ? (_shot!.DrawnWidth, _shot.DrawnHeight) : (width, height);
    }

    /// <summary>Whether this frame draws a picture without the HUD, at the picture's own size.</summary>
    internal bool IsPhoto => _shot is { Settings.IncludeHud: false };

    /// <summary>Takes the picture once it has settled, with its frame and logo in place of what the game draws over the scene.</summary>
    internal void Draw(Canvas2D canvas)
    {
        if (_shot is not { } shot) return;
        if (IsPhoto) canvas.Geometry.BeginFrame(new(shot.DrawnWidth, shot.DrawnHeight), 1);
        if (--_frames > 0) return;
        if (IsPhoto && shot.Settings.Frame.Draws) PhotoFrameArt.Draw(canvas, canvas.Size, shot.Settings.Frame, shot.Logo);
        CapturePicture(shot.Id, shot.Width, shot.Height, true, NewName(shot.Settings.FileName));
    }

    internal void End()
    {
        if (_shot is null || _frames > 0) return;
        _shot = null;
        CaptureSize(0, 0);
    }

    public IClipTake Record(ClipSettings settings, string? directory, double? keep, Action<string> failed)
    {
        var (width, height) = settings.Size(Screen.Width, Screen.Height);
        var id = ++_next;
        var encoder = RecordClip(id, width, height, settings.FrameRate, settings.BitsPerSecond(width, height), settings.Audio, settings.IncludeHud, settings.Format.ToString(), keep ?? 0);
        // The browser answers at once, so whoever asked learns of it as an exception.
        if (encoder.StartsWith('!')) throw new NotSupportedException(encoder[1..]);
        return _takes[id] = new(this, id, width, height, encoder, () => NewName(settings.FileName), failed);
    }

    /// <summary>A file is on its way to the player's downloads, or an error says why not.</summary>
    internal void Answer(int id, string path, double bytes, double seconds, int frames, string error)
    {
        var result = error.Length > 0 ? null : new CaptureResult(path, 0, 0, (long)bytes) { Seconds = seconds, Frames = frames };
        if (result is not null) Log.Info($"Download: {path}");
        if (_pictures.Remove(id, out var done)) done(result, result is null ? error : null);
        else if (_takes.TryGetValue(id, out var take)) take.Answer(result, error);
    }

    /// <summary>The browser would number equal names itself, without telling which it chose.</summary>
    private string NewName(string? given)
    {
        var name = given ?? CaptureNames.Now(game);
        foreach (var bad in "/\\:*?\"<>|") name = name.Replace(bad, '_');
        var free = name;
        for (var number = 2; !_names.Add(free); number++) free = $"{name} ({number})";
        return free;
    }

    private sealed class Take(WebCaptures host, int id, int width, int height, string encoder, Func<string> name, Action<string> failed) : IClipTake
    {
        private readonly long _began = System.Diagnostics.Stopwatch.GetTimestamp();
        private readonly Queue<Action<CaptureResult?, string?>> _waiting = [];

        public double Seconds => System.Diagnostics.Stopwatch.GetElapsedTime(_began).TotalSeconds;
        public ClipStats Stats => new(encoder, ClipFrames(id), 0, 0, 0);

        public void Save(Action<CaptureResult?, string?> done)
        {
            _waiting.Enqueue(done);
            SaveClip(id, name());
        }

        public void Cancel()
        {
            CancelClip(id);
            host._takes.Remove(id);
        }

        public void Answer(CaptureResult? result, string error)
        {
            if (_waiting.TryDequeue(out var done)) done(result is null ? null : result with { Width = width, Height = height, Encoder = encoder }, result is null ? error : null);
            else if (result is null) failed(error);
        }
    }

    [JSImport("captureLimit", "vulturedWeb")]
    private static partial int CaptureLimit();
    [JSImport("captureSize", "vulturedWeb")]
    private static partial void CaptureSize(int width, int height);
    [JSImport("capturePicture", "vulturedWeb")]
    private static partial void CapturePicture(int id, int width, int height, bool hud, string name);
    [JSImport("recordClip", "vulturedWeb")]
    private static partial string RecordClip(int id, int width, int height, int rate, double bitrate, bool audio, bool hud, string format, double keep);
    [JSImport("clipFrames", "vulturedWeb")]
    private static partial int ClipFrames(int id);
    [JSImport("saveClip", "vulturedWeb")]
    private static partial void SaveClip(int id, string name);
    [JSImport("cancelClip", "vulturedWeb")]
    private static partial void CancelClip(int id);
}
