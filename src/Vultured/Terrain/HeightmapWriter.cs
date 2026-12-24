using System.Buffers.Binary;

namespace Vultured;

/// <summary>Writes the heights of a terrain as a 16-bit image, the lowest point black and the highest white.</summary>
public static class HeightmapWriter
{
    /// <summary>A square grey PNG. With <see cref="LandscapeSettings.BaseHeight"/> at the field's lowest point and
    /// <see cref="LandscapeSettings.Height"/> at its range, the image makes the same ground again.</summary>
    public static byte[] EncodePng(Heightfield field)
    {
        using var file = new MemoryStream();
        PngEncoder.WriteGrey16(file, field.Samples, field.Samples, Normalize(field));
        return file.ToArray();
    }

    /// <summary>Little-endian samples with no header, as <see cref="HeightmapLoader.DecodeRaw16"/> reads them.</summary>
    public static byte[] EncodeRaw16(Heightfield field)
    {
        var samples = Normalize(field);
        var bytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), samples[i]);
        return bytes;
    }

    /// <summary>PNG for a name that ends in .png, RAW for .raw and .r16.</summary>
    public static byte[] Encode(Heightfield field, string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" => EncodePng(field),
        ".raw" or ".r16" => EncodeRaw16(field),
        _ => throw new ArgumentException("A heightmap file ends in .png, .raw or .r16."),
    };

    private static ushort[] Normalize(Heightfield field)
    {
        var range = MathF.Max(field.MaxHeight - field.MinHeight, 1e-6f);
        var samples = new ushort[field.Heights.Length];
        for (var i = 0; i < samples.Length; i++) samples[i] = (ushort)MathF.Round(Math.Clamp((field.Heights[i] - field.MinHeight) / range, 0, 1) * 65535);
        return samples;
    }
}
