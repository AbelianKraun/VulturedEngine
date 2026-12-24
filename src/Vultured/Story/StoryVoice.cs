using System.Numerics;

namespace Vultured;

/// <summary>A recording played while it is decoded, and the clock of what is shown with it.</summary>
internal sealed class StoryVoice : IDisposable
{
    private readonly AudioStream _stream;
    private readonly AudioSource _source;
    private readonly bool _fixedClock;
    private bool _paused, _resumes;

    private StoryVoice(AppServices app, string key, Node? at, string bus)
    {
        _stream = app.OpenAudioStream(key);
        _source = new(app.Audio, _stream) { Bus = bus, Owner = at, Position = at?.WorldMatrix.Translation };
        _fixedClock = app.IsDeterministic;
        _source.Play();
    }

    internal bool IsPlaying => _source.IsPlaying;

    /// <summary>Starts a recording, or reports why it cannot be played and returns null.</summary>
    public static StoryVoice? Play(AppServices app, string key, Node? at = null, string bus = AudioMixer.VoiceBus)
    {
        try { return new(app, key, at, bus); }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or KeyNotFoundException
            or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            app.Problems.Report($"The voice '{key}' cannot be played. {error.Message}", at);
            return null;
        }
    }

    public double Elapsed { get; private set; }

    /// <summary>Over, or never going to be heard. A fixed-step run counts the length of the file alone, so that every run is the same.</summary>
    public bool IsFinished => _stream.Error is not null || !_fixedClock && Elapsed > 0.1 && !_source.IsPlaying
        || _stream.Duration is > 0 and var length && Elapsed >= length;

    public void Update(float seconds)
    {
        Elapsed += seconds;
        if (_source.Owner is { } node) _source.Position = node.WorldMatrix.Translation;
    }

    public void Pause(bool paused)
    {
        if (paused == _paused) return;
        _paused = paused;
        // One that is over stays so: playing it would begin again.
        if (paused && (_resumes = _source.IsPlaying)) _source.Pause();
        else if (!paused && _resumes) _source.Play();
    }

    public void Dispose()
    {
        _source.Dispose();
        _stream.Dispose();
    }
}

/// <summary>
/// Shows virtual cameras for a conversation or a cutscene and gives the game its own camera back. A camera that is
/// disabled in the scene, so that the game never shows it by itself, is enabled only while it is on.
/// </summary>
internal sealed class StoryShots(Scene scene)
{
    private VirtualCamera? _shown, _before;
    private CameraPose? _still;
    private bool _woken;

    public void Show(Node camera, float seconds, Animation.EaseType? ease = null)
    {
        var director = scene.Cameras;
        if (_shown is null)
        {
            _before = director.Pinned;
            // Without a virtual camera of its own the game's camera would stay where the last shot left it.
            _still = director.Live is null ? CameraPose.Of(scene.MainCamera) : null;
        }
        director.BlendTo(camera, seconds, ease);
        var next = camera.Runtime.VirtualCamera!;
        if (next == _shown) return;
        Sleep();
        _shown = next;
        if (_woken = !next.Enabled) next.Enabled = true;
    }

    /// <summary>Goes back to what was shown before the first shot, unless the game has chosen another camera since.</summary>
    public void End(float seconds = 0)
    {
        if (_shown is null) return;
        var director = scene.Cameras;
        if (director.Pinned is null || director.Pinned == _shown)
        {
            if (_before is { } before && before.Node.Runtime.VirtualCamera == before) director.BlendTo(before.Node, seconds);
            else director.Release(seconds);
            if (_still is { } pose) pose.Show(scene.MainCamera);
        }
        Sleep();
        (_shown, _before, _still) = (null, null, null);
    }

    /// <summary>Disables the camera shown so far again, unless it went from the scene.</summary>
    private void Sleep()
    {
        if (_woken && _shown is { } shown && shown.Node.Runtime.VirtualCamera == shown) shown.Enabled = false;
        _woken = false;
    }
}
