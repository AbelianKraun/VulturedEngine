using Silk.NET.OpenAL;

namespace Vultured;

/// <summary>PCM audio uploaded to OpenAL. Mono buffers can be positioned in 3D; stereo ones play as they are.</summary>
public sealed class SoundBuffer : IDisposable
{
    private readonly AudioDevice _device;

    internal uint Handle { get; }
    public float Duration { get; }

    /// <summary>Uploads <paramref name="pcm"/>. Without an audio device this creates an empty placeholder.</summary>
    public SoundBuffer(AudioDevice device, PcmData pcm)
    {
        _device = device;
        Duration = pcm.Duration;
        if (!device.IsAvailable) return;

        var al = device.Al!;
        Handle = al.GenBuffer();
        var format = pcm.Channels == 1 ? BufferFormat.Mono16 : BufferFormat.Stereo16;
        al.BufferData<short>(Handle, format, pcm.Samples, pcm.SampleRate);
        device.Check("upload buffer");
    }

    public static SoundBuffer FromWav(AudioDevice device, ReadOnlySpan<byte> wav) => new(device, WavFile.Parse(wav));

    public static SoundBuffer Load(AudioDevice device, string path) => FromWav(device, File.ReadAllBytes(path));

    public void Dispose()
    {
        if (!_device.IsAvailable || Handle == 0) return;
        _device.Al!.DeleteBuffer(Handle);
        _device.Check("delete buffer");
    }
}
