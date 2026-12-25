using System.Numerics;

namespace Vultured;

internal static class OceanWaves
{
    internal const float Gravity = 9.81f;
    internal const int Count = 8;
    internal const float Choppiness = 0.9f;

    // xy = direction times wave number, z = amplitude, w = initial phase.
    internal static Vector4[] Create()
    {
        ReadOnlySpan<float> wavelengths = [42, 30, 22, 16, 11, 8, 6, 4.5f];
        ReadOnlySpan<float> angles = [-0.16f, 0.34f, -0.56f, 0.76f, -0.4f, 0.52f, 0.93f, -0.87f];
        var waves = new Vector4[Count];
        var totalSteepness = 0f;
        for (var i = 0; i < waves.Length; i++)
        {
            var (sin, cos) = MathF.SinCos(angles[i]);
            var k = new Vector2(cos, sin) * (MathF.Tau / wavelengths[i]);
            // Approximate a logarithmic band by weighting the density with its area in k-space.
            var amplitude = MathF.Sqrt(Phillips(k, new Vector2(9, 0))) * k.Length();
            waves[i] = new Vector4(k.X, k.Y, amplitude, i * 2.3999632f);
            totalSteepness += amplitude * k.Length();
        }

        // Bound sum(k*A*Q) below 1 so the horizontal map stays invertible.
        for (var i = 0; i < waves.Length; i++) waves[i].Z *= 0.94f / totalSteepness;
        return waves;
    }

    internal static float AngularFrequency(float waveNumber) => MathF.Sqrt(Gravity * waveNumber);

    internal static float Phillips(Vector2 k, Vector2 wind)
    {
        var k2 = k.LengthSquared();
        var wind2 = wind.LengthSquared();
        if (k2 <= 0 || wind2 <= 0) return 0;
        var largestWave = wind2 / Gravity;
        var alignment = Vector2.Dot(k, wind);
        return (alignment * alignment / (k2 * wind2))
            * MathF.Exp(-1 / (k2 * largestWave * largestWave) - k2 * 0.04f) / (k2 * k2);
    }

    internal static Vector3 Displacement(ReadOnlySpan<Vector4> waves, Vector2 position, float seconds)
    {
        var result = Vector3.Zero;
        foreach (var wave in waves)
        {
            var k = new Vector2(wave.X, wave.Y);
            var (sin, cos) = MathF.SinCos(Vector2.Dot(k, position) - AngularFrequency(k.Length()) * seconds + wave.W);
            var horizontal = k * (Choppiness * wave.Z * cos / k.Length());
            result += new Vector3(horizontal.X, wave.Z * sin, horizontal.Y);
        }
        return result;
    }

    internal static float Height(ReadOnlySpan<Vector4> waves, Vector2 position, float seconds)
    {
        var rest = position;
        for (var i = 0; i < 64; i++)
        {
            var displacement = Displacement(waves, rest, seconds);
            var next = position - new Vector2(displacement.X, displacement.Z);
            if (Vector2.DistanceSquared(next, rest) < 1e-10f) return displacement.Y;
            rest = next;
        }
        return Displacement(waves, rest, seconds).Y;
    }
}

internal static class WaterFlow
{
    // xy = the two phase offsets, z = blend toward phase B.
    internal static Vector3 Phases(double cycles)
    {
        var a = (float)(cycles - Math.Floor(cycles));
        var b = a + 0.5f;
        if (b >= 1) b -= 1;
        return new Vector3(a, b, MathF.Abs(2 * a - 1));
    }

    /// <summary>One texel of a flow map that runs along V at full speed.</summary>
    internal static ReadOnlySpan<byte> AlongTexel => [127, 255, 0, 255];

    internal const int RippleSide = 128;

    /// <summary>The pixels of a repeating linear normal map of small waves, for water that flows along its mesh without one of its own.</summary>
    internal static byte[] RipplePixels()
    {
        // Whole waves across the image, so that it repeats without a seam: crests lie more across the flow than along it.
        ReadOnlySpan<(int X, int Y, float Phase, float Slope)> waves =
        [
            (1, 3, 0.4f, 0.10f), (-2, 3, 2.1f, 0.09f), (3, 4, 4.0f, 0.07f), (-1, 6, 5.2f, 0.07f), (4, -5, 1.3f, 0.05f), (5, 7, 3.3f, 0.05f), (-6, 9, 0.9f, 0.04f), (8, 5, 2.7f, 0.03f),
        ];
        var pixels = new byte[RippleSide * RippleSide * 4];
        for (var y = 0; y < RippleSide; y++)
        for (var x = 0; x < RippleSide; x++)
        {
            var slope = Vector2.Zero;
            foreach (var wave in waves)
            {
                var direction = new Vector2(wave.X, wave.Y);
                slope += direction / direction.Length() * wave.Slope * MathF.Cos(MathF.Tau * (wave.X * x + wave.Y * y) / RippleSide + wave.Phase);
            }
            var normal = Vector3.Normalize(new(-slope, 1)) * 0.5f + new Vector3(0.5f);
            var at = (y * RippleSide + x) * 4;
            (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = ((byte)(normal.X * 255 + 0.5f), (byte)(normal.Y * 255 + 0.5f), (byte)(normal.Z * 255 + 0.5f), 255);
        }
        return pixels;
    }
}
