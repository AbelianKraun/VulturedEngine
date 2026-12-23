using System.Numerics;

namespace Vultured;

/// <summary>The browser's sound output, implemented by the player with Web Audio.</summary>
internal interface IWebAudio
{
    int AddBuffer(PcmData pcm);
    void ReleaseBuffer(int buffer);
    /// <summary>Keeps an encoded file for a voice that plays it while the browser decodes it.</summary>
    int AddStream(string file, byte[] bytes);
    void ReleaseStream(int stream);
    /// <summary>A voice of a buffer or a stream. With <paramref name="streamed"/> it waits for the page's sound and has loop points and a position.</summary>
    int AddVoice(int sound, bool streamed);
    void SetVoice(int voice, WebVoice state);
    void SetLoopPoints(int voice, double start, double end);
    void Play(int voice);
    void Pause(int voice);
    void Stop(int voice);
    void Seek(int voice, double seconds);
    bool IsPlaying(int voice);
    double Position(int voice);
    double Duration(int voice);
    /// <summary>Why the browser does not play the voice's file, or an empty string.</summary>
    string Error(int voice);
    void ReleaseVoice(int voice);
    /// <summary>Creates a bus or changes it. The bus it plays into is there already.</summary>
    void SetBus(WebBus bus);
    void RemoveBus(string name);
    /// <summary>The highest sample and the mean square of the last block of each bus (names separated by '\n').</summary>
    double[] ReadMeters(string names);
    void SetSurroundings(AcousticSurroundings surroundings);
    void SetMuted(bool muted);
    void SetListener(Vector3 position, Vector3 forward, Vector3 up);
}

/// <summary>What a voice does now. <see cref="Send"/> is its share of the surroundings' reverberation.</summary>
internal readonly record struct WebVoice(string Bus, float Gain, float Pitch, bool Loop, float LowPass, float Send, bool Spatial, Vector3 Position);

internal sealed record WebBus(string Name, string? Parent, float Volume, float LowPass, float HighPass, AudioReverbSettings? Reverb, AudioCompressorSettings? Compressor);

/// <summary>
/// The Web Audio output: the <see cref="Mixer"/>, the listener and the voices. The page starts audio on the first click or
/// key press in the canvas or on <b>Enable audio</b>: browsers keep a page silent until then. Loops and music started
/// before play from then on.
/// </summary>
public sealed partial class AudioDevice
{
    private readonly Dictionary<string, WebBus> _sent = new(StringComparer.Ordinal);
    private string? _names;
    private AcousticSurroundings _sentSurroundings;

    internal AudioDevice(IWebAudio backend) => Backend = backend;

    internal IWebAudio Backend { get; }
    public bool IsAvailable => true;
    public string? DeviceName => "Web Audio";

    /// <summary>Silences the page after the mixer, so meters and playback go on as if it were heard.</summary>
    public bool Muted
    {
        get;
        set
        {
            field = value;
            Backend.SetMuted(value);
        }
    }

    internal AudioStream CreateStream(PcmData pcm) => new(this, pcm);

    internal void Add(AudioSource source) => _sources.Add(source);
    internal void Remove(AudioSource source) => _sources.Remove(source);

    private void Listen(Vector3 forward, Vector3 up) => Backend.SetListener(ListenerPosition, forward, up);

    /// <summary>Once a frame, after <see cref="Update"/>: meters, ducking and transitions, then what changed goes to the page.</summary>
    internal void Flush(float seconds)
    {
        ReadMeters(seconds);
        Mixer.Advance(seconds);
        SendBuses();
        if (Surroundings != _sentSurroundings) Backend.SetSurroundings(_sentSurroundings = Surroundings);
        foreach (var source in _sources) source.Send();
    }

    internal void SendBuses()
    {
        // Parents before children.
        var order = Mixer.ChildrenFirst;
        for (var index = order.Length - 1; index >= 0; index--)
        {
            var bus = order[index];
            var state = new WebBus(bus.Name, bus.Parent?.Name, bus.EffectiveVolume, bus.EffectiveLowPass, bus.EffectiveHighPass, bus.Reverb, bus.Compressor);
            if (_sent.TryGetValue(bus.Name, out var sent) && sent == state) continue;
            if (sent is null) _names = null;
            _sent[bus.Name] = state;
            Backend.SetBus(state);
        }
        foreach (var name in _sent.Keys)
        {
            if (Mixer.Find(name) is not null) continue;
            _sent.Remove(name);
            _names = null;
            Backend.RemoveBus(name);
        }
    }

    // The meters fall and average as the desktop mixer's do.
    private void ReadMeters(float seconds)
    {
        if (_sent.Count == 0) return;
        var meters = Backend.ReadMeters(_names ??= string.Join('\n', _sent.Keys));
        var index = 0;
        foreach (var name in _sent.Keys)
        {
            var (peak, square) = ((float)meters[index], (float)meters[index + 1]);
            index += 2;
            Mixer.Find(name)?.Meter(peak, square, seconds);
        }
    }
}

/// <summary>PCM audio decoded into a Web Audio buffer. Mono buffers can be positioned in 3D; stereo ones play as they are.</summary>
public sealed class SoundBuffer : IDisposable
{
    private readonly AudioDevice _device;

    internal int Handle { get; private set; }
    internal bool IsMono { get; }
    public float Duration { get; }

    public SoundBuffer(AudioDevice device, PcmData pcm)
    {
        ArgumentNullException.ThrowIfNull(device);
        _device = device;
        Duration = pcm.Duration;
        IsMono = pcm.Channels == 1;
        Handle = device.Backend.AddBuffer(pcm);
    }

    public static SoundBuffer FromWav(AudioDevice device, ReadOnlySpan<byte> wav) => new(device, WavFile.Parse(wav));

    public void Dispose()
    {
        if (Handle == 0) return;
        _device.Backend.ReleaseBuffer(Handle);
        Handle = 0;
    }
}

/// <summary>
/// A sound file that the browser decodes while it plays, or the samples of a WAV: the desktop's stream. Which formats play
/// is up to the browser: MP3, M4A and Opus everywhere, OGG Vorbis and FLAC in most.
/// </summary>
public sealed class AudioStream : IDisposable
{
    private readonly AudioDevice _device;
    private readonly bool _isBuffer;
    private readonly int _sound;
    private double _loopStart, _loopEnd;
    private bool _disposed;

    internal AudioStream(AudioDevice device, string file, byte[] bytes)
    {
        _device = device;
        _sound = device.Backend.AddStream(file, bytes);
        Voice = device.Backend.AddVoice(_sound, streamed: true);
    }

    internal AudioStream(AudioDevice device, PcmData pcm)
    {
        _device = device;
        _isBuffer = true;
        IsMono = pcm.Channels == 1;
        _sound = device.Backend.AddBuffer(pcm);
        Voice = device.Backend.AddVoice(_sound, streamed: true);
    }

    internal int Voice { get; }
    internal bool IsMono { get; }

    /// <summary>Length in seconds. 0 until the browser has read the file.</summary>
    public double Duration => _disposed ? 0 : _device.Backend.Duration(Voice);

    /// <summary>Where playback is in the file, in seconds.</summary>
    public double Position => _disposed ? 0 : _device.Backend.Position(Voice);

    /// <summary>Where a looping stream goes back to, in seconds. What lies before it plays once, as an intro.</summary>
    public double LoopStart { get => _loopStart; set => SetLoop(value, _loopEnd); }

    /// <summary>Where a looping stream turns back, in seconds. 0 is the end of the file.</summary>
    public double LoopEnd { get => _loopEnd; set => SetLoop(_loopStart, value); }

    /// <summary>Why the file does not play, or null.</summary>
    public string? Error => !_disposed && _device.Backend.Error(Voice) is { Length: > 0 } error ? error : null;

    /// <summary>Goes on from <paramref name="seconds"/>.</summary>
    public void Seek(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (!_disposed) _device.Backend.Seek(Voice, seconds);
    }

    private void SetLoop(double start, double end)
    {
        if (!double.IsFinite(start) || start < 0 || !double.IsFinite(end) || end < 0 || end > 0 && end <= start)
            throw new ArgumentException("Loop points are seconds from the start of the file, the end after the start.");
        (_loopStart, _loopEnd) = (start, end);
        if (!_disposed) _device.Backend.SetLoopPoints(Voice, start, end);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _device.Backend.ReleaseVoice(Voice);
        if (_isBuffer) _device.Backend.ReleaseBuffer(_sound);
        else _device.Backend.ReleaseStream(_sound);
    }
}

public sealed partial class AudioSource
{
    private readonly AudioStream? _stream;
    private readonly bool _isMono;
    private int _voice;
    private WebVoice? _sent;

    public AudioSource(AudioDevice device, SoundBuffer buffer)
    {
        _device = device;
        _isMono = buffer.IsMono;
        _voice = device.Backend.AddVoice(buffer.Handle, streamed: false);
        device.Add(this);
    }

    /// <summary>A voice for <paramref name="stream"/>, which belongs to this source alone until it is disposed.</summary>
    public AudioSource(AudioDevice device, AudioStream stream)
    {
        _device = device;
        _isMono = stream.IsMono;
        _stream = stream;
        _voice = stream.Voice;
        device.Add(this);
    }

    public bool IsPlaying => _voice != 0 && _device.Backend.IsPlaying(_voice);

    /// <summary>Starts from the beginning, restarting the sound when it is already playing, or resumes a paused one.</summary>
    public void Play()
    {
        if (_voice == 0) return;
        _heard = false;
        _device.SendBuses(); // A sound of the first frame needs its bus.
        Send();
        _device.Backend.Play(_voice);
    }

    public void Pause()
    {
        if (_voice != 0) _device.Backend.Pause(_voice);
    }

    public void Stop()
    {
        if (_voice != 0) _device.Backend.Stop(_voice);
    }

    /// <summary>Changes go to the page once a frame.</summary>
    private void Apply() { }

    internal void Send()
    {
        if (_voice == 0) return;
        var bus = _device.Mixer.Route(_bus);
        // Only what the browser can place: a stereo clip plays as it is.
        var spatial = _position is not null && (_isMono || _stream is not null);
        // A centred mono sound is shared between the speakers, as on desktop.
        var gain = !bus.Heard ? 0 : spatial ? EffectiveGain : _gain * OcclusionState.Gain * (_isMono ? 0.70710678f : 1);
        var cutoff = AudioFilter.LowPass(_lowPass, OcclusionState.LowPass);
        if (spatial) cutoff = AudioFilter.LowPass(cutoff, _device.Surroundings.LowPass);
        var state = new WebVoice(bus.Name, gain, _pitch * bus.PathPitch, _loop, cutoff,
            spatial && _device.Surroundings.ReverbMix > 0 ? bus.PathVolume : 0, spatial, spatial ? _position!.Value : default);
        if (state == _sent) return;
        _sent = state;
        _device.Backend.SetVoice(_voice, state);
    }

    public void Dispose()
    {
        if (_voice == 0) return;
        // A stream releases its own voice.
        if (_stream is null) _device.Backend.ReleaseVoice(_voice);
        else _device.Backend.Stop(_voice);
        _device.Remove(this);
        _voice = 0;
    }
}
