using System.Numerics;

namespace Vultured;

public readonly record struct BoundingSphere(Vector3 Center, float Radius)
{
    /// <summary>Smallest sphere centred on the points' bounding box that contains them all.</summary>
    public static BoundingSphere FromPoints(ReadOnlySpan<Vertex> vertices)
    {
        if (vertices.IsEmpty) return default;
        Vector3 min = vertices[0].Position, max = min;
        foreach (ref readonly var vertex in vertices)
        {
            min = Vector3.Min(min, vertex.Position);
            max = Vector3.Max(max, vertex.Position);
        }
        var center = (min + max) / 2;
        var radiusSquared = 0f;
        foreach (ref readonly var vertex in vertices)
            radiusSquared = MathF.Max(radiusSquared, Vector3.DistanceSquared(center, vertex.Position));
        return new BoundingSphere(center, MathF.Sqrt(radiusSquared));
    }

    /// <summary>The sphere after an affine transform; the radius grows by the largest axis scale.</summary>
    public BoundingSphere Transform(in Matrix4x4 matrix)
    {
        var scaleSquared = MathF.Max(
            new Vector3(matrix.M11, matrix.M12, matrix.M13).LengthSquared(),
            MathF.Max(
                new Vector3(matrix.M21, matrix.M22, matrix.M23).LengthSquared(),
                new Vector3(matrix.M31, matrix.M32, matrix.M33).LengthSquared()));
        return new BoundingSphere(Vector3.Transform(Center, matrix), Radius * MathF.Sqrt(scaleSquared));
    }
}

/// <summary>The six planes bounding what a view-projection matrix can see, with normals pointing inward.</summary>
public readonly struct Frustum
{
    private readonly Plane _left, _right, _bottom, _top, _near, _far;

    /// <param name="viewProjection">Row-vector matrix mapping world space to clip space with depth in 0..1.</param>
    public Frustum(in Matrix4x4 viewProjection)
    {
        var m = viewProjection;
        var x = new Vector4(m.M11, m.M21, m.M31, m.M41);
        var y = new Vector4(m.M12, m.M22, m.M32, m.M42);
        var z = new Vector4(m.M13, m.M23, m.M33, m.M43);
        var w = new Vector4(m.M14, m.M24, m.M34, m.M44);

        // A point is inside when -w <= x <= w, -w <= y <= w and 0 <= z <= w.
        _left = Normalize(w + x);
        _right = Normalize(w - x);
        _bottom = Normalize(w + y);
        _top = Normalize(w - y);
        _near = Normalize(z);
        _far = Normalize(w - z);
    }

    private static Plane Normalize(Vector4 plane) => Plane.Normalize(new Plane(plane));

    /// <summary>False only when the sphere is certainly outside. May return true for spheres near a corner.</summary>
    public bool Intersects(in BoundingSphere sphere) =>
        OnInnerSide(_left, sphere) && OnInnerSide(_right, sphere) && OnInnerSide(_bottom, sphere)
        && OnInnerSide(_top, sphere) && OnInnerSide(_near, sphere) && OnInnerSide(_far, sphere);

    /// <summary>Whether the point is inside all six planes.</summary>
    public bool Contains(Vector3 point) =>
        Plane.DotCoordinate(_left, point) >= 0 && Plane.DotCoordinate(_right, point) >= 0
        && Plane.DotCoordinate(_bottom, point) >= 0 && Plane.DotCoordinate(_top, point) >= 0
        && Plane.DotCoordinate(_near, point) >= 0 && Plane.DotCoordinate(_far, point) >= 0;

    /// <summary>False only when the box is certainly outside: for each plane, the box corner furthest inwards is tested. May return true near corners.</summary>
    public bool Intersects(in Aabb box) =>
        OnInnerSide(_left, box) && OnInnerSide(_right, box) && OnInnerSide(_bottom, box)
        && OnInnerSide(_top, box) && OnInnerSide(_near, box) && OnInnerSide(_far, box);

    /// <summary>False only when the sphere is certainly outside all the way from where it is to <paramref name="sweep"/> further.</summary>
    internal bool Reaches(in BoundingSphere sphere, Vector3 sweep)
    {
        var end = sphere with { Center = sphere.Center + sweep };
        return Swept(_left, sphere, end) && Swept(_right, sphere, end) && Swept(_bottom, sphere, end)
            && Swept(_top, sphere, end) && Swept(_near, sphere, end) && Swept(_far, sphere, end);

        static bool Swept(in Plane plane, in BoundingSphere from, in BoundingSphere to) => OnInnerSide(plane, from) || OnInnerSide(plane, to);
    }

    private static bool OnInnerSide(in Plane plane, in Aabb box)
    {
        var positive = new Vector3(
            plane.Normal.X >= 0 ? box.Max.X : box.Min.X,
            plane.Normal.Y >= 0 ? box.Max.Y : box.Min.Y,
            plane.Normal.Z >= 0 ? box.Max.Z : box.Min.Z);
        return Plane.DotCoordinate(plane, positive) >= 0;
    }

    private static bool OnInnerSide(in Plane plane, in BoundingSphere sphere) =>
        Plane.DotCoordinate(plane, sphere.Center) >= -sphere.Radius;
}
