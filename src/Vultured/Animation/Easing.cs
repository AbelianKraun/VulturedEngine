namespace Vultured.Animation;

/// <summary>Named easing functions: each maps progress 0..1 to eased progress, with f(0) = 0 and f(1) = 1.</summary>
public enum EaseType
{
    Linear,
    QuadIn, QuadOut, QuadInOut,
    CubicIn, CubicOut, CubicInOut,
    QuartIn, QuartOut, QuartInOut,
    QuintIn, QuintOut, QuintInOut,
    SineIn, SineOut, SineInOut,
    ExpoIn, ExpoOut, ExpoInOut,
    CircIn, CircOut, CircInOut,
    BackIn, BackOut, BackInOut,
    ElasticIn, ElasticOut, ElasticInOut,
    BounceIn, BounceOut, BounceInOut,
}

/// <summary>Which jumps a CSS <c>steps()</c> function has, as in <c>jump-start</c> and <c>jump-end</c>.</summary>
public enum StepPosition { JumpStart, JumpEnd, JumpNone, JumpBoth }

/// <summary>
/// Easing curves. The named ones follow the well-known shapes catalogued by Robert Penner (the formulas are
/// written out here); <see cref="CubicBezier"/> and <see cref="Steps"/> follow the CSS timing functions.
/// Inputs outside 0..1 are clamped.
/// </summary>
public static class Easing
{
    private const float BackOvershoot = 1.70158f;
    private const float BackOvershootInOut = BackOvershoot * 1.525f;
    private const float TwoPi = 2f * MathF.PI;

    private static readonly Func<float, float>[] Table = BuildTable();

    /// <summary>Eased progress for a named curve.</summary>
    public static float Evaluate(EaseType type, float t) => Table[(int)type](t);

    /// <summary>The function of a named curve, cached.</summary>
    public static Func<float, float> Get(EaseType type) => Table[(int)type];

    /// <summary>
    /// CSS <c>cubic-bezier(x1, y1, x2, y2)</c>: a Bézier from (0,0) to (1,1) with the two control points given, solved
    /// for y at a given x. x1 and x2 must lie in 0..1; the y values may leave it to overshoot.
    /// </summary>
    public static Func<float, float> CubicBezier(float x1, float y1, float x2, float y2)
    {
        if (x1 is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(x1), "The x coordinates of a CSS cubic-bezier must be within 0..1.");
        if (x2 is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(x2), "The x coordinates of a CSS cubic-bezier must be within 0..1.");
        if (x1 == y1 && x2 == y2) return Table[(int)EaseType.Linear];

        // Coefficients of B(s) = ((a s + b) s + c) s per axis, with endpoints (0,0) and (1,1).
        float cx = 3 * x1, bx = 3 * (x2 - x1) - cx, ax = 1 - cx - bx;
        float cy = 3 * y1, by = 3 * (y2 - y1) - cy, ay = 1 - cy - by;
        return x =>
        {
            if (x <= 0) return 0;
            if (x >= 1) return 1;
            var s = x; // Newton from the identity guess converges in a few steps on most curves.
            for (var i = 0; i < 8; i++)
            {
                var error = ((ax * s + bx) * s + cx) * s - x;
                if (MathF.Abs(error) < 1e-6f) return ((ay * s + by) * s + cy) * s;
                var slope = (3 * ax * s + 2 * bx) * s + cx;
                if (MathF.Abs(slope) < 1e-6f) break;
                s -= error / slope;
            }
            float lo = 0, hi = 1; // Flat spots: bisect, x(s) is monotone for x1, x2 in 0..1.
            s = x;
            for (var i = 0; i < 40; i++)
            {
                var value = ((ax * s + bx) * s + cx) * s;
                if (MathF.Abs(value - x) < 1e-6f) break;
                if (value < x) lo = s; else hi = s;
                s = (lo + hi) * 0.5f;
            }
            return ((ay * s + by) * s + cy) * s;
        };
    }

    /// <summary>CSS <c>steps(count, position)</c>: a staircase of equal jumps.</summary>
    public static Func<float, float> Steps(int count, StepPosition position = StepPosition.JumpEnd)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, position == StepPosition.JumpNone ? 2 : 1);
        var jumpsAtStart = position is StepPosition.JumpStart or StepPosition.JumpBoth;
        return t =>
        {
            if (t >= 1) return 1;
            var step = t <= 0 ? 0 : (int)MathF.Floor(t * count);
            return Level(step + (jumpsAtStart ? 1 : 0));
        };

        float Level(int step) => position switch
        {
            StepPosition.JumpNone => step / (count - 1f),
            StepPosition.JumpBoth => step / (count + 1f),
            _ => step / (float)count,
        };
    }

    private static Func<float, float>[] BuildTable()
    {
        var table = new Func<float, float>[Enum.GetValues<EaseType>().Length];
        table[(int)EaseType.Linear] = Clamped(t => t);
        Family(table, EaseType.QuadIn, t => t * t);
        Family(table, EaseType.CubicIn, t => t * t * t);
        Family(table, EaseType.QuartIn, t => t * t * t * t);
        Family(table, EaseType.QuintIn, t => t * t * t * t * t);
        table[(int)EaseType.SineIn] = Clamped(t => 1 - MathF.Cos(t * MathF.PI / 2));
        table[(int)EaseType.SineOut] = Clamped(t => MathF.Sin(t * MathF.PI / 2));
        table[(int)EaseType.SineInOut] = Clamped(t => 0.5f * (1 - MathF.Cos(MathF.PI * t)));
        table[(int)EaseType.ExpoIn] = Clamped(ExpoIn);
        table[(int)EaseType.ExpoOut] = Clamped(t => 1 - ExpoIn(1 - t));
        table[(int)EaseType.ExpoInOut] = Clamped(t => t < 0.5f ? 0.5f * ExpoIn(2 * t) : 1 - 0.5f * ExpoIn(2 - 2 * t));
        table[(int)EaseType.CircIn] = Clamped(t => 1 - MathF.Sqrt(1 - t * t));
        table[(int)EaseType.CircOut] = Clamped(t => MathF.Sqrt(1 - (t - 1) * (t - 1)));
        table[(int)EaseType.CircInOut] = Clamped(t => t < 0.5f
            ? 0.5f * (1 - MathF.Sqrt(1 - 4 * t * t))
            : 0.5f * (MathF.Sqrt(1 - (2 * t - 2) * (2 * t - 2)) + 1));
        table[(int)EaseType.BackIn] = Clamped(t => BackIn(t, BackOvershoot));
        table[(int)EaseType.BackOut] = Clamped(t => 1 - BackIn(1 - t, BackOvershoot));
        table[(int)EaseType.BackInOut] = Clamped(t => t < 0.5f
            ? 0.5f * BackIn(2 * t, BackOvershootInOut)
            : 1 - 0.5f * BackIn(2 - 2 * t, BackOvershootInOut));
        table[(int)EaseType.ElasticIn] = Clamped(ElasticIn);
        table[(int)EaseType.ElasticOut] = Clamped(t => 1 - ElasticIn(1 - t));
        table[(int)EaseType.ElasticInOut] = Clamped(t => t < 0.5f ? 0.5f * ElasticIn(2 * t) : 1 - 0.5f * ElasticIn(2 - 2 * t));
        table[(int)EaseType.BounceOut] = Clamped(BounceOut);
        table[(int)EaseType.BounceIn] = Clamped(t => 1 - BounceOut(1 - t));
        table[(int)EaseType.BounceInOut] = Clamped(t => t < 0.5f ? 0.5f * (1 - BounceOut(1 - 2 * t)) : 0.5f * (1 + BounceOut(2 * t - 1)));
        return table;
    }

    /// <summary>Fills In, Out and InOut of a curve from its In form: Out mirrors it, InOut joins two halves.</summary>
    private static void Family(Func<float, float>[] table, EaseType first, Func<float, float> easeIn)
    {
        var index = (int)first;
        table[index] = Clamped(easeIn);
        table[index + 1] = Clamped(t => 1 - easeIn(1 - t));
        table[index + 2] = Clamped(t => t < 0.5f ? 0.5f * easeIn(2 * t) : 1 - 0.5f * easeIn(2 - 2 * t));
    }

    private static Func<float, float> Clamped(Func<float, float> f) => t => t <= 0 ? 0 : t >= 1 ? 1 : f(t);

    private static float ExpoIn(float t) => t <= 0 ? 0 : MathF.Pow(2, 10 * t - 10); // The textbook form: jumps by 2^-10 just after 0.

    private static float BackIn(float t, float overshoot) => ((overshoot + 1) * t - overshoot) * t * t;

    private static float ElasticIn(float t)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        return -MathF.Pow(2, 10 * t - 10) * MathF.Sin((t * 10 - 10.75f) * (TwoPi / 3));
    }

    private static float BounceOut(float t)
    {
        const float n = 7.5625f, d = 2.75f;
        if (t < 1 / d) return n * t * t;
        if (t < 2 / d) { t -= 1.5f / d; return n * t * t + 0.75f; }
        if (t < 2.5f / d) { t -= 2.25f / d; return n * t * t + 0.9375f; }
        t -= 2.625f / d;
        return n * t * t + 0.984375f;
    }
}
