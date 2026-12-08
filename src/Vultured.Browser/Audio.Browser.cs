using System.Numerics;

namespace Vultured;

/// <summary>The browser's sound output, implemented by the player with Web Audio.</summary>
internal interface IWebAudio
{
    int AddBuffer(PcmData pcm);
    void ReleaseBuffer(int buffer);
    int AddVoice(int buffer);
    /// <summary>Applies the gain after attenuation, the pitch, looping and, for a positioned voice, its place.</summary>
    void SetVoice(int voice, float gain, float pitch, bool loop, bool spatial, Vector3 position);
    void Play(int voice);
    void Pause(int voice);
    void Stop(int voice);
    bool IsPlaying(int voice);
    void ReleaseVoice(int voice);
    void SetMasterGain(float gain);
    void SetListener(Vector3 position, Vector3 forward, Vector3 up);
}

/// <summary>
/// The Web Audio output and the listener. The page starts audio on the first click or key press in the canvas or on
/// <b>Enable audio</b>: browsers keep a page silent until then. Loops started before keep playing from then on.
/// </summary>
public sealed class AudioDevice
{
    private readonly IWebAudio? _backend;
    private readonly List<AudioSource> _sources = [];
    private float _masterGain = 1f;

    internal AudioDevice(IWebAudio? backend) => _backend = backend;

    internal IWebAudio? Backend => _backend;
    public bool IsAvailable => _backend is not null;
    public string? DeviceName => IsAvailable ? "Web Audio" : null;

    /// <summary>Where the listener stands; spatial sources attenuate with their distance from it.</summary>
    public Vector3 ListenerPosition { get; private set; }

    /// <summary>Overall volume, 0 and up. 1 leaves sources unchanged.</summary>
    public float MasterGain
    {
        get => _masterGain;
        set
        {
            _masterGain = Math.Max(value, 0f);
            _backend?.SetMasterGain(_masterGain);
        }
    }

    /// <summary>Moves the listener, in world space. <paramref name="forward"/> and <paramref name="up"/> need not be normalized.</summary>
    public void SetListener(Vector3 position, Vector3 forward, Vector3 up)
    {
        ListenerPosition = position;
        _backend?.SetListener(position, forward, up);
        foreach (var source in _sources)
            if (source.Position is not null) source.Apply();
    }

    internal void Add(AudioSource source) => _sources.Add(source);
    internal void Remove(AudioSource source) => _sources.Remove(source);
}

/// <summary>PCM audio decoded into a Web Audio buffer. Mono buffers can be positioned in 3D; stereo ones play as they are.</summary>
public sealed class SoundBuffer : IDisposable
{
    private readonly AudioDevice _device;

    internal int Handle { get; private set; }
    public float Duration { get; }

    public SoundBuffer(AudioDevice device, PcmData pcm)
    {
        _device = device;
        Duration = pcm.Duration;
        Handle = device.Backend?.AddBuffer(pcm) ?? 0;
    }

    public static SoundBuffer FromWav(AudioDevice device, ReadOnlySpan<byte> wav) => new(device, WavFile.Parse(wav));

    public void Dispose()
    {
        if (Handle == 0) return;
        _device.Backend?.ReleaseBuffer(Handle);
        Handle = 0;
    }
}

/// <summary>
/// One playing voice. Spatial voices pan with the listener's orientation and attenuate with the same
/// inverse-distance-clamped law as the desktop OpenAL device.
/// </summary>
public sealed class AudioSource : IDisposable
{
    private readonly AudioDevice _device;
    private int _handle;
    private bool _loop;
    private float _gain = 1f;
    private float _pitch = 1f;
    private Vector3? _position;
    private float _referenceDistance = 1f;
    private float _maxDistance = 50f;
    private float _rolloff = 1f;

    public AudioSource(AudioDevice device, SoundBuffer buffer)
    {
        _device = device;
        if (device.Backend is not { } backend || buffer.Handle == 0) return;
        _handle = backend.AddVoice(buffer.Handle);
        device.Add(this);
        Apply();
    }

    public bool Loop { get => _loop; set { _loop = value; Apply(); } }

    /// <summary>Volume, 0 and up. Distance attenuation applies on top of it.</summary>
    public float Gain { get => _gain; set { _gain = Math.Max(value, 0f); Apply(); } }

    /// <summary>Playback speed and pitch multiplier. 1 is unchanged.</summary>
    public float Pitch { get => _pitch; set { _pitch = Math.Max(value, 0.01f); Apply(); } }

    /// <summary>World position of a 3D sound. Null plays the sound flat, at full volume in the head.</summary>
    public Vector3? Position { get => _position; set { _position = value; Apply(); } }

    /// <summary>Distance up to which the sound is not attenuated.</summary>
    public float ReferenceDistance { get => _referenceDistance; set { _referenceDistance = Math.Max(value, 0.001f); Apply(); } }

    /// <summary>Distance beyond which the sound stops getting quieter.</summary>
    public float MaxDistance { get => _maxDistance; set { _maxDistance = Math.Max(value, 0f); Apply(); } }

    /// <summary>How quickly volume falls with distance. 0 disables attenuation, 1 is the inverse-distance law.</summary>
    public float RolloffFactor { get => _rolloff; set { _rolloff = Math.Max(value, 0f); Apply(); } }

    public bool IsPlaying => Live && _device.Backend!.IsPlaying(_handle);

    /// <summary>The gain the voice plays at now: <see cref="Gain"/> attenuated by the distance to the listener.</summary>
    public float EffectiveGain => _position is { } position
        ? _gain * AudioAttenuation.InverseClamped(Vector3.Distance(position, _device.ListenerPosition), _referenceDistance, _maxDistance, _rolloff)
        : _gain;

    private bool Live => _handle != 0;

    /// <summary>Starts from the beginning, restarting the sound when it is already playing, or resumes a paused one.</summary>
    public void Play()
    {
        if (Live) _device.Backend!.Play(_handle);
    }

    public void Pause()
    {
        if (Live) _device.Backend!.Pause(_handle);
    }

    public void Stop()
    {
        if (Live) _device.Backend!.Stop(_handle);
    }

    internal void Apply()
    {
        if (Live) _device.Backend!.SetVoice(_handle, EffectiveGain, _pitch, _loop, _position is not null, _position ?? default);
    }

    public void Dispose()
    {
        if (!Live) return;
        _device.Backend!.ReleaseVoice(_handle);
        _device.Remove(this);
        _handle = 0;
    }
}
