using System.Numerics;

namespace Vultured;

/// <summary>
/// Six square RGBA8 faces kept on the CPU, used as a point light's cookie. The renderer copies it into its cookie
/// array the first time a light uses it. Faces are in the order +X, -X, +Y, -Y, +Z, -Z, with Vulkan's cube map orientation.
/// </summary>
public sealed class CubeTexture
{
    public const int FaceCount = 6;

    private readonly byte[] _pixels;

    /// <param name="size">Edge length of each face in texels.</param>
    /// <param name="rgba">The six faces one after another, each row-major from the top, 4 bytes per texel, sRGB-encoded colour.</param>
    public CubeTexture(int size, ReadOnlySpan<byte> rgba)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 1);
        if (rgba.Length != FaceCount * size * size * 4)
            throw new ArgumentException($"Expected {FaceCount * size * size * 4} bytes of RGBA data, got {rgba.Length}.");
        Size = size;
        _pixels = rgba.ToArray();
    }

    public int Size { get; }

    /// <summary>Asset key <see cref="SceneSerializer"/> saves for lights that use this cube; <see cref="FromFiles"/> sets it.</summary>
    public string? Key { get; set; }

    internal ReadOnlySpan<byte> Face(int face) => _pixels.AsSpan(face * Size * Size * 4, Size * Size * 4);

    /// <summary>Loads six square images of the same size, in the face order above. The key is the paths joined by ';'.</summary>
    public static CubeTexture FromFiles(ReadOnlySpan<string> paths) => FromImages(paths, File.OpenRead);

    internal static CubeTexture FromImages(ReadOnlySpan<string> paths, Func<string, Stream> open)
    {
        if (paths.Length != FaceCount) throw new ArgumentException("A cube texture needs six images.", nameof(paths));
        byte[]? all = null;
        var size = 0;
        for (var face = 0; face < FaceCount; face++)
        {
            using var stream = open(paths[face]);
            var image = CookedTexture.ReadImage(stream);
            if (image.Width != image.Height || (face > 0 && image.Width != size))
                throw new InvalidDataException($"Cube face '{paths[face]}' must be square and match the other faces.");
            size = image.Width;
            all ??= new byte[FaceCount * size * size * 4];
            image.Data.CopyTo(all, face * size * size * 4);
        }
        return new CubeTexture(size, all!) { Key = string.Join(';', paths.ToArray()) };
    }

    /// <summary>Builds a cube by evaluating <paramref name="colorAt"/> (linear RGB in 0..1) for the direction through each texel centre.</summary>
    public static CubeTexture Generate(int size, Func<Vector3, Vector3> colorAt)
    {
        var rgba = new byte[FaceCount * size * size * 4];
        for (var face = 0; face < FaceCount; face++)
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var color = Vector3.Clamp(colorAt(Vector3.Normalize(Direction(face, (x + 0.5f) / size * 2 - 1, (y + 0.5f) / size * 2 - 1))),
                Vector3.Zero, Vector3.One);
            var i = ((face * size + y) * size + x) * 4;
            rgba[i] = ToSrgb(color.X);
            rgba[i + 1] = ToSrgb(color.Y);
            rgba[i + 2] = ToSrgb(color.Z);
            rgba[i + 3] = 255;
        }
        return new CubeTexture(size, rgba);
    }

    /// <summary>Direction through face coordinates (s, t) in -1..1, t growing downwards, per the Vulkan cube map table.</summary>
    internal static Vector3 Direction(int face, float s, float t) => face switch
    {
        0 => new Vector3(1, -t, -s),
        1 => new Vector3(-1, -t, s),
        2 => new Vector3(s, 1, t),
        3 => new Vector3(s, -1, -t),
        4 => new Vector3(s, -t, 1),
        _ => new Vector3(-s, -t, -1),
    };

    private static byte ToSrgb(float linear)
    {
        var encoded = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1 / 2.4f) - 0.055f;
        return (byte)MathF.Round(encoded * 255f);
    }
}
