using System.Numerics;

namespace Vultured.Animation;

/// <summary>
/// Linear RGBA colours (X, Y, Z, W) at positions along 0..1, blended linearly between stops.
/// Used for trail colour over age. Not thread-safe.
/// </summary>
public sealed class ColorGradient
{
    private readonly List<(float Position, Vector4 Color)> _stops = [];

    public ColorGradient() { }

    public ColorGradient(Vector4 solid) => Add(0, solid);

    public ColorGradient(Vector4 start, Vector4 end)
    {
        Add(0, start);
        Add(1, end);
    }

    public int Count => _stops.Count;

    /// <summary>Adds a stop, keeping them sorted; a stop at an existing position replaces it.</summary>
    public ColorGradient Add(float position, Vector4 color)
    {
        var index = _stops.FindIndex(s => s.Position >= position);
        if (index < 0) _stops.Add((position, color));
        else if (_stops[index].Position == position) _stops[index] = (position, color);
        else _stops.Insert(index, (position, color));
        return this;
    }

    /// <summary>Colour at <paramref name="t"/>; the first and last stop hold outside their positions. Empty is opaque white.</summary>
    public Vector4 Evaluate(float t)
    {
        if (_stops.Count == 0) return Vector4.One;
        if (t <= _stops[0].Position) return _stops[0].Color;
        if (t >= _stops[^1].Position) return _stops[^1].Color;
        var i = 1;
        while (_stops[i].Position < t) i++;
        var (p0, c0) = _stops[i - 1];
        var (p1, c1) = _stops[i];
        return Vector4.Lerp(c0, c1, (t - p0) / (p1 - p0));
    }
}
