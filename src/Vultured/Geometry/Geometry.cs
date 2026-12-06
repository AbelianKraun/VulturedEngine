using System.Numerics;

namespace Vultured;

/// <summary>Distance and closest-point helpers for points, segments and triangles. Algorithms follow Ericson, "Real-Time Collision Detection", chapter 5.</summary>
public static class Geometry
{
    public static Vector3 ClosestPointOnSegment(Vector3 point, Vector3 a, Vector3 b)
    {
        var ab = b - a;
        var lengthSquared = ab.LengthSquared();
        if (lengthSquared < 1e-20f) return a;
        return a + ab * Math.Clamp(Vector3.Dot(point - a, ab) / lengthSquared, 0f, 1f);
    }

    public static float DistanceToSegment(Vector3 point, Vector3 a, Vector3 b) =>
        Vector3.Distance(point, ClosestPointOnSegment(point, a, b));

    /// <summary>The point of the infinite line through <paramref name="a"/> and <paramref name="b"/> closest to <paramref name="point"/>.</summary>
    public static Vector3 ClosestPointOnLine(Vector3 point, Vector3 a, Vector3 b)
    {
        var ab = b - a;
        var lengthSquared = ab.LengthSquared();
        return lengthSquared < 1e-20f ? a : a + ab * (Vector3.Dot(point - a, ab) / lengthSquared);
    }

    /// <summary>Closest point of the (solid) triangle to <paramref name="point"/>, by Voronoi region.</summary>
    public static Vector3 ClosestPointOnTriangle(Vector3 point, Vector3 a, Vector3 b, Vector3 c)
    {
        var ab = b - a;
        var ac = c - a;
        var ap = point - a;
        var d1 = Vector3.Dot(ab, ap);
        var d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;

        var bp = point - b;
        var d3 = Vector3.Dot(ab, bp);
        var d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;

        var vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));

        var cp = point - c;
        var d5 = Vector3.Dot(ab, cp);
        var d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;

        var vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));

        var va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0)
            return b + (c - b) * ((d4 - d3) / (d4 - d3 + d5 - d6));

        var denominator = 1f / (va + vb + vc);
        return a + ab * (vb * denominator) + ac * (vc * denominator);
    }

    public static float DistanceToTriangle(Vector3 point, Vector3 a, Vector3 b, Vector3 c) =>
        Vector3.Distance(point, ClosestPointOnTriangle(point, a, b, c));

    /// <summary>
    /// Closest points between segment p1-q1 and segment p2-q2. <paramref name="s"/> and <paramref name="t"/> are the
    /// parameters (0 to 1) of the points along each segment. Degenerate (zero-length) segments count as points.
    /// </summary>
    public static float ClosestPointsOnSegments(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2,
        out Vector3 closest1, out Vector3 closest2, out float s, out float t)
    {
        const float epsilon = 1e-12f;
        var d1 = q1 - p1;
        var d2 = q2 - p2;
        var r = p1 - p2;
        var a = d1.LengthSquared();
        var e = d2.LengthSquared();
        var f = Vector3.Dot(d2, r);

        if (a <= epsilon && e <= epsilon)
        {
            s = t = 0;
        }
        else if (a <= epsilon)
        {
            s = 0;
            t = Math.Clamp(f / e, 0f, 1f);
        }
        else
        {
            var c = Vector3.Dot(d1, r);
            if (e <= epsilon)
            {
                t = 0;
                s = Math.Clamp(-c / a, 0f, 1f);
            }
            else
            {
                var b = Vector3.Dot(d1, d2);
                var denominator = a * e - b * b; // Zero when the segments are parallel.
                s = denominator > epsilon ? Math.Clamp((b * f - c * e) / denominator, 0f, 1f) : 0f;
                t = (b * s + f) / e;
                if (t < 0)
                {
                    t = 0;
                    s = Math.Clamp(-c / a, 0f, 1f);
                }
                else if (t > 1)
                {
                    t = 1;
                    s = Math.Clamp((b - c) / a, 0f, 1f);
                }
            }
        }
        closest1 = p1 + d1 * s;
        closest2 = p2 + d2 * t;
        return Vector3.Distance(closest1, closest2);
    }

    public static float DistanceBetweenSegments(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2) =>
        ClosestPointsOnSegments(p1, q1, p2, q2, out _, out _, out _, out _);

    /// <summary>Signed distance from <paramref name="point"/> to the plane; positive on the side the normal points to.</summary>
    public static float SignedDistance(in Plane plane, Vector3 point) => Plane.DotCoordinate(plane, point);

    public static Vector3 ClosestPointOnPlane(in Plane plane, Vector3 point) => point - plane.Normal * SignedDistance(plane, point);

    /// <summary>Distance from a point to the surface of a sphere; negative inside.</summary>
    public static float SignedDistance(in BoundingSphere sphere, Vector3 point) => Vector3.Distance(point, sphere.Center) - sphere.Radius;

    /// <summary>Weights of <paramref name="a"/>, <paramref name="b"/> and <paramref name="c"/> that rebuild <paramref name="point"/> projected onto the triangle's plane.</summary>
    public static Vector3 Barycentric(Vector3 point, Vector3 a, Vector3 b, Vector3 c)
    {
        var v0 = b - a;
        var v1 = c - a;
        var v2 = point - a;
        var d00 = Vector3.Dot(v0, v0);
        var d01 = Vector3.Dot(v0, v1);
        var d11 = Vector3.Dot(v1, v1);
        var d20 = Vector3.Dot(v2, v0);
        var d21 = Vector3.Dot(v2, v1);
        var denominator = d00 * d11 - d01 * d01;
        if (MathF.Abs(denominator) < 1e-20f) return new Vector3(1, 0, 0);
        var v = (d11 * d20 - d01 * d21) / denominator;
        var w = (d00 * d21 - d01 * d20) / denominator;
        return new Vector3(1 - v - w, v, w);
    }
}
