namespace Vultured;

/// <summary>PCM audio kept whole in memory. Mono buffers can be positioned in 3D; stereo ones play as they are.</summary>
public sealed class SoundBuffer : IDisposable
{
    internal PcmData Pcm { get; }
    public float Duration => Pcm.Duration;

    public SoundBuffer(AudioDevice device, PcmData pcm)
    {
        ArgumentNullException.ThrowIfNull(device);
        Pcm = pcm;
    }

    public static SoundBuffer FromWav(AudioDevice device, ReadOnlySpan<byte> wav) => new(device, WavFile.Parse(wav));

    public static SoundBuffer Load(AudioDevice device, string path) => FromWav(device, File.ReadAllBytes(path));

    /// <summary>Does nothing here: the samples are plain memory. The browser frees its copy.</summary>
    public void Dispose() { }
}
