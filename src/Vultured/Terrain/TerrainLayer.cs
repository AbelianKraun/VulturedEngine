using System.Numerics;

namespace Vultured;

/// <summary>
/// One material layer of a terrain: a tiling RGBA image (sRGB colour; alpha is a height used to blend
/// layers, 0 = low, 255 = high), how often it repeats per metre, and its roughness.
/// </summary>
/// <param name="Name">For diagnostics.</param>
/// <param name="Rgba">Size * size * 4 bytes that tile seamlessly.</param>
/// <param name="Tiling">Repeats per world metre.</param>
/// <param name="Roughness">0 mirror-like, 1 matte.</param>
public sealed record TerrainLayer(string Name, byte[] Rgba, int Size, float Tiling, float Roughness)
{
    /// <summary>Tangent-space normals, green up: RGBA of the same size. Null bumps the layer by its height.</summary>
    public byte[]? NormalMap { get; init; }

    /// <summary>Roughness in the green channel, RGBA of the same size. It multiplies <see cref="Roughness"/>.</summary>
    public byte[]? RoughnessMap { get; init; }

    /// <summary>Ambient occlusion in the red channel, RGBA of the same size.</summary>
    public byte[]? OcclusionMap { get; init; }

    public float NormalScale { get; init; } = 1;

    /// <summary>Linear colour that multiplies the image.</summary>
    public Vector3 Tint { get; init; } = Vector3.One;

    /// <summary>Maps the layer from the sides too, so that it does not stretch on steep ground. Null does so for a <see cref="TerrainLayerRole.Cliff"/>.</summary>
    public bool? Triplanar { get; init; }

    /// <summary>Null goes by the position in the terrain's list: ground, slope, cliff, peak, then none.</summary>
    public TerrainLayerRole? Role { get; init; }

    public static TerrainLayer Grass(int seed = 1, int size = 256) =>
        new("Grass", TerrainTextures.Grass(size, seed), size, 0.25f, 0.95f);

    public static TerrainLayer Dirt(int seed = 2, int size = 256) =>
        new("Dirt", TerrainTextures.Dirt(size, seed), size, 0.3f, 0.9f);

    public static TerrainLayer Rock(int seed = 3, int size = 256) =>
        new("Rock", TerrainTextures.Rock(size, seed), size, 0.12f, 0.75f);

    public static TerrainLayer Snow(int seed = 4, int size = 256) =>
        new("Snow", TerrainTextures.Snow(size, seed), size, 0.2f, 0.6f);

    /// <summary>White at half height, for a layer that only has a <see cref="Tint"/>.</summary>
    public static TerrainLayer Plain(float tiling = 0.25f, float roughness = 0.9f) =>
        new("Plain", [255, 255, 255, 128], 1, tiling, roughness);

    /// <summary>The built-in image of a role, or a plain one.</summary>
    internal static TerrainLayer BuiltIn(TerrainLayerRole role) => role switch
    {
        TerrainLayerRole.Ground => Grass(),
        TerrainLayerRole.Slope => Dirt(),
        TerrainLayerRole.Cliff => Rock(),
        TerrainLayerRole.Peak => Snow(),
        _ => Plain(),
    };

    /// <summary>Grass, dirt, rock and snow: the layer order the default auto-paint rules assume.</summary>
    public static TerrainLayer[] Defaults() => [Grass(), Dirt(), Rock(), Snow()];
}

/// <summary>Seamlessly tiling procedural images for the default terrain layers. Output is RGBA8, alpha = height.</summary>
public static class TerrainTextures
{
    public static byte[] Grass(int size, int seed) => Generate(size, seed, (u, v) =>
    {
        var broad = Fbm(u, v, 4, 4, seed);
        var blades = Noise(u * 64, v * 10, 64, 10, seed + 7);
        var tufts = Fbm(u, v, 16, 3, seed + 3);
        var color = Vector3.Lerp(new Vector3(0.12f, 0.24f, 0.06f), new Vector3(0.36f, 0.48f, 0.15f), broad * 0.6f + blades * 0.4f);
        color *= 0.8f + 0.4f * tufts;
        return (color, 0.35f + 0.65f * (blades * 0.6f + tufts * 0.4f));
    });

    public static byte[] Dirt(int size, int seed) => Generate(size, seed, (u, v) =>
    {
        var broad = Fbm(u, v, 4, 5, seed);
        var pebbles = MathF.Max(0, Noise(u * 48, v * 48, 48, 48, seed + 5) - 0.62f) * 3f;
        var color = Vector3.Lerp(new Vector3(0.26f, 0.17f, 0.10f), new Vector3(0.45f, 0.32f, 0.20f), broad);
        color = Vector3.Lerp(color, new Vector3(0.52f, 0.48f, 0.42f), MathF.Min(pebbles, 1f) * 0.6f);
        return (color, 0.25f + 0.5f * broad + MathF.Min(pebbles, 1f) * 0.4f);
    });

    public static byte[] Rock(int size, int seed) => Generate(size, seed, (u, v) =>
    {
        var broad = Fbm(u, v, 3, 5, seed);
        var crack = 1f - MathF.Abs(Fbm(u, v, 6, 4, seed + 11) * 2f - 1f); // Bright ridges where the noise crosses 0.5.
        var crevice = MathF.Pow(Math.Clamp(crack, 0f, 1f), 6f);
        var color = Vector3.Lerp(new Vector3(0.28f, 0.26f, 0.24f), new Vector3(0.52f, 0.49f, 0.45f), broad);
        color *= 1f - 0.55f * crevice;
        return (color, Math.Clamp(0.2f + 0.6f * broad + 0.3f * (1f - crevice), 0f, 1f));
    });

    public static byte[] Snow(int size, int seed) => Generate(size, seed, (u, v) =>
    {
        var drift = Fbm(u, v, 3, 4, seed);
        var sparkle = MathF.Max(0, Noise(u * 96, v * 96, 96, 96, seed + 9) - 0.85f) * 4f;
        var color = Vector3.Lerp(new Vector3(0.80f, 0.84f, 0.90f), new Vector3(0.96f, 0.97f, 1f), drift) + new Vector3(sparkle * 0.15f);
        return (Vector3.Min(color, Vector3.One), 0.4f + 0.3f * drift);
    });

    private static byte[] Generate(int size, int seed, Func<float, float, (Vector3 Color, float Height)> shade)
    {
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var (color, height) = shade((x + 0.5f) / size, (y + 0.5f) / size);
            var i = (y * size + x) * 4;
            pixels[i] = ToByte(color.X);
            pixels[i + 1] = ToByte(color.Y);
            pixels[i + 2] = ToByte(color.Z);
            pixels[i + 3] = ToByte(height);
        }
        return pixels;
    }

    private static byte ToByte(float value) => (byte)(Math.Clamp(value, 0f, 1f) * 255f + 0.5f);

    /// <summary>Value noise 0..1 over a lattice of periodX by periodY cells that wraps, so the image tiles.</summary>
    private static float Noise(float x, float y, int periodX, int periodY, int seed)
    {
        float fx = MathF.Floor(x), fy = MathF.Floor(y);
        float tx = x - fx, ty = y - fy;
        tx = tx * tx * (3 - 2 * tx);
        ty = ty * ty * (3 - 2 * ty);
        int ix = (int)fx, iy = (int)fy;
        float Corner(int dx, int dy) => HeightmapGenerator.Hash(Wrap(ix + dx, periodX), Wrap(iy + dy, periodY), seed);
        return float.Lerp(float.Lerp(Corner(0, 0), Corner(1, 0), tx), float.Lerp(Corner(0, 1), Corner(1, 1), tx), ty);
    }

    private static int Wrap(int value, int period) => ((value % period) + period) % period;

    /// <summary>Fractal sum of tileable noise, 0..1. <paramref name="period"/> is the cell count of the first octave.</summary>
    private static float Fbm(float u, float v, int period, int octaves, int seed)
    {
        var sum = 0f;
        var amplitude = 0.5f;
        var total = 0f;
        for (var o = 0; o < octaves; o++)
        {
            var p = period << o;
            sum += Noise(u * p, v * p, p, p, seed + o * 17) * amplitude;
            total += amplitude;
            amplitude *= 0.5f;
        }
        return sum / total;
    }
}
