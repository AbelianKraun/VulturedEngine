using Vultured;

/// <summary>Knocks, rings, rustles and splashes made in code, by a key such as <c>wood-hit-1</c>: a scene of the Sandbox needs no sound files for them.</summary>
internal static class SurfaceSounds
{
    private const int Rate = 44100;

    public static PcmData Read(string key)
    {
        var parts = key.Split('-');
        var (pitch, noise, seconds) = parts[0] switch
        {
            "wood" => (190f, 0.35f, 0.16f),
            "metal" => (620f, 0.08f, 0.7f),
            "water" => (320f, 0.8f, 0.3f),
            "ice" => (980f, 0.25f, 0.18f),
            _ => (90f, 0.95f, 0.14f),
        };
        var level = parts[1] switch { "step" => 0.25f, "slide" => 0.15f, _ => 0.6f };
        var random = new Random(string.GetHashCode(key, StringComparison.Ordinal) & 0xff);
        pitch *= 1 + 0.12f * random.NextSingle();
        if (parts[1] == "slide") (noise, seconds) = (1, 1);
        var samples = new short[(int)(seconds * Rate)];
        var low = 0f;
        for (var index = 0; index < samples.Length; index++)
        {
            var at = index / (float)Rate;
            low += (random.NextSingle() * 2 - 1 - low) * 0.3f;
            var tone = (MathF.Sin(MathF.Tau * pitch * at) + 0.5f * MathF.Sin(MathF.Tau * pitch * 2.76f * at)) / 1.5f;
            var fade = parts[1] == "slide" ? 1 : MathF.Exp(-6 * at / seconds) * MathF.Min(1, at * 400);
            samples[index] = (short)(short.MaxValue * level * fade * float.Lerp(tone, low, noise));
        }
        return new(samples, 1, Rate);
    }
}
