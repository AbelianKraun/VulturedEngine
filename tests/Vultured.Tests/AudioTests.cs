using System.Buffers.Binary;
using System.Text;
using Vultured;

namespace Vultured.Tests;

public class AudioTests
{
    /// <summary>Builds a canonical 44-byte-header WAV, independently of Vultured's parser.</summary>
    private static byte[] MakeWav(short[] samples, int channels, int sampleRate, bool extraChunk = false)
    {
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream, Encoding.ASCII);
        var extra = extraChunk ? new byte[] { 1, 2, 3 } : [];
        var extraSize = extraChunk ? 8 + extra.Length + 1 : 0; // chunk header, data, pad byte
        w.Write("RIFF"u8); w.Write(36 + extraSize + samples.Length * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)channels); w.Write(sampleRate);
        w.Write(sampleRate * channels * 2); w.Write((short)(channels * 2)); w.Write((short)16);
        if (extraChunk) { w.Write("LIST"u8); w.Write(extra.Length); w.Write(extra); w.Write((byte)0); }
        w.Write("data"u8); w.Write(samples.Length * 2);
        foreach (var s in samples) w.Write(s);
        return stream.ToArray();
    }

    [Fact]
    public void Parses_mono_pcm()
    {
        short[] samples = [0, 1000, -1000, short.MaxValue, short.MinValue];
        var pcm = WavFile.Parse(MakeWav(samples, 1, 22050));
        Assert.Equal(1, pcm.Channels);
        Assert.Equal(22050, pcm.SampleRate);
        Assert.Equal(samples, pcm.Samples);
        Assert.Equal(5, pcm.Frames);
    }

    [Fact]
    public void Parses_stereo_and_skips_unknown_chunks_with_padding()
    {
        short[] samples = [1, 2, 3, 4, 5, 6];
        var pcm = WavFile.Parse(MakeWav(samples, 2, 44100, extraChunk: true));
        Assert.Equal(2, pcm.Channels);
        Assert.Equal(3, pcm.Frames);
        Assert.Equal(samples, pcm.Samples);
    }

    [Fact]
    public void Truncated_data_keeps_whole_frames_only()
    {
        var wav = MakeWav([1, 2, 3, 4], 2, 8000);
        var pcm = WavFile.Parse(wav.AsSpan(0, wav.Length - 3)); // cuts into the last frame
        Assert.Equal([1, 2], pcm.Samples);
    }

    [Fact]
    public void Rejects_bad_input()
    {
        Assert.Throws<InvalidDataException>(() => WavFile.Parse("not a wav file at all"u8));
        var eightBit = MakeWav([1, 2], 1, 8000);
        BinaryPrimitives.WriteUInt16LittleEndian(eightBit.AsSpan(34), 8);
        Assert.Throws<InvalidDataException>(() => WavFile.Parse(eightBit));
        var noData = MakeWav([], 1, 8000)[..36];
        Assert.Throws<InvalidDataException>(() => WavFile.Parse(noData));
    }

    [Fact]
    public void Beep_has_the_requested_format_and_fades_at_the_ends()
    {
        var pcm = ToneSynth.Beep(440f, 0.5f, amplitude: 0.5f, sampleRate: 8000);
        Assert.Equal(1, pcm.Channels);
        Assert.Equal(8000, pcm.SampleRate);
        Assert.Equal(4000, pcm.Frames);
        Assert.Equal(0.5f, pcm.Duration);
        Assert.Equal(0, pcm.Samples[0]);
        var peak = pcm.Samples.Max(s => Math.Abs((int)s));
        Assert.InRange(peak, short.MaxValue * 0.45, short.MaxValue * 0.5 + 1);
    }

    [Fact]
    public void Ember_loop_joins_end_to_start_without_a_jump()
    {
        var pcm = ToneSynth.EmberLoop(1f, sampleRate: 8000);
        var step = Math.Abs(pcm.Samples[^1] - pcm.Samples[0]);
        var typicalStep = Enumerable.Range(1, 200).Max(i => Math.Abs(pcm.Samples[i] - pcm.Samples[i - 1]));
        Assert.True(step <= typicalStep, $"seam step {step} exceeds the largest ordinary step {typicalStep}");
    }

    [Fact]
    public void Wav_round_trip_uploads_and_plays_when_a_device_exists()
    {
        using var device = new AudioDevice();
        if (!device.IsAvailable) return; // Headless machine: Vultured runs silent, which is the behaviour here.

        var wav = MakeWav(ToneSynth.Beep(660f, 0.15f, sampleRate: 22050).Samples, 1, 22050);
        using var buffer = SoundBuffer.FromWav(device, wav);
        using var source = new AudioSource(device, buffer)
        {
            Gain = 0f, // Silent: this checks state, not sound.
            Pitch = 2f,
            Position = new System.Numerics.Vector3(2, 0, -3),
            ReferenceDistance = 1f,
            MaxDistance = 10f,
        };
        device.SetListener(System.Numerics.Vector3.Zero, -System.Numerics.Vector3.UnitZ, System.Numerics.Vector3.UnitY);
        source.Play();
        Assert.True(source.IsPlaying);
        Assert.True(device.Check("test"), "OpenAL reported an error");

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (source.IsPlaying && DateTime.UtcNow < deadline) Thread.Sleep(20);
        Assert.False(source.IsPlaying); // The 0.15 s clip finishes, so the source really consumed the buffer.
    }
}
