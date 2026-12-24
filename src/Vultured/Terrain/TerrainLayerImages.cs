using System.Numerics;

namespace Vultured;

/// <summary>
/// The images of a terrain's layers brought to one size, as the slices of the two texture arrays every backend samples:
/// colour with height in alpha, and normal XY, roughness and occlusion for the layers that have such maps.
/// </summary>
internal static class TerrainLayerImages
{
    /// <summary>What every Vulkan and WebGPU device can hold.</summary>
    public const int MaxSide = 4096;

    /// <summary>The side all layers share.</summary>
    public static int Side(IReadOnlyList<TerrainLayer> layers, int requested) =>
        Math.Min(requested > 0 ? requested : layers.Max(layer => layer.Size), MaxSide);

    public static bool HasDetail(TerrainLayer layer) =>
        layer.NormalMap is not null || layer.RoughnessMap is not null || layer.OcclusionMap is not null;

    /// <summary>The material a landscape's layer names, with its images at the size of the largest.</summary>
    /// <param name="open">Reads an image of the project as RGBA.</param>
    public static TerrainLayer Read(LandscapeLayer layer, int index, Func<string, (byte[] Rgba, int Width, int Height)> open)
    {
        var role = layer.RoleAt(index);
        var color = Image(layer.Texture);
        var (normal, roughness, occlusion, height) = (Image(layer.NormalMap), Image(layer.RoughnessMap), Image(layer.OcclusionMap), Image(layer.HeightMap));
        var built = color is null ? TerrainLayer.BuiltIn(role) : null;
        var side = Math.Max(built?.Size ?? 1, new[] { color, normal, roughness, occlusion, height }.Max(image => image?.Side ?? 1));
        var rgba = built is not null ? Resize(built.Rgba, built.Size, side, srgb: true) : Fit(color, srgb: true)!;
        if (Fit(height, srgb: false) is { } heights)
        {
            rgba = [.. rgba];
            for (var i = 0; i < rgba.Length; i += 4) rgba[i + 3] = heights[i];
        }
        return new TerrainLayer(layer.LabelAt(index), rgba, side, layer.Tiling, layer.Roughness)
        {
            NormalMap = Fit(normal, srgb: false), RoughnessMap = Fit(roughness, srgb: false), OcclusionMap = Fit(occlusion, srgb: false),
            NormalScale = layer.NormalScale ?? 1, Tint = layer.Tint ?? Vector3.One, Triplanar = layer.Triplanar, Role = role,
        };

        byte[]? Fit((byte[] Rgba, int Side)? image, bool srgb) => image is { } read ? Resize(read.Rgba, read.Side, side, srgb) : null;

        (byte[] Rgba, int Side)? Image(string? key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            var (pixels, width, rows) = open(key);
            return width == rows ? (pixels, width) : throw new ArgumentException($"Terrain texture '{key}' must be square.");
        }
    }

    public static byte[] Color(TerrainLayer layer, int side) => Resize(Check(layer, layer.Rgba), layer.Size, side, srgb: true);

    /// <summary>Red and green: normal XY. Blue: roughness. Alpha: occlusion.</summary>
    public static byte[] Detail(TerrainLayer layer, int side)
    {
        var pixels = new byte[layer.Size * layer.Size * 4];
        var (normal, roughness, occlusion) = (Check(layer, layer.NormalMap), Check(layer, layer.RoughnessMap), Check(layer, layer.OcclusionMap));
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = normal?[i] ?? 128;
            pixels[i + 1] = normal?[i + 1] ?? 128;
            pixels[i + 2] = roughness?[i + 1] ?? 255;
            pixels[i + 3] = occlusion?[i] ?? 255;
        }
        return Resize(pixels, layer.Size, side, srgb: false);
    }

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(pixels))]
    private static byte[]? Check(TerrainLayer layer, byte[]? pixels) =>
        pixels is null || pixels.Length == layer.Size * layer.Size * 4 ? pixels
            : throw new ArgumentException($"Terrain layer '{layer.Name}' has an image of {pixels.Length} bytes; its size of {layer.Size} needs {layer.Size * layer.Size * 4}.");

    /// <summary>Scales a square RGBA image that tiles: bilinear up, averaging whole blocks down.</summary>
    internal static byte[] Resize(byte[] pixels, int from, int to, bool srgb)
    {
        while (from >= to * 2 && from % 2 == 0)
        {
            pixels = Halve(pixels, from, srgb);
            from /= 2;
        }
        if (from == to) return pixels;
        var result = new byte[to * to * 4];
        var scale = (float)from / to;
        Parallel.For(0, to, y =>
        {
            var v = (y + 0.5f) * scale - 0.5f;
            var (y0, fy) = ((int)MathF.Floor(v), v - MathF.Floor(v));
            for (var x = 0; x < to; x++)
            {
                var u = (x + 0.5f) * scale - 0.5f;
                var (x0, fx) = ((int)MathF.Floor(u), u - MathF.Floor(u));
                for (var c = 0; c < 4; c++)
                {
                    float At(int dx, int dy) => Decode(pixels[(Wrap(y0 + dy) * from + Wrap(x0 + dx)) * 4 + c], srgb && c < 3);
                    var value = float.Lerp(float.Lerp(At(0, 0), At(1, 0), fx), float.Lerp(At(0, 1), At(1, 1), fx), fy);
                    result[(y * to + x) * 4 + c] = Encode(value, srgb && c < 3);
                }
            }
        });
        return result;

        int Wrap(int i) => (i % from + from) % from;
    }

    private static byte[] Halve(byte[] pixels, int side, bool srgb)
    {
        var half = side / 2;
        var result = new byte[half * half * 4];
        Parallel.For(0, half, y =>
        {
            for (var x = 0; x < half; x++)
            for (var c = 0; c < 4; c++)
            {
                var first = (y * 2 * side + x * 2) * 4 + c;
                var linear = srgb && c < 3;
                var sum = Decode(pixels[first], linear) + Decode(pixels[first + 4], linear)
                    + Decode(pixels[first + side * 4], linear) + Decode(pixels[first + side * 4 + 4], linear);
                result[(y * half + x) * 4 + c] = Encode(sum / 4, linear);
            }
        });
        return result;
    }

    private static readonly float[] Linear = [.. Enumerable.Range(0, 256).Select(i => i / 255f)
        .Select(value => value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f))];

    private static float Decode(byte value, bool srgb) => srgb ? Linear[value] : value / 255f;

    private static byte Encode(float value, bool srgb)
    {
        if (srgb) value = value <= 0.0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1 / 2.4f) - 0.055f;
        return (byte)(Math.Clamp(value, 0, 1) * 255 + 0.5f);
    }
}
