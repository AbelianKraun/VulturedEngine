using System.Numerics;

namespace Vultured;

/// <summary>
/// The sound output: the <see cref="Mixer"/>, the listener and the voices. When no device can be opened Vultured runs
/// silent: <see cref="IsAvailable"/> is false, and sounds still play, end and move the meters.
/// </summary>
public sealed partial class AudioDevice : IDisposable
{
    private readonly AudioOutput? _output;

    internal AudioRenderer Renderer { get; }

    public bool IsAvailable => _output?.DeviceName is not null;

    /// <summary>Name of the opened output device, or null when running silent.</summary>
    public string? DeviceName => _output?.DeviceName;

    public AudioDevice() : this(output: true) { }

    /// <param name="output">False opens no device and mixes only when <see cref="Render"/> asks for it, as tests and deterministic runs do.</param>
    internal AudioDevice(bool output)
    {
        Renderer = new(Mixer);
        if (!output) return;
        _output = new AudioOutput(Renderer);
        // For automated runs: everything plays and the meters move, but the speakers stay silent.
        Muted = Environment.GetEnvironmentVariable("VULTURED_MUTE") is "1" or "true";
    }

    /// <summary>Silences the speakers after the mixer, so meters and playback go on as if it were heard.</summary>
    public bool Muted
    {
        get;
        set
        {
            field = value;
            _output?.SetMuted(value);
        }
    }

    /// <summary>Mixes the next <paramref name="seconds"/> without a device: interleaved stereo at <see cref="AudioRenderer.SampleRate"/>.</summary>
    internal float[] Render(double seconds)
    {
        var stereo = new float[(int)Math.Round(seconds * AudioRenderer.SampleRate) * 2];
        Renderer.Render(stereo);
        return stereo;
    }

    /// <summary>Whether nothing drives the mixer but <see cref="Render"/>.</summary>
    internal bool IsOffline => _output is null;

    internal void SetPaused(bool paused) => _output?.SetPaused(paused);

    /// <summary>Logs and returns false when the last OpenAL call failed.</summary>
    internal bool Check(string operation) => _output?.Check(operation) ?? true;

    internal void Add(AudioSource source, AudioVoice voice)
    {
        _sources.Add(source);
        Renderer.Add(voice);
    }

    internal void Remove(AudioSource source, AudioVoice voice)
    {
        _sources.Remove(source);
        Renderer.Remove(voice);
    }

    internal AudioStream CreateStream(PcmData pcm) => new(pcm);

    private void Listen(Vector3 forward, Vector3 up)
    {
        var right = Vector3.Cross(forward, up);
        Renderer.Listener = new(ListenerPosition, right.LengthSquared() > 1e-12f ? Vector3.Normalize(right) : Vector3.UnitX)
        {
            LowPass = Surroundings.LowPass, ReverbMix = Surroundings.ReverbMix,
            ReverbDecay = Surroundings.ReverbDecay, ReverbDamping = Surroundings.ReverbDamping,
        };
    }

    public void Dispose()
    {
        Music.Stop(0);
        _output?.Dispose();
    }
}
