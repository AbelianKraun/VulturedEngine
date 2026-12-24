using System.Numerics;

namespace Vultured;

/// <summary>
/// Square grid of terrain heights in world units, with no GPU state. Sample (x, z) sits at world
/// position <see cref="Origin"/> + (x, z) * <see cref="CellSize"/>. Heights are stored row by row,
/// index = z * <see cref="Samples"/> + x, which is also the layout a physics heightfield expects.
/// <see cref="Apply"/> and <see cref="WriteHeights"/> change them, and <see cref="Holes"/> says where there is no ground.
/// </summary>
public sealed partial class Heightfield
{
    private readonly float[] _heights;

    /// <summary>Samples along each side. A grid of N samples has N - 1 cells per side.</summary>
    public int Samples { get; }

    /// <summary>World size of one cell.</summary>
    public float CellSize { get; }

    /// <summary>World X and Z of sample (0, 0), the minimum corner.</summary>
    public Vector2 Origin { get; }

    public float MinHeight { get; private set; }
    public float MaxHeight { get; private set; }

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
        Holes = new TerrainHoles(samples - 1, cellSize, origin);
    }

    /// <summary>
    /// The cells without ground. Cut and fill them at any time: the drawn terrain, its shadows, the physics bodies made from
    /// this field, its grass and plants follow.
    /// </summary>
    public TerrainHoles Holes { get; }

    /// <summary>Whether a world position lies on the field and not in a hole.</summary>
    public bool HasGround(float x, float z) => x >= Origin.X && x <= Origin.X + WorldSize && z >= Origin.Y && z <= Origin.Y + WorldSize
        && !Holes.Contains(x, z);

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

    /// <summary>
    /// Height at a world position, bilinearly interpolated. Positions outside clamp to the nearest edge. Over a hole it is
    /// the height the ground would have; see <see cref="HasGround"/>.
    /// </summary>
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

    /// <summary>The surface straight below <paramref name="origin"/> and at most <paramref name="distance"/> away; false outside the field and over a hole.</summary>
    internal bool FindBelow(Vector3 origin, float distance, out Vector3 point, out Vector3 normal)
    {
        (point, normal) = (default, default);
        if (!HasGround(origin.X, origin.Z)) return false;
        var height = GetHeight(origin.X, origin.Z);
        if (height > origin.Y || height < origin.Y - distance) return false;
        (point, normal) = (origin with { Y = height }, GetNormal(origin.X, origin.Z));
        return true;
    }

    /// <summary>The point of the ground nearest to <paramref name="point"/> and at most <paramref name="reach"/> away, or null.</summary>
    internal Vector3? ClosestPoint(Vector3 point, float reach)
    {
        int Cell(float world, float origin) => (int)Math.Clamp(MathF.Floor((world - origin) / CellSize), -1, Samples - 1);
        Vector3? best = null;
        var nearest = reach * reach;
        for (var z = Math.Max(0, Cell(point.Z - reach, Origin.Y)); z <= Math.Min(Samples - 2, Cell(point.Z + reach, Origin.Y)); z++)
        for (var x = Math.Max(0, Cell(point.X - reach, Origin.X)); x <= Math.Min(Samples - 2, Cell(point.X + reach, Origin.X)); x++)
        {
            if (Holes[x, z]) continue;
            var (b, c) = (Corner(x, z + 1), Corner(x + 1, z));
            Try(Geometry.ClosestPointOnTriangle(point, Corner(x, z), b, c));
            Try(Geometry.ClosestPointOnTriangle(point, c, b, Corner(x + 1, z + 1)));
        }
        return best;

        Vector3 Corner(int x, int z) => new(Origin.X + x * CellSize, this[x, z], Origin.Y + z * CellSize);

        void Try(Vector3 candidate)
        {
            if (Vector3.DistanceSquared(candidate, point) is var squared && squared <= nearest) (best, nearest) = (candidate, squared);
        }
    }

    /// <summary>Slope angle in radians at a world position: 0 on flat ground, towards pi/2 on cliffs.</summary>
    public float GetSlope(float x, float z) => MathF.Acos(Math.Clamp(GetNormal(x, z).Y, -1f, 1f));

    /// <summary>
    /// Finds where a ray first meets the surface: marches in steps of half a cell, then bisects the step that crossed it.
    /// The ray passes through holes and, once under the ground, goes on until it comes down on the surface from above again.
    /// In a field without holes a ray that starts below the surface hits at distance zero.
    /// </summary>
    /// <param name="direction">Need not be normalised; <paramref name="distance"/> is along the normalised direction.</param>
    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out float distance) =>
        Raycast(origin, direction, maxDistance, out distance, throughHoles: true);

    /// <param name="throughHoles">False meets the ground a hole would have, which is how a brush aims at a hole to fill it.</param>
    internal bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out float distance, bool throughHoles)
    {
        distance = 0;
        if (direction.LengthSquared() < 1e-12f) return false;
        direction = Vector3.Normalize(direction);
        var open = throughHoles && Holes.Count > 0;

        var local = origin - new Vector3(Origin.X, 0, Origin.Y);
        if (!open && local.X >= 0 && local.X <= WorldSize && local.Z >= 0 && local.Z <= WorldSize
            && origin.Y <= GetHeight(origin.X, origin.Z))
            return true; // Starts underground.

        // The margin gives flat ground a box with a volume, which the steps below can cross.
        var margin = CellSize * 0.01f;
        var min = new Vector3(Origin.X, MinHeight - margin, Origin.Y);
        var max = new Vector3(Origin.X + WorldSize, MaxHeight + margin, Origin.Y + WorldSize);
        if (!IntersectBox(origin, direction, min, max, out var enter, out var exit)) return false;
        var start = MathF.Max(enter, 0f);
        var end = MathF.Min(exit, maxDistance);
        if (start > end) return false;

        float Above(float t)
        {
            var p = origin + direction * t;
            return p.Y - GetHeight(p.X, p.Z);
        }

        bool Solid(float t)
        {
            var p = origin + direction * t;
            return !open || !Holes.Contains(p.X, p.Z);
        }

        // With holes a ray can start under the ground or come up from under all of it. Entering the field's side still hits.
        var below = Above(start) <= 0;
        if (below && (!open || enter > 0 && origin.Y >= min.Y && Solid(start)))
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
            var under = Above(current) <= 0;
            if (under && !below)
            {
                var low = previous;
                var high = current;
                for (var i = 0; i < 24; i++)
                {
                    var mid = (low + high) * 0.5f;
                    if (Above(mid) <= 0) high = mid; else low = mid;
                }
                if (Solid(high))
                {
                    distance = high;
                    return true;
                }
            }
            if (current >= end) return false;
            below = under;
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
