namespace Vultured;

/// <summary>A second-order Butterworth low-pass or high-pass over a stereo block, with the coefficients the Web Audio filters use.</summary>
internal struct Biquad(bool highPass)
{
    private float _cutoff;
    private float _b0 = 1, _b1, _b2, _a1, _a2;
    private float _leftIn1, _leftIn2, _leftOut1, _leftOut2, _rightIn1, _rightIn2, _rightOut1, _rightOut2;

    /// <param name="cutoff">In Hz; 0 lets everything through and forgets what went before.</param>
    public void Process(Span<float> left, Span<float> right, float cutoff)
    {
        if (cutoff <= 0)
        {
            if (_cutoff > 0) this = new(highPass);
            return;
        }
        if (cutoff != _cutoff) Tune(cutoff);
        Run(left, ref _leftIn1, ref _leftIn2, ref _leftOut1, ref _leftOut2);
        if (!right.IsEmpty) Run(right, ref _rightIn1, ref _rightIn2, ref _rightOut1, ref _rightOut2);
    }

    private void Tune(float cutoff)
    {
        _cutoff = cutoff;
        var angle = MathF.Tau * MathF.Min(cutoff, AudioRenderer.SampleRate * 0.49f) / AudioRenderer.SampleRate;
        var (sin, cos) = MathF.SinCos(angle);
        var alpha = sin * MathF.Sqrt(0.5f);
        var scale = 1 / (1 + alpha);
        _b0 = _b2 = (highPass ? 1 + cos : 1 - cos) * 0.5f * scale;
        _b1 = (highPass ? -(1 + cos) : 1 - cos) * scale;
        _a1 = -2 * cos * scale;
        _a2 = (1 - alpha) * scale;
    }

    private readonly void Run(Span<float> samples, ref float in1, ref float in2, ref float out1, ref float out2)
    {
        for (var index = 0; index < samples.Length; index++)
        {
            var input = samples[index];
            var output = _b0 * input + _b1 * in1 + _b2 * in2 - _a1 * out1 - _a2 * out2;
            // Silence would otherwise decay into denormals, which are slow.
            if (MathF.Abs(output) < 1e-15f) output = 0;
            (in2, in1, out2, out1) = (in1, input, out1, output);
            samples[index] = output;
        }
    }
}

/// <summary>A stereo-linked compressor that follows the peaks.</summary>
internal struct Compressor
{
    // The change in dB the compressor makes now, 0 or below.
    private float _gain;

    public void Process(Span<float> left, Span<float> right, AudioCompressorSettings settings)
    {
        var attack = Coefficient(settings.Attack);
        var release = Coefficient(settings.Release);
        var threshold = Decibels.ToFactor(settings.Threshold);
        for (var index = 0; index < left.Length; index++)
        {
            var peak = MathF.Max(MathF.Abs(left[index]), MathF.Abs(right[index]));
            var target = peak <= threshold ? 0 : settings.GainAt(Decibels.FromFactor(peak));
            _gain = target + (_gain - target) * (target < _gain ? attack : release);
            var factor = _gain > -1e-4f && settings.Makeup == 0 ? 1 : Decibels.ToFactor(_gain + settings.Makeup);
            left[index] *= factor;
            right[index] *= factor;
        }
    }

    private static float Coefficient(float seconds) => seconds <= 0 ? 0 : MathF.Exp(-1 / (seconds * AudioRenderer.SampleRate));
}

internal static class Decibels
{
    public static float ToFactor(float decibels) => MathF.Pow(10, decibels / 20);
    public static float FromFactor(float factor) => 20 * MathF.Log10(factor);
}

/// <summary>
/// Reverberation after Schroeder and Moorer in the Freeverb arrangement: eight damped comb filters in parallel, then four
/// all-passes in series, on each side. Each comb is scaled so that noise comes out as loud as it goes in.
/// </summary>
internal sealed class Reverb
{
    private static readonly int[] CombDelays = [1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617];
    private static readonly int[] AllPassDelays = [556, 441, 341, 225];
    private const int Spread = 23;
    private const float DelayRate = 44100;

    private readonly Comb[] _left = Combs(0), _right = Combs(Spread);
    private readonly AllPass[] _leftPasses = Passes(0), _rightPasses = Passes(Spread);
    private float _decay = -1, _damping;

    /// <summary>Seconds the reverberation of the last input still lasts.</summary>
    public float Tail { get; private set; }

    /// <summary>Adds the reverberation of <paramref name="input"/> times <paramref name="mix"/> to the block.</summary>
    /// <param name="fromMix">The mix at the end of the last block, which this one leaves gradually.</param>
    public void Process(ReadOnlySpan<float> input, bool silent, Span<float> left, Span<float> right, float decay, float damping, float fromMix, float mix)
    {
        if (!silent) Tail = decay * 1.5f;
        else if (Tail <= 0) return;
        else Tail -= (float)input.Length / AudioRenderer.SampleRate;
        if (decay != _decay || damping != _damping) Tune(decay, damping);
        var step = (mix - fromMix) / input.Length;
        for (var index = 0; index < input.Length; index++)
        {
            float wetLeft = 0, wetRight = 0;
            for (var comb = 0; comb < _left.Length; comb++)
            {
                wetLeft += _left[comb].Next(input[index]);
                wetRight += _right[comb].Next(input[index]);
            }
            for (var pass = 0; pass < _leftPasses.Length; pass++)
            {
                wetLeft = _leftPasses[pass].Next(wetLeft);
                wetRight = _rightPasses[pass].Next(wetRight);
            }
            var gain = fromMix + step * (index + 1);
            left[index] += wetLeft * gain;
            right[index] += wetRight * gain;
        }
    }

    private void Tune(float decay, float damping)
    {
        (_decay, _damping) = (decay, damping);
        foreach (var comb in _left.Concat(_right)) comb.Tune(decay, damping);
    }

    private static Comb[] Combs(int spread) => [.. CombDelays.Select(delay => new Comb(Length(delay + spread)))];
    private static AllPass[] Passes(int spread) => [.. AllPassDelays.Select(delay => new AllPass(Length(delay + spread)))];
    private static int Length(int delay) => (int)MathF.Round(delay * AudioRenderer.SampleRate / DelayRate);

    private sealed class Comb(int length)
    {
        private readonly float[] _line = new float[length];
        private int _index;
        private float _feedback, _damping, _scale, _held;

        public void Tune(float decay, float damping)
        {
            _feedback = MathF.Pow(10, -3f * length / (AudioRenderer.SampleRate * decay));
            _damping = damping * 0.9f;
            _scale = MathF.Sqrt((1 - _feedback * _feedback) / CombDelays.Length);
        }

        public float Next(float input)
        {
            var output = _line[_index];
            _held = output + (_held - output) * _damping;
            if (MathF.Abs(_held) < 1e-15f) _held = 0;
            _line[_index] = input * _scale + _held * _feedback;
            if (++_index == length) _index = 0;
            return output;
        }
    }

    private sealed class AllPass(int length)
    {
        private const float Gain = 0.5f;
        private readonly float[] _line = new float[length];
        private int _index;

        public float Next(float input)
        {
            var delayed = _line[_index];
            var stored = input + delayed * Gain;
            _line[_index] = MathF.Abs(stored) < 1e-15f ? 0 : stored;
            if (++_index == length) _index = 0;
            return delayed - stored * Gain;
        }
    }
}
