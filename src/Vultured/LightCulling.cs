using System.Numerics;

namespace Vultured;

/// <summary>A light's volume of influence in view space (camera at the origin, looking down -Z).</summary>
internal readonly record struct ViewSphere(Vector3 Center, float Radius);

/// <summary>Where one cluster's light indices start in the shared index list. Matches <c>uvec2</c> in the shader.</summary>
internal readonly record struct ClusterRange(uint Offset, uint Count);

/// <summary>Camera parameters the cluster grid is built from.</summary>
internal readonly record struct ClusterView(float TanHalfFovY, float Aspect, float Near, float Far, float OrthographicSize = 0)
{
    public static ClusterView For(Camera camera, float aspect) => new(MathF.Tan(camera.FieldOfView * 0.5f), aspect, camera.Near, camera.Far,
        camera.Projection == ProjectionMode.Orthographic ? camera.OrthographicSize : 0);
}

/// <summary>Cone maths shared by the CPU packing code and mirrored in mesh.frag.</summary>
internal static class SpotCone
{
    private const float MaxAngle = MathF.PI / 2 - 1e-3f;

    /// <summary>Clamps the angles so the cone is non-degenerate and the inner one never exceeds the outer one.</summary>
    public static (float Inner, float Outer) ClampAngles(float inner, float outer)
    {
        outer = Math.Clamp(outer, 1e-3f, MaxAngle);
        return (Math.Clamp(inner, 0f, outer), outer);
    }

    /// <summary>
    /// Factors for <c>saturate(cos * scale + offset)</c>, which is 1 inside the inner cone and 0 outside the outer one.
    /// </summary>
    public static (float Scale, float Offset) ScaleOffset(float innerAngle, float outerAngle)
    {
        (innerAngle, outerAngle) = ClampAngles(innerAngle, outerAngle);
        var cosOuter = MathF.Cos(outerAngle);
        var scale = 1f / MathF.Max(MathF.Cos(innerAngle) - cosOuter, 1e-4f);
        return (scale, -cosOuter * scale);
    }

    /// <summary>Smooth angular falloff for the cosine of the angle between the spot axis and the direction to the surface.</summary>
    public static float Attenuation(float cosAngle, float scale, float offset)
    {
        var t = Math.Clamp(cosAngle * scale + offset, 0f, 1f);
        return t * t;
    }

    /// <summary>
    /// The cookie image's axes for a spot pointing along <paramref name="direction"/>, each divided by tan(outer angle):
    /// for a direction w from the light, <c>dot(w, right) / dot(w, direction)</c> is -1..1 across the cone's square.
    /// The image's right is <c>cross(direction, up)</c> with world up, so it reads upright unless the spot points straight up or down.
    /// </summary>
    public static (Vector3 Right, Vector3 Up) CookieAxes(Vector3 direction, float outerAngle)
    {
        var reference = MathF.Abs(direction.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
        var right = Vector3.Normalize(Vector3.Cross(direction, reference));
        var up = Vector3.Cross(right, direction);
        var invTan = 1f / MathF.Tan(ClampAngles(0, outerAngle).Outer);
        return (right * invTan, up * invTan);
    }

    /// <summary>A sphere that contains every point the spot light reaches, tighter than the range sphere for narrow cones.</summary>
    public static ViewSphere BoundingSphere(Vector3 position, Vector3 direction, float range, float outerAngle)
    {
        var (_, outer) = ClampAngles(0, outerAngle);
        var axis = Vector3.Normalize(direction);
        var cos = MathF.Cos(outer);
        if (outer >= MathF.PI / 4)
            return new ViewSphere(position + axis * (range * cos), range * MathF.Sin(outer));
        var radius = range / (2 * cos);
        return new ViewSphere(position + axis * radius, radius);
    }
}

/// <summary>Bounds of rectangular area lights.</summary>
internal static class RectBounds
{
    /// <summary>
    /// A sphere around everything within <paramref name="range"/> of the rectangle: its centre, grown by the rectangle's
    /// half-diagonal.
    /// </summary>
    public static ViewSphere BoundingSphere(Vector3 position, Vector3 right, Vector3 up, float range) =>
        new(position, range + MathF.Max((right + up).Length(), (right - up).Length()));
}

/// <summary>
/// The cluster grid: the view frustum cut into <see cref="TilesX"/> x <see cref="TilesY"/> screen tiles and
/// <see cref="Slices"/> depth slices spaced exponentially, so slices stay roughly cubic.
/// </summary>
internal static class LightClusters
{
    public const int TilesX = 16;
    public const int TilesY = 9;
    public const int Slices = 24;
    public const int Count = TilesX * TilesY * Slices;

    public static int Index(int x, int y, int z) => x + TilesX * (y + TilesY * z);

    /// <summary>View depth where a slice starts; <c>SliceStart(Slices)</c> is the far plane.</summary>
    public static float SliceStart(int slice, float near, float far) =>
        near * MathF.Pow(far / near, slice / (float)Slices);

    /// <summary>The slice a view depth falls in, clamped to the grid. The shader uses the same formula.</summary>
    public static int SliceOf(float depth, float near, float far)
    {
        var slice = MathF.Floor(MathF.Log(MathF.Max(depth, near) / near) * (Slices / MathF.Log(far / near)));
        return Math.Clamp((int)slice, 0, Slices - 1);
    }

    /// <summary>View-space box around a cluster. Tile row 0 is the top of the screen.</summary>
    public static (Vector3 Min, Vector3 Max) Bounds(int x, int y, int z, in ClusterView view)
    {
        var ndcLeft = -1f + 2f * x / TilesX;
        var ndcRight = -1f + 2f * (x + 1) / TilesX;
        var ndcTop = 1f - 2f * y / TilesY;
        var ndcBottom = 1f - 2f * (y + 1) / TilesY;
        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var depth in (ReadOnlySpan<float>)[SliceStart(z, view.Near, view.Far), SliceStart(z + 1, view.Near, view.Far)])
        {
            var halfHeight = view.OrthographicSize > 0 ? view.OrthographicSize : view.TanHalfFovY * depth;
            foreach (var ndcX in (ReadOnlySpan<float>)[ndcLeft, ndcRight])
            foreach (var ndcY in (ReadOnlySpan<float>)[ndcTop, ndcBottom])
            {
                var corner = new Vector3(ndcX * halfHeight * view.Aspect, ndcY * halfHeight, -depth);
                min = Vector3.Min(min, corner);
                max = Vector3.Max(max, corner);
            }
        }
        return (min, max);
    }

    public static bool Intersects(Vector3 min, Vector3 max, in ViewSphere sphere)
    {
        var closest = Vector3.Clamp(sphere.Center, min, max);
        return Vector3.DistanceSquared(closest, sphere.Center) <= sphere.Radius * sphere.Radius;
    }
}

/// <summary>Assigns lights to clusters: for each cluster, the indices of the lights whose volume touches it.</summary>
internal sealed class ClusterAssigner
{
    private readonly Vector3[] _min = new Vector3[LightClusters.Count];
    private readonly Vector3[] _max = new Vector3[LightClusters.Count];
    private readonly uint[] _cursor = new uint[LightClusters.Count];
    private readonly int[] _hits = new int[LightClusters.Count];
    private ClusterView _boundsFor;

    /// <summary>Indices that did not fit in the index list on the last <see cref="Assign"/>.</summary>
    public int Dropped { get; private set; }

    /// <summary>
    /// Fills <paramref name="ranges"/> (one per cluster) and the shared <paramref name="indices"/>; within a cluster
    /// the light indices ascend. Returns how many indices were written.
    /// </summary>
    public int Assign(in ClusterView view, ReadOnlySpan<ViewSphere> lights, Span<ClusterRange> ranges, Span<uint> indices)
    {
        if (view != _boundsFor) UpdateBounds(view);

        var counts = _cursor;
        Array.Clear(counts);
        for (var i = 0; i < lights.Length; i++)
        {
            var hits = Collect(in view, lights[i]);
            for (var h = 0; h < hits; h++) counts[_hits[h]]++;
        }

        var total = 0u;
        var dropped = 0;
        for (var c = 0; c < LightClusters.Count; c++)
        {
            var fits = (uint)Math.Clamp(indices.Length - (long)total, 0, counts[c]);
            dropped += (int)(counts[c] - fits);
            ranges[c] = new ClusterRange(total, fits);
            total += fits;
            counts[c] = 0; // Reused as the fill cursor.
        }
        Dropped = dropped;

        if (total == 0) return 0;
        for (var i = 0; i < lights.Length; i++)
        {
            var hits = Collect(in view, lights[i]);
            for (var h = 0; h < hits; h++)
            {
                var cluster = _hits[h];
                var range = ranges[cluster];
                if (counts[cluster] < range.Count) indices[(int)(range.Offset + counts[cluster]++)] = (uint)i;
            }
        }
        return (int)total;
    }

    private void UpdateBounds(in ClusterView view)
    {
        for (var z = 0; z < LightClusters.Slices; z++)
        for (var y = 0; y < LightClusters.TilesY; y++)
        for (var x = 0; x < LightClusters.TilesX; x++)
            (_min[LightClusters.Index(x, y, z)], _max[LightClusters.Index(x, y, z)]) = LightClusters.Bounds(x, y, z, in view);
        _boundsFor = view;
    }

    /// <summary>Writes the clusters the sphere intersects to <c>_hits</c> and returns how many.</summary>
    private int Collect(in ClusterView view, in ViewSphere sphere)
    {
        var depthNear = -sphere.Center.Z - sphere.Radius;
        var depthFar = -sphere.Center.Z + sphere.Radius;
        if (depthFar < view.Near || depthNear > view.Far) return 0;

        var z0 = LightClusters.SliceOf(depthNear, view.Near, view.Far);
        var z1 = LightClusters.SliceOf(depthFar, view.Near, view.Far);

        // Conservative screen rectangle: at the sphere's nearest depth an offset spans the most NDC, at its farthest the least.
        var nearestHeight = view.OrthographicSize > 0 ? view.OrthographicSize : MathF.Max(depthNear, view.Near) * view.TanHalfFovY;
        var farthestHeight = view.OrthographicSize > 0 ? view.OrthographicSize : depthFar * view.TanHalfFovY;
        var (x0, x1) = TileRange(sphere.Center.X, sphere.Radius, nearestHeight * view.Aspect,
            farthestHeight * view.Aspect, LightClusters.TilesX, flip: false);
        var (y0, y1) = TileRange(sphere.Center.Y, sphere.Radius, nearestHeight, farthestHeight, LightClusters.TilesY, flip: true);

        var hits = 0;
        for (var z = z0; z <= z1; z++)
        for (var y = y0; y <= y1; y++)
        for (var x = x0; x <= x1; x++)
        {
            var cluster = LightClusters.Index(x, y, z);
            if (LightClusters.Intersects(_min[cluster], _max[cluster], in sphere)) _hits[hits++] = cluster;
        }
        return hits;
    }

    private static (int First, int Last) TileRange(
        float center, float radius, float nearestExtent, float farthestExtent, int tiles, bool flip)
    {
        var low = center - radius;
        var high = center + radius;
        var ndcLow = low >= 0 ? low / farthestExtent : low / nearestExtent;
        var ndcHigh = high >= 0 ? high / nearestExtent : high / farthestExtent;
        if (flip) (ndcLow, ndcHigh) = (-ndcHigh, -ndcLow); // Tile rows count down from the top of the screen.
        var first = (int)MathF.Floor((Math.Clamp(ndcLow, -1f, 1f) * 0.5f + 0.5f) * tiles);
        var last = (int)MathF.Floor((Math.Clamp(ndcHigh, -1f, 1f) * 0.5f + 0.5f) * tiles);
        return (Math.Clamp(first, 0, tiles - 1), Math.Clamp(last, 0, tiles - 1));
    }
}
