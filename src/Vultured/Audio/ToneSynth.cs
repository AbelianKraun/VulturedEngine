namespace Vultured;

/// <summary>Generates simple mono 16-bit sounds in code, so samples need no asset files.</summary>
public static class ToneSynth
{
    /// <summary>A sine tone with a short fade in and out so it does not click.</summary>
    public static PcmData Beep(float frequency, float seconds, float amplitude = 0.5f, int sampleRate = 44100)
    {
        var count = (int)(seconds * sampleRate);
        var fade = Math.Max(1, Math.Min(count / 2, (int)(0.01f * sampleRate)));
        var samples = new short[count];
        for (var i = 0; i < count; i++)
        {
            var envelope = Math.Min(1f, Math.Min(i, count - 1 - i) / (float)fade);
            var value = MathF.Sin(MathF.Tau * frequency * i / sampleRate) * amplitude * envelope;
            samples[i] = (short)MathF.Round(value * short.MaxValue);
        }
        return new PcmData(samples, 1, sampleRate);
    }

    /// <summary>
    /// A seamless loop of an engine at <paramref name="firingFrequency"/> combustion pulses per second (a four-stroke
    /// four-cylinder fires twice per revolution, so 50 Hz is 1500 rpm): a sawtooth-like stack of the firing harmonics,
    /// a half-order rumble and a little deterministic roughness. Play it looped with the pitch at rpm / reference rpm.
    /// </summary>
    public static PcmData EngineLoop(float firingFrequency = 50f, float seconds = 1f, float amplitude = 0.35f, int sampleRate = 44100)
    {
        var count = (int)(seconds * sampleRate);
        var samples = new short[count];
        // Whole cycles per loop for every partial, so the loop has no click.
        var cycles = MathF.Round(firingFrequency * seconds);
        var rumble = MathF.Round(cycles / 2);
        var random = new Random(7);
        var roughness = new float[(int)cycles];
        for (var i = 0; i < roughness.Length; i++) roughness[i] = 0.8f + 0.4f * random.NextSingle();
        for (var i = 0; i < count; i++)
        {
            var t = (float)i / count;
            var pulse = roughness[Math.Min((int)(t * cycles), roughness.Length - 1)];
            var value = 0f;
            for (var harmonic = 1; harmonic <= 6; harmonic++)
                value += MathF.Sin(MathF.Tau * cycles * harmonic * t) / harmonic;
            value = value * pulse * 0.55f + 0.35f * MathF.Sin(MathF.Tau * rumble * t);
            samples[i] = (short)MathF.Round(Math.Clamp(value / 1.6f * amplitude, -1, 1) * short.MaxValue);
        }
        return new PcmData(samples, 1, sampleRate);
    }

    /// <summary>
    /// A seamless loop of a low hum with a slow pulse, like embers glowing. Every partial completes a
    /// whole number of cycles in <paramref name="seconds"/>, so the end joins the start without a click.
    /// </summary>
    public static PcmData EmberLoop(float seconds = 2f, float amplitude = 0.4f, int sampleRate = 44100)
    {
        var count = (int)(seconds * sampleRate);
        var samples = new short[count];
        float low = MathF.Round(110 * seconds), high = MathF.Round(165 * seconds);
        for (var i = 0; i < count; i++)
        {
            var t = (float)i / count; // 0..1 over the whole loop
            var hum = MathF.Sin(MathF.Tau * low * t) + 0.5f * MathF.Sin(MathF.Tau * high * t);
            var pulse = 0.65f + 0.35f * MathF.Sin(MathF.Tau * 4 * t);
            samples[i] = (short)MathF.Round(hum / 1.5f * pulse * amplitude * short.MaxValue);
        }
        return new PcmData(samples, 1, sampleRate);
    }
}
