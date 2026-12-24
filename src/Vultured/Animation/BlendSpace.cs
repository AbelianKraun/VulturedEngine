namespace Vultured;

/// <summary>A clip placed in a <see cref="BlendSpaceSettings"/>, by the parameter values at which it plays alone.</summary>
public sealed record BlendPoint
{
    public string Clip { get; init; } = "";
    public float X { get; init; }
    /// <summary>Used only in a 2D blend space.</summary>
    public float Y { get; init; }
}

/// <summary>Clips blended by one or two float parameters of the Animator, such as idle, walk and run by speed.</summary>
public sealed record BlendSpaceSettings
{
    public string Name { get; init; } = "Locomotion";
    /// <summary>The Animator parameter along X.</summary>
    public string ParameterX { get; init; } = "speed";
    /// <summary>The Animator parameter along Y. Null or empty makes the space 1D.</summary>
    public string? ParameterY { get; init; }
    public BlendPoint[] Points { get; init; } = [];
}

/// <summary>
/// A blend space of an <see cref="Animator"/>. In 1D the two clips around the parameter share the weight; in 2D every clip
/// loses weight towards each other one (gradient bands), so the points can lie anywhere. All its clips play in step: they
/// reach their ends together, in the weighted average of their lengths.
/// </summary>
public sealed class BlendSpace
{
    private readonly (int Clip, float X, float Y)[] _points;
    private readonly float[] _weights;
    private readonly IReadOnlyList<AnimationClip> _clips;

    internal BlendSpace(BlendSpaceSettings settings, IReadOnlyList<AnimationClip> clips, Func<string, int> find)
    {
        Settings = settings;
        Name = settings.Name;
        ParameterX = settings.ParameterX;
        ParameterY = string.IsNullOrEmpty(settings.ParameterY) ? null : settings.ParameterY;
        _clips = clips;
        var points = settings.Points.Select(point => (Clip: find(point.Clip), point.X, point.Y));
        _points = [.. ParameterY is null ? points.OrderBy(point => point.X) : points];
        if (_points.Length == 0) throw new ArgumentException($"Blend space '{Name}' has no clips.", nameof(settings));
        _weights = new float[_points.Length];
        Update(0, 0);
    }

    public BlendSpaceSettings Settings { get; }
    public string Name { get; }
    public string ParameterX { get; }
    public string? ParameterY { get; }
    public int Count => _points.Length;

    /// <summary>The weights of the last update, one per point; they add up to 1.</summary>
    public ReadOnlySpan<float> Weights => _weights;

    /// <summary>Index in <see cref="ModelInstance.Clips"/> of the clip at <paramref name="point"/>.</summary>
    public int ClipAt(int point) => _points[point].Clip;

    /// <summary>Seconds of one pass at the current weights. Clips without a length do not count.</summary>
    public float Duration
    {
        get
        {
            var (seconds, weight) = (0f, 0f);
            for (var i = 0; i < _points.Length; i++)
                if (_clips[_points[i].Clip].Duration is > 0 and var duration)
                {
                    seconds += _weights[i] * duration;
                    weight += _weights[i];
                }
            return weight > 0 ? seconds / weight : 0;
        }
    }

    internal void Update(Animator animator) => Update(animator.GetFloat(ParameterX), ParameterY is { } y ? animator.GetFloat(y) : 0);

    internal void Update(float x, float y)
    {
        if (ParameterY is null) Line(x);
        else Plane(x, y);
    }

    private void Line(float x)
    {
        Array.Clear(_weights);
        var next = 0;
        while (next < _points.Length && _points[next].X <= x) next++;
        if (next == 0) _weights[0] = 1;
        else if (next == _points.Length) _weights[^1] = 1;
        else
        {
            var share = (x - _points[next - 1].X) / (_points[next].X - _points[next - 1].X);
            _weights[next - 1] = 1 - share;
            _weights[next] = share;
        }
    }

    private void Plane(float x, float y)
    {
        var total = 0f;
        for (var i = 0; i < _points.Length; i++)
        {
            var weight = 1f;
            for (var j = 0; j < _points.Length; j++)
            {
                var (dx, dy) = (_points[j].X - _points[i].X, _points[j].Y - _points[i].Y);
                var length = dx * dx + dy * dy;
                if (length > 0) weight = MathF.Min(weight, 1 - ((x - _points[i].X) * dx + (y - _points[i].Y) * dy) / length);
            }
            total += _weights[i] = MathF.Max(0, weight);
        }
        for (var i = 0; i < _weights.Length; i++) _weights[i] /= total;
    }
}
