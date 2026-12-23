using System.Numerics;

namespace Vultured.Physics2D;

/// <summary>The shortest way between two hulls, and how far one can move before it touches the other.</summary>
internal static class Distance2D
{
    private struct Vertex
    {
        public Vector2 A, B, W;
        public int IndexA, IndexB;
        public float Weight;
    }

    /// <summary>
    /// The distance between two hulls without their radii, by the Gilbert-Johnson-Keerthi algorithm: 0 when they overlap.
    /// The points and the unit normal, from A to B, are in A's space.
    /// </summary>
    /// <param name="b">B's pose in A's space.</param>
    public static float Closest(Hull2D hullA, Hull2D hullB, in Pose2 b, out Vector2 pointA, out Vector2 pointB, out Vector2 normal)
    {
        Span<Vertex> simplex = stackalloc Vertex[3];
        simplex[0] = Make(hullA, hullB, b, 0, 0);
        simplex[0].Weight = 1;
        var count = 1;
        normal = Vector2.Zero;
        for (var iteration = 0; iteration < 24; iteration++)
        {
            if (count == 2) count = Solve2(simplex);
            else if (count == 3) count = Solve3(simplex);
            if (count == 3) break;

            Vector2 toward;
            if (count == 1) toward = -simplex[0].W;
            else
            {
                var edge = simplex[1].W - simplex[0].W;
                toward = Math2D.Cross(edge, -simplex[0].W) > 0 ? Math2D.Left(edge) : Math2D.Right(edge);
            }
            var length = toward.Length();
            if (length < 1e-9f) break;
            // From A to B, so against the way the simplex has to grow to reach the origin.
            normal = -toward / length;
            var next = Make(hullA, hullB, b, hullA.Support(normal), hullB.Support(b.Q.Unapply(-normal)));
            // A tie or rounding brings nothing nearer, and three points in a row would pass for an overlap.
            if (Math2D.Dot(simplex[0].W - next.W, normal) <= 2e-7f * (1 + MathF.Abs(next.A.X) + MathF.Abs(next.A.Y))) break;
            var known = false;
            for (var index = 0; index < count; index++) known |= simplex[index].IndexA == next.IndexA && simplex[index].IndexB == next.IndexB;
            if (known) break;
            simplex[count++] = next;
        }
        (pointA, pointB) = (Vector2.Zero, Vector2.Zero);
        for (var index = 0; index < count; index++)
        {
            pointA += simplex[index].A * simplex[index].Weight;
            pointB += simplex[index].B * simplex[index].Weight;
        }
        return count == 3 ? 0 : Vector2.Distance(pointA, pointB);
    }

    private static Vertex Make(Hull2D a, Hull2D b, in Pose2 pose, int indexA, int indexB)
    {
        var (pointA, pointB) = (a.Points[indexA], pose.Apply(b.Points[indexB]));
        return new() { A = pointA, B = pointB, W = pointB - pointA, IndexA = indexA, IndexB = indexB };
    }

    private static int Solve2(Span<Vertex> s)
    {
        var edge = s[1].W - s[0].W;
        var second = -Math2D.Dot(s[0].W, edge);
        if (second <= 0) return Keep(s, 0);
        var first = Math2D.Dot(s[1].W, edge);
        if (first <= 0) return Keep(s, 1);
        (s[0].Weight, s[1].Weight) = (first / (first + second), second / (first + second));
        return 2;
    }

    private static int Solve3(Span<Vertex> s)
    {
        var (w1, w2, w3) = (s[0].W, s[1].W, s[2].W);
        var (e12, e13, e23) = (w2 - w1, w3 - w1, w3 - w2);
        var (d12a, d12b) = (Math2D.Dot(w2, e12), -Math2D.Dot(w1, e12));
        var (d13a, d13b) = (Math2D.Dot(w3, e13), -Math2D.Dot(w1, e13));
        var (d23a, d23b) = (Math2D.Dot(w3, e23), -Math2D.Dot(w2, e23));
        var area = Math2D.Cross(e12, e13);
        var (a1, a2, a3) = (area * Math2D.Cross(w2, w3), area * Math2D.Cross(w3, w1), area * Math2D.Cross(w1, w2));
        if (d12b <= 0 && d13b <= 0) return Keep(s, 0);
        if (d12a > 0 && d12b > 0 && a3 <= 0) return Edge(s, 0, 1, d12a, d12b);
        if (d13a > 0 && d13b > 0 && a2 <= 0) return Edge(s, 0, 2, d13a, d13b);
        if (d12a <= 0 && d23b <= 0) return Keep(s, 1);
        if (d13a <= 0 && d23a <= 0) return Keep(s, 2);
        if (d23a > 0 && d23b > 0 && a1 <= 0) return Edge(s, 1, 2, d23a, d23b);
        var sum = a1 + a2 + a3;
        if (!(sum > 0)) return Edge(s, 0, 1, 1, 1);
        (s[0].Weight, s[1].Weight, s[2].Weight) = (a1 / sum, a2 / sum, a3 / sum);
        return 3;
    }

    private static int Keep(Span<Vertex> s, int index)
    {
        s[0] = s[index];
        s[0].Weight = 1;
        return 1;
    }

    private static int Edge(Span<Vertex> s, int first, int second, float a, float b)
    {
        (s[0], s[1]) = (s[first], s[second]);
        (s[0].Weight, s[1].Weight) = (a / (a + b), b / (a + b));
        return 2;
    }

    /// <summary>
    /// Moves B by <paramref name="delta"/> until the surfaces are <paramref name="target"/> apart, by conservative
    /// advancement along the line between the closest points. Everything is in A's space; the normal points from A to B.
    /// </summary>
    /// <param name="spin">Angle B turns by meanwhile, about its origin plus <paramref name="pivot"/>.</param>
    public static bool Cast(Hull2D hullA, Hull2D hullB, in Pose2 b, Vector2 delta, float target,
        out float fraction, out Vector2 normal, out Vector2 point, float spin = 0, Vector2 pivot = default)
    {
        fraction = 0;
        var reach = 0f;
        if (spin != 0)
        {
            foreach (var corner in hullB.Points) reach = MathF.Max(reach, Vector2.Distance(corner, pivot));
            reach *= MathF.Abs(spin);
        }
        var radii = hullA.Radius + hullB.Radius;
        for (var iteration = 0; ; iteration++)
        {
            var pose = spin == 0 ? b.Moved(delta * fraction) : Turned(b, delta, spin, pivot, fraction);
            var distance = Closest(hullA, hullB, pose, out point, out _, out normal) - radii;
            point += normal * hullA.Radius;
            var gap = distance - target;
            var approach = reach - Math2D.Dot(delta, normal);
            // Moving along or away from the surface never closes the gap.
            if (approach <= 1e-6f * delta.Length()) return false;
            if (gap <= 0.1f * Math2D.Slop) return true;
            if (iteration == 24) return true;
            fraction += gap / approach;
            if (fraction >= 1) return false;
        }
    }

    internal static Pose2 Turned(in Pose2 pose, Vector2 delta, float spin, Vector2 pivot, float fraction)
    {
        var turned = pose.Q.Then(Rot2.From(spin * fraction));
        var center = pose.Apply(pivot) + delta * fraction;
        return new(center - turned.Apply(pivot), turned);
    }
}
