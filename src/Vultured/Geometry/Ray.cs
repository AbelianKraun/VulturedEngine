using System.Numerics;

namespace Vultured;

/// <summary>
/// A half-line. Every intersection returns the parameter <c>t</c> with <c>point = Origin + Direction * t</c>, so
/// <c>t</c> is a distance in world units when <see cref="Direction"/> has unit length. The tests accept any non-zero
/// direction, which lets a ray move into a mesh's local space without being renormalised.
/// </summary>
public readonly record struct Ray(Vector3 Origin, Vector3 Direction)
{
    /// <summary>A ray whose direction is normalised.</summary>
    public static Ray Create(Vector3 origin, Vector3 direction) => new(origin, Vector3.Normalize(direction));

    public Vector3 GetPoint(float t) => Origin + Direction * t;

    /// <summary>The ray in another space, for example world to a node's local space. The direction is not renormalised, so <c>t</c> keeps its value.</summary>
    public Ray Transform(in Matrix4x4 matrix) =>
        new(Vector3.Transform(Origin, matrix), Vector3.TransformNormal(Direction, matrix));

    /// <summary>
    /// Hit with an infinite plane. False when the ray is parallel to it or points away.
    /// A ray starting on the plane hits at zero.
    /// </summary>
    public bool Intersects(in Plane plane, out float t)
    {
        var denominator = Vector3.Dot(plane.Normal, Direction);
        var distance = Plane.DotCoordinate(plane, Origin);
        if (MathF.Abs(denominator) < 1e-12f)
        {
            t = 0;
            return false;
        }
        t = -distance / denominator;
        if (t < 0)
        {
            t = 0;
            return false;
        }
        return true;
    }

    /// <summary>First entry into the sphere, or zero when the origin is already inside.</summary>
    public bool Intersects(in BoundingSphere sphere, out float t)
    {
        t = 0;
        var toCenter = sphere.Center - Origin;
        var a = Direction.LengthSquared();
        if (a < 1e-20f) return false;
        var radiusSquared = sphere.Radius * sphere.Radius;
        if (toCenter.LengthSquared() <= radiusSquared) return true;

        var along = Vector3.Dot(toCenter, Direction);
        if (along < 0) return false;
        var discriminant = along * along - a * (toCenter.LengthSquared() - radiusSquared);
        if (discriminant < 0) return false;
        t = (along - MathF.Sqrt(discriminant)) / a;
        return true;
    }

    /// <summary>
    /// Slab test (Kay and Kajiya, 1986): the ray is clipped by the three pairs of planes and hits when the
    /// remaining interval is not empty. <paramref name="t"/> is the entry, or zero when the origin is inside.
    /// </summary>
    public bool Intersects(in Aabb box, out float t) => Intersects(box, out t, out _);

    /// <param name="exit">Where the ray leaves the box.</param>
    public bool Intersects(in Aabb box, out float t, out float exit)
    {
        t = 0;
        exit = 0;
        if (box.IsEmpty) return false;
        var enter = float.NegativeInfinity;
        var leave = float.PositiveInfinity;
        for (var axis = 0; axis < 3; axis++)
        {
            var o = Origin[axis];
            var d = Direction[axis];
            if (MathF.Abs(d) < 1e-12f)
            {
                if (o < box.Min[axis] || o > box.Max[axis]) return false;
                continue;
            }
            var t0 = (box.Min[axis] - o) / d;
            var t1 = (box.Max[axis] - o) / d;
            if (t0 > t1) (t0, t1) = (t1, t0);
            enter = MathF.Max(enter, t0);
            leave = MathF.Min(leave, t1);
            if (enter > leave) return false;
        }
        if (leave < 0) return false;
        t = MathF.Max(enter, 0);
        exit = leave;
        return true;
    }

    /// <summary>
    /// Möller-Trumbore ray/triangle test (Möller and Trumbore, "Fast, Minimum Storage Ray-Triangle Intersection", 1997).
    /// Triangles wind counter-clockwise when seen from their front. <paramref name="u"/> and <paramref name="v"/> are the
    /// weights of <paramref name="b"/> and <paramref name="c"/>, so the weight of <paramref name="a"/> is <c>1 - u - v</c>.
    /// </summary>
    /// <param name="cullBackFaces">Miss triangles whose back the ray sees.</param>
    public bool Intersects(Vector3 a, Vector3 b, Vector3 c, bool cullBackFaces, out float t, out float u, out float v)
    {
        t = u = v = 0;
        var e1 = b - a;
        var e2 = c - a;
        var p = Vector3.Cross(Direction, e2);
        var determinant = Vector3.Dot(e1, p);
        // A front face has a positive determinant: it is minus the cosine between the ray and the face normal.
        if (cullBackFaces ? determinant < 1e-12f : MathF.Abs(determinant) < 1e-12f) return false;
        var inverse = 1f / determinant;
        var s = Origin - a;
        u = Vector3.Dot(s, p) * inverse;
        if (u < 0 || u > 1) return false;
        var q = Vector3.Cross(s, e1);
        v = Vector3.Dot(Direction, q) * inverse;
        if (v < 0 || u + v > 1) return false;
        t = Vector3.Dot(e2, q) * inverse;
        return t >= 0;
    }

    /// <summary>The point of the ray (not the line) closest to <paramref name="point"/>.</summary>
    public Vector3 ClosestPoint(Vector3 point)
    {
        var lengthSquared = Direction.LengthSquared();
        var t = lengthSquared < 1e-20f ? 0 : MathF.Max(0, Vector3.Dot(point - Origin, Direction) / lengthSquared);
        return GetPoint(t);
    }

    public float Distance(Vector3 point) => Vector3.Distance(point, ClosestPoint(point));
}
