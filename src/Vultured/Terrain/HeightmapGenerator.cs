using System.Numerics;

namespace Vultured;

/// <summary>Procedural heightmaps: fractal Brownian motion over gradient noise. Output is 0..1, row-major.</summary>
public static class HeightmapGenerator
{
    /// <param name="samples">Grid size; a multiple of the chunk size plus one suits <see cref="Terrain"/>.</param>
    /// <param name="frequency">Noise features across the whole map at the first octave.</param>
    /// <param name="octaves">Layers of noise, each at twice the frequency and <paramref name="gain"/> times the amplitude.</param>
    /// <param name="ridged">Folds the noise into sharp crests, for mountains.</param>
    /// <param name="flatten">Exponent applied to the result: above 1 widens valleys and sharpens peaks.</param>
    public static float[] Fbm(int samples, int seed, float frequency = 3f, int octaves = 6, float gain = 0.5f,
        bool ridged = false, float flatten = 1f)
    {
        var heights = new float[samples * samples];
        var min = float.MaxValue;
        var max = float.MinValue;
        for (var z = 0; z < samples; z++)
        for (var x = 0; x < samples; x++)
        {
            var p = new Vector2(x, z) / (samples - 1) * frequency;
            var sum = 0f;
            var amplitude = 1f;
            for (var o = 0; o < octaves; o++)
            {
                var n = GradientNoise(p, seed + o * 131);
                if (ridged) n = 1f - MathF.Abs(n) * 2f; else n = n * 0.5f + 0.5f;
                sum += n * amplitude;
                amplitude *= gain;
                p *= 2f;
            }
            heights[z * samples + x] = sum;
            min = MathF.Min(min, sum);
            max = MathF.Max(max, sum);
        }

        var range = MathF.Max(max - min, 1e-6f);
        for (var i = 0; i < heights.Length; i++)
        {
            var n = (heights[i] - min) / range;
            heights[i] = flatten == 1f ? n : MathF.Pow(n, flatten);
        }
        return heights;
    }

    /// <summary>Hills and hollows <paramref name="scale"/> metres apart: three octaves of noise, from about -1 to 1.</summary>
    internal static float Hills(Vector2 world, float scale, int seed)
    {
        var (sum, size, frequency) = (0f, 1f, 1 / scale);
        for (var octave = 0; octave < 3; octave++, size *= 0.5f, frequency *= 2) sum += size * GradientNoise(world * frequency, seed + octave * 17);
        return Math.Clamp(sum, -1, 1);
    }

    /// <summary>2D gradient (Perlin) noise in about -1..1, deterministic for a seed.</summary>
    public static float GradientNoise(Vector2 p, int seed)
    {
        var cell = new Vector2(MathF.Floor(p.X), MathF.Floor(p.Y));
        var f = p - cell;
        int ix = (int)cell.X, iz = (int)cell.Y;
        var u = new Vector2(Fade(f.X), Fade(f.Y));

        var n00 = Gradient(ix, iz, seed, f);
        var n10 = Gradient(ix + 1, iz, seed, f - Vector2.UnitX);
        var n01 = Gradient(ix, iz + 1, seed, f - Vector2.UnitY);
        var n11 = Gradient(ix + 1, iz + 1, seed, f - Vector2.One);
        return float.Lerp(float.Lerp(n00, n10, u.X), float.Lerp(n01, n11, u.X), u.Y) * 1.41f;
    }

    private static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);

    private static float Gradient(int ix, int iz, int seed, Vector2 offset)
    {
        var angle = Hash(ix, iz, seed) * MathF.Tau;
        return MathF.Cos(angle) * offset.X + MathF.Sin(angle) * offset.Y;
    }

    /// <summary>A square, row-major grid with another number of samples per side: linear between samples, averaged where samples are lost.</summary>
    internal static float[] Resample(ReadOnlySpan<float> source, int from, int to)
    {
        if (from == to) return source.ToArray();
        var step = (from - 1f) / (to - 1);
        var reach = MathF.Max(1, step);
        var rows = new float[to * from];
        var result = new float[to * to];
        for (var i = 0; i < to; i++)
        {
            var at = i * step;
            int first = Math.Max((int)MathF.Ceiling(at - reach), 0), last = Math.Min((int)MathF.Floor(at + reach), from - 1);
            var total = 0f;
            for (var k = first; k <= last; k++) total += 1 - MathF.Abs(k - at) / reach;
            for (var k = first; k <= last; k++)
            {
                var weight = (1 - MathF.Abs(k - at) / reach) / total;
                for (var row = 0; row < from; row++) rows[row * to + i] += weight * source[row * from + k];
            }
        }
        for (var i = 0; i < to; i++)
        {
            var at = i * step;
            int first = Math.Max((int)MathF.Ceiling(at - reach), 0), last = Math.Min((int)MathF.Floor(at + reach), from - 1);
            var total = 0f;
            for (var k = first; k <= last; k++) total += 1 - MathF.Abs(k - at) / reach;
            for (var k = first; k <= last; k++)
            {
                var weight = (1 - MathF.Abs(k - at) / reach) / total;
                for (var x = 0; x < to; x++) result[i * to + x] += weight * rows[k * to + x];
            }
        }
        return result;
    }

    /// <summary>Between the four samples around a place in a square grid; outside it, the nearest edge.</summary>
    internal static float Bilinear(ReadOnlySpan<float> grid, int samples, float x, float z)
    {
        x = Math.Clamp(x, 0f, samples - 1);
        z = Math.Clamp(z, 0f, samples - 1);
        int ix = Math.Min((int)x, samples - 2), iz = Math.Min((int)z, samples - 2);
        var i = iz * samples + ix;
        return float.Lerp(float.Lerp(grid[i], grid[i + 1], x - ix), float.Lerp(grid[i + samples], grid[i + samples + 1], x - ix), z - iz);
    }

    /// <summary>Hash of a lattice point to 0..1.</summary>
    internal static float Hash(int x, int z, int seed)
    {
        var h = (uint)x * 374761393u + (uint)z * 668265263u + (uint)seed * 2246822519u;
        h = (h ^ (h >> 13)) * 1274126177u;
        h ^= h >> 16;
        return (h & 0xFFFFFF) / (float)0x1000000;
    }
}
