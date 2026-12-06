using System.Numerics;

namespace Vultured;

internal readonly record struct WaterImpulse(Vector2 GridPosition, float GridRadius, float Velocity);

/// <summary>CPU mirror of the compute grid. Cells hold height and velocity per fixed step.</summary>
internal sealed class RippleGrid
{
    internal const int Size = 128;
    internal const float StepSeconds = 1f / 120;
    internal const float Damping = 0.985f;
    private Vector2[] _current = new Vector2[Size * Size];
    private Vector2[] _next = new Vector2[Size * Size];

    internal RippleGrid(Vector2 center, float extent)
    {
        Spacing = extent / (Size - 1);
        Origin = center - new Vector2(extent * 0.5f);
        var courant = MathF.Min(0.65f, 4 * StepSeconds / Spacing);
        CourantSquared = courant * courant;
    }

    internal Vector2 Origin { get; }
    internal float Spacing { get; }
    internal float CourantSquared { get; }
    internal ReadOnlySpan<Vector2> Cells => _current;
    internal Vector2 ToGrid(Vector2 position) => (position - Origin) * (1 / Spacing);

    internal void Impulse(in WaterImpulse impulse)
    {
        var center = impulse.GridPosition;
        var radius = impulse.GridRadius;
        var min = Vector2.Clamp(center - new Vector2(radius), Vector2.One, new Vector2(Size - 2));
        var max = Vector2.Clamp(center + new Vector2(radius), Vector2.One, new Vector2(Size - 2));
        for (var z = (int)min.Y; z <= (int)max.Y; z++)
        for (var x = (int)min.X; x <= (int)max.X; x++)
        {
            var weight = MathF.Max(1 - Vector2.Distance(new Vector2(x, z), center) / radius, 0);
            _current[z * Size + x].Y += impulse.Velocity * weight * weight;
        }
    }

    // Damped symplectic step of h_tt = c² laplacian(h), with a fixed zero boundary.
    internal void Step(float damping = Damping)
    {
        for (var z = 1; z < Size - 1; z++)
        for (var x = 1; x < Size - 1; x++)
        {
            var i = z * Size + x;
            var height = _current[i].X;
            var laplacian = _current[i - 1].X + _current[i + 1].X
                + _current[i - Size].X + _current[i + Size].X - 4 * height;
            var velocity = damping * _current[i].Y + CourantSquared * laplacian;
            _next[i] = new Vector2(height + velocity, velocity);
        }
        (_current, _next) = (_next, _current);
    }

    internal float Height(Vector2 position)
    {
        var grid = ToGrid(position);
        if (grid.X < 0 || grid.Y < 0 || grid.X >= Size - 1 || grid.Y >= Size - 1) return 0;
        var x = (int)grid.X;
        var z = (int)grid.Y;
        var i = z * Size + x;
        var a = float.Lerp(_current[i].X, _current[i + 1].X, grid.X - x);
        var b = float.Lerp(_current[i + Size].X, _current[i + Size + 1].X, grid.X - x);
        return float.Lerp(a, b, grid.Y - z);
    }
}
