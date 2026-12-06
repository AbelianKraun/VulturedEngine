using System.Numerics;

namespace Vultured.Splines;

/// <summary>Settings for <see cref="SplineExtruder.Extrude"/>.</summary>
public sealed record ExtrudeOptions
{
    /// <summary>Meters between cross-sections; with <see cref="Adaptive"/> it is the most allowed.</summary>
    public float Spacing { get; init; } = 1f;

    /// <summary>Add cross-sections where the curve bends, so straights stay cheap and curves stay round.</summary>
    public bool Adaptive { get; init; }

    /// <summary>Adaptive only: the largest turn of direction allowed between two neighbouring sections.</summary>
    public float MaxAngleDegrees { get; init; } = 4f;

    /// <summary>Adaptive only: the closest two sections may get.</summary>
    public float MinSpacing { get; init; } = 0.1f;

    /// <summary>Meters of road for one repeat of the texture along V. V is the distance along the curve over this.</summary>
    public float MetersPerV { get; init; } = 1f;

    public float StartDistance { get; init; }

    /// <summary>Where to stop, in meters from the start of the curve; null means the end.</summary>
    public float? EndDistance { get; init; }

    /// <summary>Close the open ends with a flat cap. Ignored on a closed spline traversed in full.</summary>
    public bool CapStart { get; init; }
    public bool CapEnd { get; init; }

    /// <summary>Multiply the profile by each point's <see cref="SplinePoint.Scale"/>.</summary>
    public bool UseScale { get; init; } = true;
}

/// <summary>
/// Sweeps a 2D <see cref="ExtrusionProfile"/> along a <see cref="Spline"/> to make a mesh: roads, rails, pipes, ribbons.
/// Cross-sections are placed on rotation-minimising frames, so the mesh does not twist except where the spline's roll says so.
/// </summary>
public static class SplineExtruder
{
    /// <summary>
    /// Builds the mesh. Front faces are counter-clockwise as seen from outside, normals come from the profile, V grows along
    /// the direction of travel and is continuous (distance over <see cref="ExtrudeOptions.MetersPerV"/>), and tangents point
    /// along U with Vultured's handedness. A closed spline repeats its first section at the end so V does not wrap.
    /// </summary>
    public static MeshData Extrude(Spline spline, ExtrusionProfile profile, ExtrudeOptions? options = null)
    {
        options ??= new ExtrudeOptions();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.Spacing, 0f);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.MetersPerV, 0f);
        var mesh = new MeshData();
        var length = spline.Length;
        var start = Math.Clamp(options.StartDistance, 0, length);
        var end = Math.Clamp(options.EndDistance ?? length, start, length);
        if (spline.SegmentCount == 0 || end - start <= 1e-6f) return mesh;

        var distances = options.Adaptive ? AdaptiveDistances(spline, start, end, options) : FixedDistances(start, end, options.Spacing);
        var points = profile.Points;
        var width = points.Count;

        foreach (var distance in distances)
        {
            var frame = spline.GetFrameAtDistance(distance);
            var scale = options.UseScale ? frame.Scale : 1f;
            var v = distance / options.MetersPerV;
            foreach (var point in points)
            {
                var position = frame.Position + (frame.Right * point.Position.X + frame.Up * point.Position.Y) * scale;
                var normal = frame.Right * point.Normal.X + frame.Up * point.Normal.Y;
                // Along U the surface runs one quarter turn clockwise from its normal.
                var tangent = frame.Right * point.Normal.Y - frame.Up * point.Normal.X;
                var handedness = Vector3.Dot(Vector3.Cross(normal, tangent), -frame.Tangent) < 0 ? -1f : 1f;
                mesh.Vertices.Add(new Vertex(position, normal, new Vector2(point.U, v), new Vector4(tangent, handedness)));
            }
        }

        for (var ring = 0; ring + 1 < distances.Count; ring++)
        for (var edge = 0; edge + 1 < width; edge++)
        {
            if (points[edge].Position == points[edge + 1].Position) continue; // The two sides of a hard corner.
            var leftNear = (uint)(ring * width + edge);
            var rightNear = leftNear + 1;
            var leftFar = leftNear + (uint)width;
            var rightFar = leftFar + 1;
            mesh.Indices.AddRange([leftNear, rightNear, leftFar, rightNear, rightFar, leftFar]);
        }

        var wholeLoop = spline.Closed && start <= 0 && end >= length;
        if (options.CapStart && !wholeLoop) AddCap(mesh, spline, profile, start, options, atStart: true);
        if (options.CapEnd && !wholeLoop) AddCap(mesh, spline, profile, end, options, atStart: false);
        return mesh;
    }

    private static List<float> FixedDistances(float start, float end, float spacing)
    {
        var steps = Math.Max(1, (int)MathF.Ceiling((end - start) / spacing - 1e-4f));
        var list = new List<float>(steps + 1);
        for (var i = 0; i <= steps; i++) list.Add(start + (end - start) * i / steps);
        return list;
    }

    private static List<float> AdaptiveDistances(Spline spline, float start, float end, ExtrudeOptions options)
    {
        var minDot = MathF.Cos(float.DegreesToRadians(options.MaxAngleDegrees));
        var list = new List<float> { start };
        Split(start, end);
        return list;

        void Split(float a, float b)
        {
            var span = b - a;
            var needsSplit = span > options.Spacing;
            if (!needsSplit && span > options.MinSpacing)
            {
                var ta = spline.GetTangentAtDistance(a);
                var tb = spline.GetTangentAtDistance(b);
                var tm = spline.GetTangentAtDistance((a + b) / 2);
                needsSplit = Vector3.Dot(ta, tb) < minDot || Vector3.Dot(ta, tm) < minDot || Vector3.Dot(tm, tb) < minDot;
            }
            if (!needsSplit) { list.Add(b); return; }
            var middle = (a + b) / 2;
            Split(a, middle);
            Split(middle, b);
        }
    }

    private static void AddCap(MeshData mesh, Spline spline, ExtrusionProfile profile, float distance, ExtrudeOptions options, bool atStart)
    {
        var polygon = new List<Vector2>();
        foreach (var point in profile.Points)
            if (polygon.Count == 0 || polygon[^1] != point.Position) polygon.Add(point.Position);
        if (polygon.Count > 1 && polygon[0] == polygon[^1]) polygon.RemoveAt(polygon.Count - 1);
        if (polygon.Count < 3) return;

        var frame = spline.GetFrameAtDistance(distance);
        var scale = options.UseScale ? frame.Scale : 1f;
        var facing = atStart ? -frame.Tangent : frame.Tangent;
        var min = polygon.Aggregate(Vector2.Min);
        var size = Vector2.Max(polygon.Aggregate(Vector2.Max) - min, new Vector2(1e-6f));
        var first = (uint)mesh.Vertices.Count;
        foreach (var p in polygon)
        {
            var position = frame.Position + (frame.Right * p.X + frame.Up * p.Y) * scale;
            mesh.Vertices.Add(new Vertex(position, facing, (p - min) / size, new Vector4(frame.Right, atStart ? 1 : -1)));
        }

        // Triangles come out counter-clockwise in (right, up); the start cap is seen from behind the curve, which keeps that
        // order, while the end cap is seen from ahead of it, where the section is mirrored.
        var triangles = Triangulate(polygon);
        for (var i = 0; i < triangles.Count; i += 3)
        {
            if (atStart) mesh.Indices.AddRange([first + triangles[i], first + triangles[i + 1], first + triangles[i + 2]]);
            else mesh.Indices.AddRange([first + triangles[i], first + triangles[i + 2], first + triangles[i + 1]]);
        }
    }

    /// <summary>Ear clipping. Returns counter-clockwise triangle corner indices whatever the polygon's own winding.</summary>
    internal static List<uint> Triangulate(IReadOnlyList<Vector2> polygon)
    {
        var order = Enumerable.Range(0, polygon.Count).ToList();
        var area = 0f;
        for (var i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Count];
            area += a.X * b.Y - b.X * a.Y;
        }
        if (area < 0) order.Reverse();

        var result = new List<uint>();
        while (order.Count > 3)
        {
            var ear = -1;
            for (var i = 0; i < order.Count && ear < 0; i++)
            {
                var a = polygon[order[(i + order.Count - 1) % order.Count]];
                var b = polygon[order[i]];
                var c = polygon[order[(i + 1) % order.Count]];
                if (Cross(b - a, c - b) < 0) continue;
                var blocked = false;
                foreach (var other in order)
                {
                    var p = polygon[other];
                    if (p == a || p == b || p == c) continue;
                    if (Cross(b - a, p - a) > 1e-9f && Cross(c - b, p - b) > 1e-9f && Cross(a - c, p - c) > 1e-9f) { blocked = true; break; }
                }
                if (!blocked) ear = i;
            }
            if (ear < 0) ear = 0; // A polygon that is not simple: clip anyway so the loop ends.
            result.AddRange([(uint)order[(ear + order.Count - 1) % order.Count], (uint)order[ear], (uint)order[(ear + 1) % order.Count]]);
            order.RemoveAt(ear);
        }
        result.AddRange([(uint)order[0], (uint)order[1], (uint)order[2]]);
        return result;
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
}
