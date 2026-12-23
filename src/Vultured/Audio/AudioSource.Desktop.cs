namespace Vultured;

public sealed partial class AudioSource
{
    private readonly AudioVoice _voice;
    private readonly AudioStream? _stream;
    private bool _disposed;

    public AudioSource(AudioDevice device, SoundBuffer buffer) : this(device, new PcmInput(buffer.Pcm)) { }

    /// <summary>A voice for <paramref name="stream"/>, which belongs to this source alone until it is disposed.</summary>
    public AudioSource(AudioDevice device, AudioStream stream) : this(device, (IAudioInput)stream)
    {
        _stream = stream;
        stream.Waits = device.IsOffline;
    }

    private AudioSource(AudioDevice device, IAudioInput input)
    {
        _device = device;
        _voice = new(input);
        Apply();
        device.Add(this, _voice);
    }

    public bool IsPlaying => _voice.State == VoiceState.Playing;

    /// <summary>Starts from the beginning, restarting the sound when it is already playing, or resumes a paused one.</summary>
    public void Play()
    {
        if (_disposed) return;
        lock (_device.Renderer.Sync)
        {
            if (_voice.State != VoiceState.Paused) _heard = false;
            _voice.Play();
        }
    }

    public void Pause()
    {
        lock (_device.Renderer.Sync) _voice.Pause();
    }

    public void Stop()
    {
        lock (_device.Renderer.Sync) _voice.Stop();
    }

    internal void Apply()
    {
        lock (_device.Renderer.Sync)
        {
            if (_stream is not null)
            {
                _stream.Positioned = _position is not null;
                _stream.SetLoop(_loop);
            }
            _voice.Bus = _bus;
            _voice.Loop = _loop;
            _voice.Gain = _gain;
            _voice.Pitch = _pitch;
            _voice.LowPass = _lowPass;
            _voice.Occlusion = OcclusionState;
            _voice.Position = _position;
            _voice.ReferenceDistance = _referenceDistance;
            _voice.MaxDistance = _maxDistance;
            _voice.Rolloff = _rolloff;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
        _device.Remove(this, _voice);
    }
}
