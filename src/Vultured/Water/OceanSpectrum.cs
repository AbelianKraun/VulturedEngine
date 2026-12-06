using System.Numerics;

namespace Vultured;

internal static class OceanSpectrum
{
    internal const int Size = 256;
    internal const int Cascades = 3;
    internal const float Choppiness = 1.65f;
    private const float Gravity = 9.81f;
    private const float CoarseLength = 250;

    internal readonly record struct Mode(Vector2 K, float Omega, Vector2 Coefficient);

    internal static Vector2 WindDirection(float degrees)
    {
        var (sin, cos) = MathF.SinCos(degrees * (MathF.PI / 180));
        return new(cos, sin);
    }

    // One-sided JONSWAP density in angular frequency, with a fixed 90 km fetch.
    internal static float PeakFrequency(float speed) => 22 * MathF.Cbrt(Gravity * Gravity / (90_000 * speed));

    internal static float Energy(Vector2 k, Vector2 wind, float speed)
    {
        var magnitude = k.Length();
        if (magnitude == 0 || speed < 0.1f) return 0;
        var omega = MathF.Sqrt(Gravity * magnitude);
        var peak = PeakFrequency(speed);
        var sigma = omega <= peak ? 0.07f : 0.09f;
        var offset = (omega - peak) / (sigma * peak);
        var ratio = omega / peak;
        var alpha = 0.076f * MathF.Pow(Gravity * 90_000 / (speed * speed), -0.22f);
        var spectrum = alpha * Gravity * Gravity / MathF.Pow(omega, 5)
            * MathF.Exp(-1.25f / MathF.Pow(ratio, 4))
            * MathF.Pow(3.3f, MathF.Exp(-0.5f * offset * offset));

        // Donelan-Banner spreading as discussed by Horvath. Normalize sech² over [-pi, pi].
        var beta = ratio < 0.95f ? 2.61f * MathF.Pow(ratio, 1.3f)
            : ratio < 1.6f ? 2.28f * MathF.Pow(ratio, -1.3f)
            : MathF.Pow(10, -0.4f + 0.8393f * MathF.Exp(-0.567f * MathF.Log(ratio * ratio)));
        beta = MathF.Max(0.1f, beta);
        var angle = MathF.Acos(Math.Clamp(Vector2.Dot(k / magnitude, wind), -1, 1));
        var cosh = MathF.Cosh(beta * angle);
        var spread = beta / (2 * MathF.Tanh(beta * MathF.PI) * cosh * cosh);
        return (spectrum * spread) * (Gravity / (2 * omega * magnitude));
    }

    internal static float BandWeight(float k, int cascade)
    {
        var coarseToMiddle = SmoothStep(1.0f, 1.55f, k);
        var middleToFine = SmoothStep(6.5f, 9.0f, k);
        return cascade switch
        {
            0 => 1 - coarseToMiddle,
            1 => coarseToMiddle * (1 - middleToFine),
            _ => middleToFine,
        };
    }

    private static float SmoothStep(float low, float high, float value)
    {
        var t = Math.Clamp((value - low) / (high - low), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static uint Hash(uint x)
    {
        unchecked
        {
            x = (x ^ (x >> 16)) * 0x7feb352d;
            x = (x ^ (x >> 15)) * 0x846ca68b;
            return x ^ (x >> 16);
        }
    }

    private static float Uniform(uint seed) => ((Hash(seed) >> 9) + 0.5f) * (1f / 8388608);

    // Keep the strongest travelling modes from the same seeded spectrum used by the GPU.
    internal static Mode[] BuoyancyModes(float speed, float degrees)
    {
        if (speed < 0.1f) return [];
        var wind = WindDirection(degrees);
        var step = MathF.Tau / CoarseLength;
        var extent = (int)MathF.Ceiling(1.55f / step);
        var modes = new List<Mode>();
        for (var z = -extent; z <= extent; z++)
        for (var x = -extent; x <= extent; x++)
        {
            var k = new Vector2(x, z) * step;
            var length = k.Length();
            var variance = Energy(k, wind, speed) * BandWeight(length, 0);
            if (variance <= 0) continue;
            var index = (uint)((z & (Size - 1)) * Size + (x & (Size - 1)));
            var seed = index * 2 + 1;
            var gaussianRadius = MathF.Sqrt(-2 * MathF.Log(Uniform(seed)));
            var (sin, cos) = MathF.SinCos(MathF.Tau * Uniform(seed + 1));
            var h0 = new Vector2(cos, sin) * (gaussianRadius * step * MathF.Sqrt(variance * 0.25f));
            modes.Add(new(k, MathF.Sqrt(Gravity * length), 2 * h0));
        }

        return modes.OrderByDescending(mode => mode.Coefficient.LengthSquared()).Take(96).ToArray();
    }

    internal static float Height(Mode[] modes, Vector2 position, float seconds)
    {
        var rest = position;
        for (var i = 0; i < 3; i++)
        {
            var displacement = Displacement(modes, rest, seconds);
            rest = position - new Vector2(displacement.X, displacement.Z);
        }
        return Displacement(modes, rest, seconds).Y;
    }

    internal static Vector3 Displacement(Mode[] modes, Vector2 position, float seconds)
    {
        var displacement = Vector3.Zero;
        foreach (var mode in modes)
        {
            var phase = Vector2.Dot(mode.K, position) - mode.Omega * seconds;
            var (sin, cos) = MathF.SinCos(phase);
            var height = mode.Coefficient.X * cos - mode.Coefficient.Y * sin;
            var lateral = -Choppiness * (mode.Coefficient.X * sin + mode.Coefficient.Y * cos);
            var horizontal = Vector2.Normalize(mode.K) * lateral;
            displacement += new Vector3(horizontal.X, height, horizontal.Y);
        }
        return displacement;
    }
}
