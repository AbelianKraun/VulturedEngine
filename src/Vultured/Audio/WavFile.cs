using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>Interleaved 16-bit signed PCM audio.</summary>
public sealed record PcmData(short[] Samples, int Channels, int SampleRate)
{
    public int Frames => Samples.Length / Channels;
    public float Duration => (float)Frames / SampleRate;
}

/// <summary>Minimal RIFF/WAVE reader for 16-bit integer PCM, mono or stereo.</summary>
public static class WavFile
{
    private const ushort FormatPcm = 1;
    private const ushort FormatExtensible = 0xFFFE;

    /// <exception cref="InvalidDataException">The data is not a supported WAV file.</exception>
    public static PcmData Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12 || !data[..4].SequenceEqual("RIFF"u8) || !data.Slice(8, 4).SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Not a RIFF/WAVE file.");

        int channels = 0, sampleRate = 0;
        var haveFormat = false;
        var position = 12;
        while (position + 8 <= data.Length)
        {
            var id = data.Slice(position, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(data[(position + 4)..]);
            var body = position + 8;
            // A truncated final chunk is clamped to the bytes that exist.
            var available = (int)Math.Min(size, (uint)(data.Length - body));

            if (id.SequenceEqual("fmt "u8))
            {
                if (available < 16) throw new InvalidDataException("The fmt chunk is too short.");
                var format = BinaryPrimitives.ReadUInt16LittleEndian(data[body..]);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(data[(body + 2)..]);
                sampleRate = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[(body + 4)..]);
                var bits = BinaryPrimitives.ReadUInt16LittleEndian(data[(body + 14)..]);
                // Extensible headers carry the real format tag in the first two bytes of the sub-format GUID.
                if (format == FormatExtensible && available >= 26)
                    format = BinaryPrimitives.ReadUInt16LittleEndian(data[(body + 24)..]);
                if (format != FormatPcm || bits != 16)
                    throw new InvalidDataException($"Only 16-bit integer PCM is supported (format {format}, {bits} bits).");
                if (channels is < 1 or > 2) throw new InvalidDataException($"Unsupported channel count {channels}.");
                if (sampleRate <= 0) throw new InvalidDataException("Invalid sample rate.");
                haveFormat = true;
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (!haveFormat) throw new InvalidDataException("The data chunk comes before the fmt chunk.");
                var samples = new short[available / (channels * 2) * channels];
                data.Slice(body, samples.Length * 2).CopyTo(MemoryMarshal.AsBytes(samples.AsSpan()));
                if (!BitConverter.IsLittleEndian)
                    for (var i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReverseEndianness(samples[i]);
                return new PcmData(samples, channels, sampleRate);
            }

            // Chunks are padded to an even size.
            position = body + (int)Math.Min(size + (size & 1), (uint)(data.Length - body));
        }
        throw new InvalidDataException(haveFormat ? "No data chunk." : "No fmt chunk.");
    }
}
