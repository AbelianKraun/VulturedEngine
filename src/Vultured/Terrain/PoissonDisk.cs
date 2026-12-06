using System.Numerics;

namespace Vultured;

/// <summary>Points on a plane with a uniform grid for neighbour queries within a fixed radius.</summary>
internal sealed class PointGrid
{
    private readonly Vector2 _min;
    private readonly float _cell;
    private readonly int _cells;
    private readonly List<Vector2>[] _buckets;

    public PointGrid(Vector2 min, float size, float cell)
    {
        _min = min;
        _cell = cell;
        _cells = Math.Max((int)MathF.Ceiling(size / cell), 1);
        _buckets = new List<Vector2>[_cells * _cells];
    }

    public void Add(Vector2 point)
    {
        var (x, y) = CellOf(point);
        (_buckets[y * _cells + x] ??= []).Add(point);
    }

    /// <summary>True when some point lies closer than <paramref name="radius"/>. The radius may exceed the cell size.</summary>
    public bool AnyWithin(Vector2 point, float radius)
    {
        var reach = (int)MathF.Ceiling(radius / _cell);
        var (cx, cy) = CellOf(point);
        for (var y = Math.Max(cy - reach, 0); y <= Math.Min(cy + reach, _cells - 1); y++)
        for (var x = Math.Max(cx - reach, 0); x <= Math.Min(cx + reach, _cells - 1); x++)
        {
            if (_buckets[y * _cells + x] is not { } bucket) continue;
            foreach (var other in bucket)
                if (Vector2.DistanceSquared(point, other) < radius * radius) return true;
        }
        return false;
    }

    private (int X, int Y) CellOf(Vector2 point) => (
        Math.Clamp((int)((point.X - _min.X) / _cell), 0, _cells - 1),
        Math.Clamp((int)((point.Y - _min.Y) / _cell), 0, _cells - 1));
}

/// <summary>
/// Bridson's Poisson-disk sampling: random points over a square with no two closer than a minimum
/// distance, packed more evenly than uniform random scattering.
/// </summary>
internal static class PoissonDisk
{
    private const int Attempts = 30;

    /// <param name="accept">Rules a point must pass; rejected points are never placed.</param>
    /// <param name="avoid">Points already placed by something else (other plants); candidates stay <paramref name="avoidRadius"/> away from them.</param>
    public static List<Vector2> Sample(Vector2 min, float size, float radius, Random random,
        Func<Vector2, bool> accept, PointGrid? avoid = null, float avoidRadius = 0f)
    {
        var points = new List<Vector2>();
        var grid = new PointGrid(min, size, radius / MathF.Sqrt(2));
        var active = new List<Vector2>();

        bool TryPlace(Vector2 p)
        {
            if (p.X < min.X || p.Y < min.Y || p.X >= min.X + size || p.Y >= min.Y + size) return false;
            if (grid.AnyWithin(p, radius)) return false;
            if (avoid is not null && avoid.AnyWithin(p, avoidRadius)) return false;
            if (!accept(p)) return false;
            grid.Add(p);
            points.Add(p);
            active.Add(p);
            return true;
        }

        // Ground the rules reject can split the map into islands, so seed the fill from many random spots.
        var seeds = (int)(size * size / (radius * radius));
        for (var i = 0; i < seeds; i++)
        {
            if (!TryPlace(min + new Vector2(random.NextSingle(), random.NextSingle()) * size)) continue;
            while (active.Count > 0)
            {
                var index = random.Next(active.Count);
                var origin = active[index];
                var placed = false;
                for (var k = 0; k < Attempts && !placed; k++)
                {
                    var angle = random.NextSingle() * MathF.Tau;
                    var distance = radius * (1f + random.NextSingle());
                    placed = TryPlace(origin + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * distance);
                }
                if (!placed)
                {
                    active[index] = active[^1];
                    active.RemoveAt(active.Count - 1);
                }
            }
        }
        return points;
    }
}
