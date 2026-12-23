namespace Vultured;

/// <summary>How <see cref="MusicPlayer.Play"/> plays a file.</summary>
public sealed record MusicOptions
{
    /// <summary>Loudness as a factor, on top of the bus.</summary>
    public float Volume { get; init; } = 1;
    /// <summary>Plays the file again and again. False plays it once.</summary>
    public bool Loop { get; init; } = true;
    /// <summary>Seconds into the file where the loop begins. What lies before is an intro that plays once.</summary>
    public double LoopStart { get; init; }
    /// <summary>Seconds into the file where the loop ends. 0 is the end of the file.</summary>
    public double LoopEnd { get; init; }
    /// <summary>Seconds into the file to start from.</summary>
    public double StartAt { get; init; }
    /// <summary>Seconds in which the previous track fades out and this one in. 0 changes at once.</summary>
    public float Crossfade { get; init; } = 1;
    /// <summary>The mixer bus the music plays on.</summary>
    public string Bus { get; init; } = AudioMixer.MusicBus;

    public void Validate()
    {
        AudioMixerSettings.Range(Volume, "The music volume", 0, AudioBusSettings.MaxVolume);
        AudioMixerSettings.Range(Crossfade, "The crossfade in seconds", 0, 60);
        if (!double.IsFinite(LoopStart) || LoopStart < 0 || !double.IsFinite(LoopEnd) || LoopEnd < 0 || LoopEnd > 0 && LoopEnd <= LoopStart)
            throw new ArgumentException("Loop points are seconds from the start of the file, the end after the start.");
        if (!double.IsFinite(StartAt) || StartAt < 0) throw new ArgumentException("Music starts at zero or more seconds into the file.");
        ArgumentNullException.ThrowIfNull(Bus);
    }
}

/// <summary>
/// Plays one music file at a time, as <c>App.Music</c>, and fades from one to the next. Files are streamed. The music
/// belongs to the game and not to a scene, so it plays on while scenes change; fades run in real time.
/// </summary>
public sealed class MusicPlayer
{
    private readonly AudioDevice _device;
    private readonly List<MusicTrack> _tracks = [];

    internal MusicPlayer(AudioDevice device) => _device = device;

    /// <summary>Opens a file of the game by its key. The running scene sets it.</summary>
    internal Func<string, AudioStream>? Open { get; set; }

    /// <summary>The track that plays or fades in; null when none does or it has ended.</summary>
    public MusicTrack? Current => _tracks is [.., { Leaving: false } track] ? track : null;

    /// <summary>
    /// Plays <paramref name="key"/>, a file under Assets, and fades out what played before. A track that already plays goes
    /// on without a break, so every scene can ask for its music. Either way the music is no longer paused.
    /// </summary>
    /// <exception cref="FileNotFoundException">There is no such file.</exception>
    public MusicTrack Play(string key, MusicOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        options ??= new();
        options.Validate();
        if (Current is { } playing && playing.Key == key && playing.Options == options)
        {
            Resume();
            return playing;
        }
        var stream = (Open ?? throw new InvalidOperationException("Music needs a running scene to load it from."))(key);
        return Add(new(key, options, stream, _device));
    }

    /// <summary>Plays samples the script made, such as those of <see cref="ToneSynth"/>, as <see cref="Play(string, MusicOptions?)"/> plays a file.</summary>
    public MusicTrack Play(PcmData pcm, MusicOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(pcm);
        options ??= new();
        options.Validate();
        return Add(new("", options, _device.CreateStream(pcm), _device));
    }

    private MusicTrack Add(MusicTrack track)
    {
        // Nothing to cross with: the first track, and one that takes over from paused music, starts at its volume.
        var fade = _tracks.Count == 0 || IsPaused ? 0 : track.Options.Crossfade;
        IsPaused = false;
        foreach (var other in _tracks) other.Leave(fade);
        track.Enter(fade);
        _tracks.Add(track);
        Update(0);
        return track;
    }

    /// <summary>Fades the music out and ends it.</summary>
    public void Stop(float seconds = 1)
    {
        AudioMixerSettings.Range(seconds, "The fade in seconds", 0, 60);
        foreach (var track in _tracks) track.Leave(seconds);
        Update(0);
    }

    /// <summary>Holds the music where it is until <see cref="Resume"/>.</summary>
    public void Pause()
    {
        IsPaused = true;
        foreach (var track in _tracks) track.Source.Pause();
    }

    public void Resume()
    {
        if (!IsPaused) return;
        IsPaused = false;
        foreach (var track in _tracks) track.Source.Play();
    }

    public bool IsPaused { get; private set; }

    internal void Update(float seconds)
    {
        if (IsPaused && seconds > 0) return;
        for (var index = _tracks.Count - 1; index >= 0; index--)
        {
            if (_tracks[index].Update(seconds)) continue;
            _tracks[index].Dispose();
            _tracks.RemoveAt(index);
        }
        if (_tracks.Count == 0) IsPaused = false;
    }
}

/// <summary>A piece of music that <see cref="MusicPlayer"/> plays.</summary>
public sealed class MusicTrack
{
    private readonly AudioStream _stream;
    // Position in the fade, 0 silent to 1, and its change per second.
    private float _fade = 1, _rate;

    internal MusicTrack(string key, MusicOptions options, AudioStream stream, AudioDevice device)
    {
        (Key, Options, _stream) = (key, options, stream);
        stream.LoopStart = 0;
        stream.LoopEnd = options.LoopEnd;
        stream.LoopStart = options.LoopStart;
        if (options.StartAt > 0) stream.Seek(options.StartAt);
        Source = new(device, stream) { Bus = options.Bus, Loop = options.Loop, Gain = 0 };
        Volume = options.Volume;
    }

    /// <summary>The file, or an empty string for samples from a script.</summary>
    public string Key { get; }
    public MusicOptions Options { get; }

    /// <summary>Loudness as a factor, on top of the bus and the fade.</summary>
    public float Volume { get; set; }

    /// <summary>Length of the file in seconds; 0 until it has been opened.</summary>
    public double Duration => _stream.Duration;

    /// <summary>Where the music is in the file, in seconds.</summary>
    public double Position => _stream.Position;

    public void Seek(double seconds) => _stream.Seek(seconds);

    public bool IsPlaying => Source.IsPlaying;

    /// <summary>How much of the volume the fade lets through now, from 0 to 1.</summary>
    public float Fade => MathF.Sin(_fade * MathF.PI / 2);

    /// <summary>Why the file does not play, or null.</summary>
    public string? Error => _stream.Error;

    internal AudioSource Source { get; }
    internal bool Leaving { get; private set; }

    internal void Enter(float seconds)
    {
        (_fade, _rate) = seconds <= 0 ? (1, 0) : (0, 1 / seconds);
        Source.Gain = Volume * Fade;
        Source.Play();
    }

    internal void Leave(float seconds)
    {
        // A second fade never makes the first one longer.
        var rate = seconds <= 0 ? float.NegativeInfinity : -1 / seconds;
        _rate = Leaving ? MathF.Min(_rate, rate) : rate;
        Leaving = true;
    }

    /// <summary>False when the track is over.</summary>
    internal bool Update(float seconds)
    {
        if (float.IsInfinity(_rate)) return false;
        _fade = Math.Clamp(_fade + _rate * seconds, 0, 1);
        Source.Gain = Volume * Fade;
        return !(Leaving && _fade <= 0) && Source.IsPlaying;
    }

    internal void Dispose()
    {
        Source.Dispose();
        _stream.Dispose();
    }
}
