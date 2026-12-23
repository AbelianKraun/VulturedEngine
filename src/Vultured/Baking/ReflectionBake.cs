using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// A Reflection probe's picture: every mip level from <paramref name="Size"/> down to one pixel, each roughness of the
/// GGX lobe to its level, with the faces +X, -X, +Y, -Y, +Z, -Z of a level one after another.
/// </summary>
/// <param name="Id">The probe's node.</param>
/// <param name="Texels">Linear RGB as shared-exponent RGB9E5.</param>
public sealed record ReflectionPicture(Guid Id, int Size, uint[] Texels)
{
    public static int TexelCount(int size)
    {
        var count = 0;
        for (; size > 0; size >>= 1) count += 6 * size * size;
        return count;
    }

    /// <summary>Packs one colour as VK_FORMAT_E5B9G9R9_UFLOAT and rgb9e5ufloat store it.</summary>
    internal static uint Pack(Vector3 color)
    {
        const float max = 65408; // 511 / 512 * 2^16.
        color = Vector3.Clamp(Vector3.Create(Finite(color.X), Finite(color.Y), Finite(color.Z)), Vector3.Zero, new(max));
        var top = MathF.Max(color.X, MathF.Max(color.Y, color.Z));
        var exponent = top <= 0 ? 0 : Math.Max(-16, (int)MathF.Floor(MathF.Log2(top))) + 16;
        if (MathF.Round(top / Step(exponent)) >= 512) exponent++;
        var scaled = color / Step(exponent);
        return (uint)MathF.Round(scaled.X) | (uint)MathF.Round(scaled.Y) << 9 | (uint)MathF.Round(scaled.Z) << 18 | (uint)exponent << 27;

        static float Finite(float value) => float.IsNaN(value) ? 0 : value;
    }

    internal static Vector3 Unpack(uint texel) =>
        new Vector3(texel & 511, texel >> 9 & 511, texel >> 18 & 511) * Step((int)(texel >> 27));

    private static float Step(int exponent) => MathF.ScaleB(1, exponent - 24);

    internal static uint[] FromHalf(ReadOnlySpan<Half> rgba)
    {
        var texels = new uint[rgba.Length / 4];
        for (var i = 0; i < texels.Length; i++)
            texels[i] = Pack(new((float)rgba[i * 4], (float)rgba[i * 4 + 1], (float)rgba[i * 4 + 2]));
        return texels;
    }

    internal Half[] ToHalf()
    {
        var rgba = new Half[Texels.Length * 4];
        for (var i = 0; i < Texels.Length; i++)
        {
            var color = Unpack(Texels[i]);
            (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]) = ((Half)color.X, (Half)color.Y, (Half)color.Z, Half.One);
        }
        return rgba;
    }
}

/// <summary>The baked pictures of a scene's Reflection probes, saved beside the scene. ZLib, since the browser has no Brotli.</summary>
public sealed class ReflectionBake(IReadOnlyList<ReflectionPicture> pictures)
{
    private const int Version = 1;
    private readonly Dictionary<Guid, ReflectionPicture> _pictures = pictures.ToDictionary(picture => picture.Id);

    public IReadOnlyList<ReflectionPicture> Pictures { get; } = pictures;

    internal ReflectionPicture? Find(Guid id) => _pictures.GetValueOrDefault(id);

    public void Write(Stream destination)
    {
        using var compressed = new ZLibStream(destination, CompressionLevel.Optimal, leaveOpen: true);
        using var writer = new BinaryWriter(compressed, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(Version);
        writer.Write(Pictures.Count);
        foreach (var picture in Pictures)
        {
            writer.Write(picture.Id.ToByteArray());
            writer.Write(picture.Size);
            // Bytes of equal weight together: the exponents hardly change from texel to texel.
            var bytes = MemoryMarshal.AsBytes(picture.Texels.AsSpan());
            var planes = new byte[bytes.Length];
            for (int i = 0, count = picture.Texels.Length; i < bytes.Length; i++) planes[(i & 3) * count + (i >> 2)] = bytes[i];
            writer.Write(planes);
        }
    }

    public static ReflectionBake Read(Stream source)
    {
        using var compressed = new ZLibStream(source, CompressionMode.Decompress, leaveOpen: true);
        using var reader = new BinaryReader(compressed, System.Text.Encoding.UTF8, leaveOpen: true);
        if (reader.ReadInt32() != Version) throw new InvalidDataException("Unsupported reflection bake version. Bake the reflection probes again.");
        var pictures = new ReflectionPicture[Checked(reader.ReadInt32(), 0, 65536)];
        for (var p = 0; p < pictures.Length; p++)
        {
            var id = new Guid(reader.ReadBytes(16));
            var size = Checked(reader.ReadInt32(), ReflectionProbeSettings.MinResolution, ReflectionProbeSettings.MaxResolution);
            if (!BitOperations.IsPow2(size)) throw new InvalidDataException("Invalid reflection bake.");
            var texels = new uint[ReflectionPicture.TexelCount(size)];
            var planes = new byte[texels.Length * 4];
            compressed.ReadExactly(planes);
            var bytes = MemoryMarshal.AsBytes(texels.AsSpan());
            for (var i = 0; i < bytes.Length; i++) bytes[i] = planes[(i & 3) * texels.Length + (i >> 2)];
            pictures[p] = new(id, size, texels);
        }
        return new(pictures);

        static int Checked(int value, int minimum, int maximum) =>
            value >= minimum && value <= maximum ? value : throw new InvalidDataException("Invalid reflection bake.");
    }
}
