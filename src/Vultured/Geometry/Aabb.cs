using System.Numerics;

namespace Vultured;

/// <summary>Axis-aligned bounding box. <see cref="Empty"/> contains nothing and grows from the first point added.</summary>
public readonly record struct Aabb(Vector3 Min, Vector3 Max)
{
    public static Aabb Empty { get; } = new(new Vector3(float.PositiveInfinity), new Vector3(float.NegativeInfinity));

    public bool IsEmpty => Min.X > Max.X || Min.Y > Max.Y || Min.Z > Max.Z;
    public Vector3 Center => (Min + Max) * 0.5f;
    public Vector3 Size => Max - Min;

    /// <summary>Half of <see cref="Size"/>.</summary>
    public Vector3 Extents => (Max - Min) * 0.5f;

    public float SurfaceArea
    {
        get
        {
            if (IsEmpty) return 0;
            var d = Size;
            return 2 * (d.X * d.Y + d.Y * d.Z + d.Z * d.X);
        }
    }

    public static Aabb FromCenterExtents(Vector3 center, Vector3 extents) => new(center - extents, center + extents);

    public static Aabb FromPoints(ReadOnlySpan<Vector3> points)
    {
        var box = Empty;
        foreach (var p in points) box = box.Encapsulate(p);
        return box;
    }

    public static Aabb FromVertices(ReadOnlySpan<Vertex> vertices)
    {
        var box = Empty;
        foreach (ref readonly var v in vertices) box = box.Encapsulate(v.Position);
        return box;
    }

    internal Aabb Moved(Vector3 offset) => new(Min + offset, Max + offset);

    public Aabb Encapsulate(Vector3 point) => new(Vector3.Min(Min, point), Vector3.Max(Max, point));

    public Aabb Encapsulate(in Aabb other) => new(Vector3.Min(Min, other.Min), Vector3.Max(Max, other.Max));

    /// <summary>Grows every face outwards by <paramref name="amount"/> (inwards when negative).</summary>
    public Aabb Expand(float amount) => new(Min - new Vector3(amount), Max + new Vector3(amount));

    public bool Contains(Vector3 point) =>
        point.X >= Min.X && point.X <= Max.X && point.Y >= Min.Y && point.Y <= Max.Y && point.Z >= Min.Z && point.Z <= Max.Z;

    public bool Intersects(in Aabb other) =>
        Min.X <= other.Max.X && Max.X >= other.Min.X
        && Min.Y <= other.Max.Y && Max.Y >= other.Min.Y
        && Min.Z <= other.Max.Z && Max.Z >= other.Min.Z;

    public bool Intersects(in BoundingSphere sphere) => DistanceSquared(sphere.Center) <= sphere.Radius * sphere.Radius;

    /// <summary>The point of the box closest to <paramref name="point"/>; the point itself when it is inside.</summary>
    public Vector3 ClosestPoint(Vector3 point) => Vector3.Clamp(point, Min, Max);

    public float DistanceSquared(Vector3 point) => Vector3.DistanceSquared(point, ClosestPoint(point));

    public float Distance(Vector3 point) => MathF.Sqrt(DistanceSquared(point));

    /// <summary>Smallest sphere centred on the box that contains it.</summary>
    public BoundingSphere ToSphere() => new(Center, Extents.Length());

    /// <summary>
    /// The box around this one after an affine transform (Arvo, "Transforming Axis-Aligned Bounding Boxes",
    /// Graphics Gems, 1990): each output axis sums the extreme contributions of the matrix rows.
    /// </summary>
    public Aabb Transform(in Matrix4x4 matrix)
    {
        if (IsEmpty) return this;
        var min = new Vector3(matrix.M41, matrix.M42, matrix.M43);
        var max = min;
        Span<float> lo = [Min.X, Min.Y, Min.Z];
        Span<float> hi = [Max.X, Max.Y, Max.Z];
        // Row-vector convention: output component j is the sum over input axes i of v[i] * M[i][j].
        Span<float> m = [
            matrix.M11, matrix.M12, matrix.M13,
            matrix.M21, matrix.M22, matrix.M23,
            matrix.M31, matrix.M32, matrix.M33];
        for (var j = 0; j < 3; j++)
        for (var i = 0; i < 3; i++)
        {
            var a = m[i * 3 + j] * lo[i];
            var b = m[i * 3 + j] * hi[i];
            min[j] += MathF.Min(a, b);
            max[j] += MathF.Max(a, b);
        }
        return new Aabb(min, max);
    }
}
