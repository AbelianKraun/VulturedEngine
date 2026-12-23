using System.Numerics;

namespace Vultured;

/// <summary>
/// Square grid of terrain heights in world units, with no GPU state. Sample (x, z) sits at world
/// position <see cref="Origin"/> + (x, z) * <see cref="CellSize"/>. Heights are stored row by row,
/// index = z * <see cref="Samples"/> + x, which is also the layout a physics heightfield expects.
/// </summary>
public sealed class Heightfield
{
    private readonly float[] _heights;

    /// <summary>Samples along each side. A grid of N samples has N - 1 cells per side.</summary>
    public int Samples { get; }

    /// <summary>World size of one cell.</summary>
    public float CellSize { get; }

    /// <summary>World X and Z of sample (0, 0), the minimum corner.</summary>
    public Vector2 Origin { get; }

    public float MinHeight { get; }
    public float MaxHeight { get; }

    /// <summary>Side length of the terrain in world units.</summary>
    public float WorldSize => (Samples - 1) * CellSize;

    /// <summary>Row-major heights in world units. Do not modify; it backs <see cref="GetHeight"/>.</summary>
    public ReadOnlySpan<float> Heights => _heights;

    /// <param name="heights">World-space heights, row-major, <paramref name="samples"/> squared values. Copied.</param>
    public Heightfield(ReadOnlySpan<float> heights, int samples, float cellSize, Vector2 origin)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(samples, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(cellSize, 0f);
        if (heights.Length != samples * samples)
            throw new ArgumentException($"Expected {samples * samples} heights, got {heights.Length}.");

        _heights = heights.ToArray();
        Samples = samples;
        CellSize = cellSize;
        Origin = origin;
        MinHeight = _heights.Min();
        MaxHeight = _heights.Max();
    }

    /// <summary>Builds a field from heights in 0..1, scaled to <paramref name="heightScale"/> and centred on the world origin in X and Z.</summary>
    public static Heightfield FromNormalized(ReadOnlySpan<float> normalized, int samples, float worldSize, float heightScale,
        float baseHeight = 0f)
    {
        var heights = new float[normalized.Length];
        for (var i = 0; i < heights.Length; i++) heights[i] = baseHeight + normalized[i] * heightScale;
        var cell = worldSize / (samples - 1);
        return new Heightfield(heights, samples, cell, new Vector2(-worldSize / 2));
    }

    public float this[int x, int z] => _heights[z * Samples + x];

    /// <summary>Height at a world position, bilinearly interpolated. Positions outside clamp to the nearest edge.</summary>
    public float GetHeight(float x, float z)
    {
        var gx = Math.Clamp((x - Origin.X) / CellSize, 0f, Samples - 1);
        var gz = Math.Clamp((z - Origin.Y) / CellSize, 0f, Samples - 1);
        var ix = Math.Min((int)gx, Samples - 2);
        var iz = Math.Min((int)gz, Samples - 2);
        var fx = gx - ix;
        var fz = gz - iz;
        var h00 = this[ix, iz];
        var h10 = this[ix + 1, iz];
        var h01 = this[ix, iz + 1];
        var h11 = this[ix + 1, iz + 1];
        return float.Lerp(float.Lerp(h00, h10, fx), float.Lerp(h01, h11, fx), fz);
    }

    /// <summary>Unit surface normal at a world position, from central differences of <see cref="GetHeight"/>.</summary>
    public Vector3 GetNormal(float x, float z)
    {
        var d = CellSize;
        var dx = (GetHeight(x + d, z) - GetHeight(x - d, z)) / (2 * d);
        var dz = (GetHeight(x, z + d) - GetHeight(x, z - d)) / (2 * d);
        return Vector3.Normalize(new Vector3(-dx, 1, -dz));
    }

    /// <summary>The surface straight below <paramref name="origin"/> and at most <paramref name="distance"/> away; false outside the field.</summary>
    internal bool FindBelow(Vector3 origin, float distance, out Vector3 point, out Vector3 normal)
    {
        (point, normal) = (default, default);
        if (origin.X < Origin.X || origin.X > Origin.X + WorldSize || origin.Z < Origin.Y || origin.Z > Origin.Y + WorldSize) return false;
        var height = GetHeight(origin.X, origin.Z);
        if (height > origin.Y || height < origin.Y - distance) return false;
        (point, normal) = (origin with { Y = height }, GetNormal(origin.X, origin.Z));
        return true;
    }

    /// <summary>Slope angle in radians at a world position: 0 on flat ground, towards pi/2 on cliffs.</summary>
    public float GetSlope(float x, float z) => MathF.Acos(Math.Clamp(GetNormal(x, z).Y, -1f, 1f));

    /// <summary>
    /// Finds where a ray first meets the surface: marches in steps of half a cell, then bisects the
    /// step that crossed it. A ray that starts below the surface hits at distance zero.
    /// </summary>
    /// <param name="direction">Need not be normalised; <paramref name="distance"/> is along the normalised direction.</param>
    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out float distance)
    {
        distance = 0;
        if (direction.LengthSquared() < 1e-12f) return false;
        direction = Vector3.Normalize(direction);

        var local = origin - new Vector3(Origin.X, 0, Origin.Y);
        if (local.X >= 0 && local.X <= WorldSize && local.Z >= 0 && local.Z <= WorldSize
            && origin.Y <= GetHeight(origin.X, origin.Z))
            return true; // Starts underground.

        var min = new Vector3(Origin.X, MinHeight, Origin.Y);
        var max = new Vector3(Origin.X + WorldSize, MaxHeight, Origin.Y + WorldSize);
        if (!IntersectBox(origin, direction, min, max, out var enter, out var exit)) return false;
        var start = MathF.Max(enter, 0f);
        var end = MathF.Min(exit, maxDistance);
        if (start > end) return false;

        float Above(float t)
        {
            var p = origin + direction * t;
            return p.Y - GetHeight(p.X, p.Z);
        }

        if (Above(start) <= 0)
        {
            distance = start;
            return true;
        }

        var horizontal = MathF.Sqrt(direction.X * direction.X + direction.Z * direction.Z);
        var step = CellSize * 0.5f / MathF.Max(horizontal, 0.125f);
        var previous = start;
        for (var t = start + step; ; t += step)
        {
            var current = MathF.Min(t, end);
            if (Above(current) <= 0)
            {
                var low = previous;
                var high = current;
                for (var i = 0; i < 24; i++)
                {
                    var mid = (low + high) * 0.5f;
                    if (Above(mid) <= 0) high = mid; else low = mid;
                }
                distance = high;
                return true;
            }
            if (current >= end) return false;
            previous = current;
        }
    }

    private static bool IntersectBox(Vector3 origin, Vector3 direction, Vector3 min, Vector3 max, out float enter, out float exit)
    {
        enter = float.NegativeInfinity;
        exit = float.PositiveInfinity;
        for (var axis = 0; axis < 3; axis++)
        {
            var o = origin[axis];
            var d = direction[axis];
            if (MathF.Abs(d) < 1e-9f)
            {
                if (o < min[axis] || o > max[axis]) return false;
                continue;
            }
            var t0 = (min[axis] - o) / d;
            var t1 = (max[axis] - o) / d;
            if (t0 > t1) (t0, t1) = (t1, t0);
            enter = MathF.Max(enter, t0);
            exit = MathF.Min(exit, t1);
        }
        return enter <= exit;
    }
}
