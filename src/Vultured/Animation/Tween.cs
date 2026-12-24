using System.Numerics;

namespace Vultured.Animation;

/// <summary>
/// Something that plays out over time. <see cref="Advance"/> takes seconds and returns the part of them left over
/// once the tween finished, so a sequence can start its next step in the same frame and a long frame loses no time.
/// </summary>
public interface ITween
{
    bool IsFinished { get; }

    /// <summary>Seconds from start to finish including delays; infinite when it repeats forever.</summary>
    float Duration { get; }

    /// <summary>Plays <paramref name="seconds"/> and returns the unused time (zero unless this tween finished).</summary>
    float Advance(float seconds);

    /// <summary>Returns to the state before the first <see cref="Advance"/>.</summary>
    void Reset();
}

/// <summary>A tween that a rewind can take back without calling anybody.</summary>
internal interface ISeekableTween : ITween
{
    /// <summary>Seconds played, with the delay.</summary>
    float Elapsed { get; }
    void Return(float elapsed);
}

/// <summary>
/// Animates a value of type <typeparamref name="T"/> from one value to another and hands each frame's value to a
/// setter. Configure it with the chainable methods, then give it to a <see cref="TweenManager"/> or call
/// <see cref="ITween.Advance"/> yourself.
/// </summary>
public sealed class Tween<T> : ISeekableTween
{
    private readonly Func<T, T, float, T> _lerp;
    private readonly Action<T> _setter;
    private readonly Func<T>? _readFrom;
    private T _from;
    private readonly T _to;
    private Func<float, float> _ease = Easing.Get(EaseType.Linear);
    private float _duration;
    private float _delay;
    private int _repeat;
    private bool _yoyo;
    private Action? _onStart;
    private Action<T>? _onUpdate;
    private Action? _onComplete;
    private float _delayLeft;
    private float _time;
    private bool _started;

    /// <param name="from">Start value; with <paramref name="readFrom"/> it is read when the tween begins instead.</param>
    public Tween(T from, T to, float duration, Func<T, T, float, T> lerp, Action<T> setter, Func<T>? readFrom = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(duration);
        _from = from;
        _to = to;
        _duration = duration;
        _lerp = lerp;
        _setter = setter;
        _readFrom = readFrom;
    }

    public bool IsFinished { get; private set; }

    /// <summary>The most recent value handed to the setter, or <c>default</c> before the first.</summary>
    public T Value { get; private set; } = default!;

    /// <summary>Progress through the current repeat, 0..1, before easing.</summary>
    public float Progress { get; private set; }

    public float Duration => _delay + (_repeat < 0 ? float.PositiveInfinity : _duration * (_repeat + 1));

    public Tween<T> SetEase(Func<float, float> ease) { _ease = ease; return this; }
    public Tween<T> SetEase(EaseType ease) { _ease = Easing.Get(ease); return this; }

    public Tween<T> SetDelay(float seconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        _delay = seconds;
        _delayLeft = seconds;
        return this;
    }

    /// <summary>Plays <paramref name="count"/> more times after the first (-1 forever); with <paramref name="yoyo"/> every other play runs backwards.</summary>
    public Tween<T> SetRepeat(int count, bool yoyo = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, -1);
        _repeat = count;
        _yoyo = yoyo;
        return this;
    }

    public Tween<T> OnStart(Action callback) { _onStart = callback; return this; }
    public Tween<T> OnUpdate(Action<T> callback) { _onUpdate = callback; return this; }
    public Tween<T> OnComplete(Action callback) { _onComplete = callback; return this; }

    public float Advance(float seconds)
    {
        if (IsFinished) return seconds;
        seconds = MathF.Max(seconds, 0);
        if (_delayLeft > 0)
        {
            var wait = MathF.Min(seconds, _delayLeft);
            _delayLeft -= wait;
            seconds -= wait;
            if (_delayLeft > 0) return 0;
        }

        if (!_started)
        {
            _started = true;
            if (_readFrom is not null) _from = _readFrom();
            _onStart?.Invoke();
        }

        var total = _repeat < 0 ? float.PositiveInfinity : _duration * (_repeat + 1);
        var step = MathF.Min(seconds, total - _time);
        _time += step;
        Apply(done: _time >= total);
        if (_time < total) return 0;

        IsFinished = true;
        _onComplete?.Invoke();
        return seconds - step;
    }

    public void Reset()
    {
        IsFinished = false;
        _started = false;
        _time = 0;
        _delayLeft = _delay;
        Progress = 0;
    }

    float ISeekableTween.Elapsed => _delay - _delayLeft + _time;

    void ISeekableTween.Return(float elapsed)
    {
        _delayLeft = MathF.Max(0, _delay - elapsed);
        _time = MathF.Max(0, elapsed - _delay);
        _started = _delayLeft <= 0 && _started;
        IsFinished = _started && _repeat >= 0 && _time >= _duration * (_repeat + 1);
    }

    private void Apply(bool done)
    {
        int iteration;
        float phase;
        if (_duration <= 0)
        {
            iteration = 0;
            phase = 1;
        }
        else if (done)
        {
            iteration = Math.Max(_repeat, 0);
            phase = 1;
        }
        else
        {
            iteration = (int)(_time / _duration);
            phase = (_time - iteration * _duration) / _duration;
        }

        if (_yoyo && (iteration & 1) == 1) phase = 1 - phase;
        Progress = phase;
        Value = _lerp(_from, _to, _ease(phase));
        _setter(Value);
        _onUpdate?.Invoke(Value);
    }
}

/// <summary>Waits for a time. Useful inside a <see cref="TweenSequence"/>.</summary>
public sealed class DelayTween(float seconds) : ITween
{
    private float _elapsed;

    public bool IsFinished => _elapsed >= seconds;
    public float Duration => seconds;

    public float Advance(float elapsed)
    {
        var step = MathF.Min(MathF.Max(elapsed, 0), seconds - _elapsed);
        _elapsed += step;
        return IsFinished ? elapsed - step : 0;
    }

    public void Reset() => _elapsed = 0;
}

/// <summary>Runs an action once, taking no time. Useful inside a <see cref="TweenSequence"/>.</summary>
public sealed class CallbackTween(Action action) : ITween
{
    public bool IsFinished { get; private set; }
    public float Duration => 0;

    public float Advance(float seconds)
    {
        if (!IsFinished)
        {
            IsFinished = true;
            action();
        }
        return seconds;
    }

    public void Reset() => IsFinished = false;
}

/// <summary>Plays its steps one after another; a step starts in the frame the previous one ends, with the spare time.</summary>
public sealed class TweenSequence : ITween
{
    private readonly List<ITween> _steps = [];
    private Action? _onComplete;
    private int _repeat;
    private int _index;
    private int _round;

    public bool IsFinished { get; private set; }

    public float Duration
    {
        get
        {
            var total = 0f;
            foreach (var step in _steps) total += step.Duration;
            return _repeat < 0 ? (total > 0 ? float.PositiveInfinity : 0) : total * (_repeat + 1);
        }
    }

    public TweenSequence Then(ITween step) { _steps.Add(step); return this; }
    public TweenSequence Wait(float seconds) => Then(new DelayTween(seconds));
    public TweenSequence Call(Action action) => Then(new CallbackTween(action));
    public TweenSequence OnComplete(Action callback) { _onComplete = callback; return this; }

    /// <summary>Plays the whole sequence <paramref name="count"/> more times after the first (-1 forever).</summary>
    public TweenSequence SetRepeat(int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, -1);
        _repeat = count;
        return this;
    }

    public float Advance(float seconds)
    {
        if (IsFinished) return seconds;
        seconds = MathF.Max(seconds, 0);
        while (true)
        {
            while (_index < _steps.Count)
            {
                seconds = _steps[_index].Advance(seconds);
                if (!_steps[_index].IsFinished) return 0;
                _index++;
            }

            // An endless sequence that takes no time would spin here forever, so it ends after one pass.
            var spins = _repeat < 0 && Duration == 0;
            if (_repeat >= 0 && _round >= _repeat || spins || _steps.Count == 0)
            {
                IsFinished = true;
                _onComplete?.Invoke();
                return seconds;
            }
            _round++;
            _index = 0;
            foreach (var step in _steps) step.Reset();
        }
    }

    public void Reset()
    {
        IsFinished = false;
        _index = 0;
        _round = 0;
        foreach (var step in _steps) step.Reset();
    }
}

/// <summary>Plays its members at the same time and finishes with the last of them.</summary>
public sealed class TweenGroup : ITween
{
    private readonly List<ITween> _members = [];
    private Action? _onComplete;
    private float _elapsed;

    public bool IsFinished { get; private set; }

    public float Duration
    {
        get
        {
            var longest = 0f;
            foreach (var member in _members) longest = MathF.Max(longest, member.Duration);
            return longest;
        }
    }

    public TweenGroup With(ITween member) { _members.Add(member); return this; }
    public TweenGroup OnComplete(Action callback) { _onComplete = callback; return this; }

    public float Advance(float seconds)
    {
        if (IsFinished) return seconds;
        seconds = MathF.Max(seconds, 0);
        _elapsed += seconds;
        var allDone = true;
        foreach (var member in _members)
        {
            member.Advance(seconds);
            allDone &= member.IsFinished;
        }
        if (!allDone) return 0;

        IsFinished = true;
        _onComplete?.Invoke();
        return MathF.Max(0, _elapsed - Duration);
    }

    public void Reset()
    {
        IsFinished = false;
        _elapsed = 0;
        foreach (var member in _members) member.Reset();
    }
}

/// <summary>Factories for tweens of the common value types. Colours are linear RGBA in a <see cref="Vector4"/>.</summary>
public static class Tween
{
    public static Tween<float> Float(float from, float to, float duration, Action<float> setter) =>
        new(from, to, duration, static (a, b, t) => a + (b - a) * t, setter);

    public static Tween<Vector2> Vector2(Vector2 from, Vector2 to, float duration, Action<Vector2> setter) =>
        new(from, to, duration, static (a, b, t) => a + (b - a) * t, setter);

    public static Tween<Vector3> Vector3(Vector3 from, Vector3 to, float duration, Action<Vector3> setter) =>
        new(from, to, duration, static (a, b, t) => a + (b - a) * t, setter);

    public static Tween<Vector4> Vector4(Vector4 from, Vector4 to, float duration, Action<Vector4> setter) =>
        new(from, to, duration, static (a, b, t) => a + (b - a) * t, setter);

    /// <summary>Spherical interpolation along the shortest arc.</summary>
    public static Tween<Quaternion> Quaternion(Quaternion from, Quaternion to, float duration, Action<Quaternion> setter) =>
        new(from, to, duration, static (a, b, t) => System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.Slerp(a, b, t)), setter);

    /// <summary>Linear RGBA colour; the blend happens in linear space, not gamma space.</summary>
    public static Tween<Vector4> Color(Vector4 from, Vector4 to, float duration, Action<Vector4> setter) =>
        Vector4(from, to, duration, setter);

    /// <summary>Animates from whatever <paramref name="getter"/> returns when the tween starts.</summary>
    public static Tween<float> Float(Func<float> getter, float to, float duration, Action<float> setter) =>
        new(0, to, duration, static (a, b, t) => a + (b - a) * t, setter, getter);

    public static Tween<Vector3> Vector3(Func<Vector3> getter, Vector3 to, float duration, Action<Vector3> setter) =>
        new(default, to, duration, static (a, b, t) => a + (b - a) * t, setter, getter);

    public static Tween<Quaternion> Quaternion(Func<Quaternion> getter, Quaternion to, float duration, Action<Quaternion> setter) =>
        new(default, to, duration, static (a, b, t) => System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.Slerp(a, b, t)), setter, getter);
}

/// <summary>Tweens of a node's local transform, starting from its value when the tween begins.</summary>
public static class NodeTweens
{
    public static Tween<Vector3> TweenPosition(this Node node, Vector3 to, float duration) =>
        Tween.Vector3(() => node.Transform.Position, to, duration, v => node.Transform.Position = v);

    public static Tween<Vector3> TweenScale(this Node node, Vector3 to, float duration) =>
        Tween.Vector3(() => node.Transform.Scale, to, duration, v => node.Transform.Scale = v);

    public static Tween<Quaternion> TweenRotation(this Node node, Quaternion to, float duration) =>
        Tween.Quaternion(() => node.Transform.Rotation, to, duration, q => node.Transform.Rotation = q);
}
