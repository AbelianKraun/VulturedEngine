using System.Numerics;

namespace Vultured;

/// <summary>Which part of the picture automatic exposure looks at.</summary>
public enum ExposureMetering
{
    /// <summary>The middle of the picture counts most and the corners least, as in a camera.</summary>
    CenterWeighted,
    /// <summary>Every part counts the same.</summary>
    Average,
}

/// <summary>
/// The eye of one view while <see cref="PostProcessSettings.AutoExposure"/> is on: the brightness it measured and the
/// exposure it has adapted to. <see cref="Scene.ExposureMeter"/> is the main camera's.
/// </summary>
public sealed class ExposureMeter
{
    /// <summary>The luminance that reads as EV 0.</summary>
    internal const float MiddleGrey = 0.18f;

    // Texels darker or brighter than this many stops around middle grey count as that far.
    private const float Reach = 16;
    private const int Bins = 128;
    // The darkest and the brightest share of the picture that do not count, so a lamp or a black corner does not pull the exposure.
    private const float DarkCut = 0.1f, BrightCut = 0.05f;
    // The weight of the corners of a centre-weighted picture.
    private const float CornerWeight = 0.1f;

    private bool _measured, _snap = true;
    private ulong _frame = ulong.MaxValue;

    /// <summary>
    /// The brightness of the last measured picture in stops above middle grey (0.18), before the limits and without
    /// exposure. The result arrives a few frames after the picture.
    /// </summary>
    public float Ev { get; private set; }

    /// <summary>The stops automatic exposure adds now, positive to brighten a dark picture. It follows <see cref="Ev"/> at the adaptation speeds.</summary>
    public float Stops { get; private set; }

    /// <summary>What automatic exposure multiplies <see cref="SceneRendering.Exposure"/> by: two to the power of <see cref="Stops"/>.</summary>
    public float Multiplier => Stops == 0 ? 1 : MathF.Pow(2, Stops);

    /// <summary>Counts the resets, so a measurement of a picture from before one is dropped.</summary>
    internal int Generation { get; private set; }

    /// <summary>Forgets what the eye adapted to: the next measurement applies at once. Call it at a camera cut or a teleport.</summary>
    public void Reset()
    {
        _measured = false;
        _snap = true;
        Generation++;
    }

    internal void Measured(float ev)
    {
        Ev = ev;
        _measured = true;
    }

    /// <summary>Adapts over <paramref name="seconds"/>, once for each <paramref name="frame"/> however many views share the meter.</summary>
    /// <returns>The multiplier to draw with.</returns>
    internal float Advance(PostProcessSettings settings, float seconds, ulong frame)
    {
        if (frame == _frame) return Multiplier;
        _frame = frame;
        if (!settings.AutoExposure)
        {
            // The eye keeps nothing of a fixed exposure, so a later switch to automatic starts from it and adapts.
            if (_snap) Stops = 0;
            (_snap, _measured) = (false, false);
            if (Stops == 0) return 1;
            Follow(0, settings, seconds);
            if (MathF.Abs(Stops) < 1e-3f) Stops = 0;
            return Multiplier;
        }
        if (!_measured) return Multiplier;
        var target = settings.ExposureCompensation - Math.Clamp(Ev, settings.MinEv, MathF.Max(settings.MinEv, settings.MaxEv));
        if (_snap) Stops = target;
        else Follow(target, settings, seconds);
        _snap = false;
        return Multiplier;
    }

    private void Follow(float target, PostProcessSettings settings, float seconds)
    {
        // Fewer stops answer a brighter picture.
        var speed = target < Stops ? settings.AdaptationSpeedUp : settings.AdaptationSpeedDown;
        Stops += (target - Stops) * (1 - MathF.Exp(-MathF.Max(speed, 0) * MathF.Max(seconds, 0)));
    }

    /// <summary>
    /// The average brightness, in stops above middle grey, of a small linear RGBA half-float picture: the mean of a
    /// histogram of its log luminance without the darkest tenth and the brightest twentieth.
    /// </summary>
    internal static float Measure(ReadOnlySpan<Half> rgba, int width, int height, ExposureMetering metering)
    {
        Span<float> weights = stackalloc float[Bins];
        Span<float> sums = stackalloc float[Bins];
        weights.Clear();
        sums.Clear();
        var total = 0f;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var texel = rgba.Slice((y * width + x) * 4, 3);
            var luminance = Vector3.Dot(new((float)texel[0], (float)texel[1], (float)texel[2]), new(0.2126f, 0.7152f, 0.0722f));
            if (float.IsNaN(luminance)) continue;
            var ev = luminance > 0 ? Math.Clamp(MathF.Log2(luminance / MiddleGrey), -Reach, Reach) : -Reach;
            var weight = 1f;
            if (metering == ExposureMetering.CenterWeighted)
            {
                var fromCenter = new Vector2((x + 0.5f) / width, (y + 0.5f) / height) * 2 - Vector2.One;
                weight = float.Lerp(1, CornerWeight, MathF.Min(fromCenter.LengthSquared() * 0.5f, 1));
            }
            var bin = Math.Min((int)((ev + Reach) / (2 * Reach) * Bins), Bins - 1);
            weights[bin] += weight;
            sums[bin] += weight * ev;
            total += weight;
        }
        if (total <= 0) return -Reach;
        float first = total * DarkCut, last = total * (1 - BrightCut);
        float passed = 0, counted = 0, sum = 0;
        for (var bin = 0; bin < Bins; bin++)
        {
            if (weights[bin] <= 0) continue;
            var share = MathF.Min(passed + weights[bin], last) - MathF.Max(passed, first);
            if (share > 0)
            {
                sum += sums[bin] / weights[bin] * share;
                counted += share;
            }
            passed += weights[bin];
        }
        return counted > 0 ? sum / counted : -Reach;
    }
}
