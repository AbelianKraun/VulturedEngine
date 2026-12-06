namespace Vultured.Animation;

/// <summary>How the segment that starts at a key is interpolated.</summary>
public enum KeyInterpolation { Constant, Linear, CubicHermite }

/// <summary>How a key's tangents are chosen.</summary>
public enum TangentMode
{
    /// <summary>Smooth: a three-point slope through the neighbours (a one-sided slope at the ends).</summary>
    Auto,

    /// <summary>Like <see cref="Auto"/> but never overshoots: flat at local extrema and at the ends.</summary>
    Clamped,

    /// <summary>Zero slope.</summary>
    Flat,

    /// <summary>The tangents stored in the key, in value units per second.</summary>
    Free,
}

/// <summary>What a curve does outside its first and last key.</summary>
public enum WrapMode { Clamp, Loop, PingPong }

/// <summary>One key of an <see cref="AnimationCurve"/>. Tangents matter only for <see cref="TangentMode.Free"/>.</summary>
public readonly record struct Keyframe(
    float Time,
    float Value,
    float InTangent = 0,
    float OutTangent = 0,
    KeyInterpolation Interpolation = KeyInterpolation.CubicHermite,
    TangentMode Tangents = TangentMode.Auto);

/// <summary>
/// A scalar function of time defined by keys, each with its own interpolation and tangents, and wrap modes for
/// time outside the keys. Usable as a width or alpha curve, or as a custom easing (<see cref="AsEasing"/>).
/// Not thread-safe.
/// </summary>
public sealed class AnimationCurve
{
    private readonly List<Keyframe> _keys = [];
    private float[] _inSlopes = [];
    private float[] _outSlopes = [];
    private bool _dirty = true;

    public AnimationCurve() { }

    public AnimationCurve(IEnumerable<Keyframe> keys)
    {
        foreach (var key in keys) AddKey(key);
    }

    public IReadOnlyList<Keyframe> Keys => _keys;
    public WrapMode PreWrap { get; set; } = WrapMode.Clamp;
    public WrapMode PostWrap { get; set; } = WrapMode.Clamp;

    public float StartTime => _keys.Count == 0 ? 0 : _keys[0].Time;
    public float EndTime => _keys.Count == 0 ? 0 : _keys[^1].Time;
    public float Duration => EndTime - StartTime;

    /// <summary>Adds a key, keeping them sorted by time; a key at an existing time replaces it. Returns its index.</summary>
    public int AddKey(Keyframe key)
    {
        if (!float.IsFinite(key.Time) || !float.IsFinite(key.Value)) throw new ArgumentException("A key needs finite time and value.", nameof(key));
        _dirty = true;
        var index = _keys.FindIndex(k => k.Time >= key.Time);
        if (index < 0) { _keys.Add(key); return _keys.Count - 1; }
        if (_keys[index].Time == key.Time) _keys[index] = key;
        else _keys.Insert(index, key);
        return index;
    }

    public int AddKey(float time, float value, KeyInterpolation interpolation = KeyInterpolation.CubicHermite,
        TangentMode tangents = TangentMode.Auto) =>
        AddKey(new Keyframe(time, value, 0, 0, interpolation, tangents));

    public void RemoveKey(int index)
    {
        _keys.RemoveAt(index);
        _dirty = true;
    }

    /// <summary>Replaces a key; the new time must keep the order, so move a key past its neighbour by removing and adding it.</summary>
    public void SetKey(int index, Keyframe key)
    {
        if ((index > 0 && key.Time <= _keys[index - 1].Time) || (index < _keys.Count - 1 && key.Time >= _keys[index + 1].Time))
            throw new ArgumentException("The key's time would change the order of the keys.", nameof(key));
        _keys[index] = key;
        _dirty = true;
    }

    /// <summary>Value at <paramref name="time"/>, with the wrap modes applied outside the keys. An empty curve is 0.</summary>
    public float Evaluate(float time) => Sample(time, derivative: false);

    /// <summary>Slope (value per second) at <paramref name="time"/>; 0 where a clamped end or a constant segment holds.</summary>
    public float EvaluateDerivative(float time) => Sample(time, derivative: true);

    /// <summary>The curve as an easing function of progress 0..1, for tweens; build it over keys spanning 0..1.</summary>
    public Func<float, float> AsEasing() => Evaluate;

    /// <summary>A straight ramp.</summary>
    public static AnimationCurve Linear(float time0, float value0, float time1, float value1) =>
        new([new Keyframe(time0, value0, Interpolation: KeyInterpolation.Linear), new Keyframe(time1, value1, Interpolation: KeyInterpolation.Linear)]);

    /// <summary>A constant value over the time range.</summary>
    public static AnimationCurve Constant(float time0, float time1, float value) =>
        new([new Keyframe(time0, value, Interpolation: KeyInterpolation.Constant), new Keyframe(time1, value, Interpolation: KeyInterpolation.Constant)]);

    /// <summary>Smooth ease in and out: flat at both keys, like a smoothstep.</summary>
    public static AnimationCurve EaseInOut(float time0, float value0, float time1, float value1) =>
        new([new Keyframe(time0, value0, Tangents: TangentMode.Flat), new Keyframe(time1, value1, Tangents: TangentMode.Flat)]);

    private float Sample(float time, bool derivative)
    {
        if (_keys.Count == 0) return 0;
        if (_keys.Count == 1) return derivative ? 0 : _keys[0].Value;
        Prepare();

        var first = _keys[0].Time;
        var last = _keys[^1].Time;
        var flip = false;
        if (time < first || time > last)
        {
            var before = time < first;
            var wrap = before ? PreWrap : PostWrap;
            if (wrap == WrapMode.Clamp) return derivative ? 0 : _keys[before ? 0 : ^1].Value;
            var span = last - first;
            var cycles = MathF.Floor((time - first) / span);
            var local = time - first - cycles * span;
            if (wrap == WrapMode.PingPong && ((long)cycles & 1) != 0)
            {
                local = span - local;
                flip = true;
            }
            time = first + local;
        }

        var i = FindSegment(time);
        var value = EvaluateSegment(i, time, derivative);
        return derivative && flip ? -value : value;
    }

    private int FindSegment(float time)
    {
        int lo = 0, hi = _keys.Count - 2;
        while (lo < hi)
        {
            var mid = (lo + hi + 1) >> 1;
            if (_keys[mid].Time <= time) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    private float EvaluateSegment(int i, float time, bool derivative)
    {
        var a = _keys[i];
        var b = _keys[i + 1];
        var h = b.Time - a.Time;
        switch (a.Interpolation)
        {
            case KeyInterpolation.Constant:
                return derivative ? 0 : time >= b.Time ? b.Value : a.Value;
            case KeyInterpolation.Linear:
                return derivative ? (b.Value - a.Value) / h : a.Value + (b.Value - a.Value) * ((time - a.Time) / h);
        }

        var s = (time - a.Time) / h;
        float m0 = _outSlopes[i] * h, m1 = _inSlopes[i + 1] * h;
        float s2 = s * s, s3 = s2 * s;
        if (derivative)
            return ((6 * s2 - 6 * s) * a.Value + (3 * s2 - 4 * s + 1) * m0 + (-6 * s2 + 6 * s) * b.Value + (3 * s2 - 2 * s) * m1) / h;
        return (2 * s3 - 3 * s2 + 1) * a.Value + (s3 - 2 * s2 + s) * m0 + (-2 * s3 + 3 * s2) * b.Value + (s3 - s2) * m1;
    }

    private void Prepare()
    {
        if (!_dirty) return;
        var n = _keys.Count;
        _inSlopes = new float[n];
        _outSlopes = new float[n];
        for (var i = 0; i < n; i++)
        {
            var key = _keys[i];
            float slope;
            switch (key.Tangents)
            {
                case TangentMode.Free:
                    _inSlopes[i] = key.InTangent;
                    _outSlopes[i] = key.OutTangent;
                    continue;
                case TangentMode.Flat:
                    slope = 0;
                    break;
                default:
                    slope = AutoSlope(i, clamped: key.Tangents == TangentMode.Clamped);
                    break;
            }
            _inSlopes[i] = _outSlopes[i] = slope;
        }
        _dirty = false;
    }

    /// <summary>Three-point slope for non-uniform spacing, optionally limited so the Hermite segments stay monotone.</summary>
    private float AutoSlope(int i, bool clamped)
    {
        var n = _keys.Count;
        if (i == 0 || i == n - 1)
        {
            if (clamped) return 0;
            var (a, b) = i == 0 ? (_keys[0], _keys[1]) : (_keys[n - 2], _keys[n - 1]);
            return (b.Value - a.Value) / (b.Time - a.Time);
        }

        var prev = _keys[i - 1];
        var key = _keys[i];
        var next = _keys[i + 1];
        var left = (key.Value - prev.Value) / (key.Time - prev.Time);
        var right = (next.Value - key.Value) / (next.Time - key.Time);
        if (clamped && left * right <= 0) return 0;

        var hl = key.Time - prev.Time;
        var hr = next.Time - key.Time;
        var slope = (left * hr + right * hl) / (hl + hr); // Weighted by the opposite spacing: exact for a parabola.
        if (clamped)
        {
            var limit = 3 * MathF.Min(MathF.Abs(left), MathF.Abs(right)); // Fritsch-Carlson bound for monotone cubics.
            slope = MathF.Sign(slope) * MathF.Min(MathF.Abs(slope), limit);
        }
        return slope;
    }
}
