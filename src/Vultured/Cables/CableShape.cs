using System.Numerics;

namespace Vultured;

/// <summary>The curve a cable at rest hangs in and the tube drawn around a cable.</summary>
internal static class CableShape
{
    /// <summary>
    /// Points spaced evenly along the catenary of <paramref name="length"/> metres between two points, or along the straight
    /// line when it is not longer than their distance. World -Y is down.
    /// </summary>
    public static void Hang(Vector3 start, Vector3 end, float length, Span<Vector3> points)
    {
        var last = points.Length - 1;
        var way = end - start;
        double drop = way.Y, across = new Vector2(way.X, way.Z).Length(), total = length;
        if (total <= way.Length() * (1 + 1e-5f))
        {
            for (var index = 0; index <= last; index++) points[index] = Vector3.Lerp(start, end, (float)index / last);
            return;
        }
        var level = across > 1e-6 ? new Vector3(way.X, 0, way.Z) / (float)across : Vector3.UnitX;
        // Ends above each other hang as a fold a hair wide.
        var width = Math.Max(across, total * 1e-4);
        // The parameter a = width / 2x solves sinh(x) / x = sqrt(length² − drop²) / width.
        var ratio = Math.Sqrt(total * total - drop * drop) / width;
        var x = Math.Sqrt(6 * (ratio - 1));
        if (x > 3) x = Math.Min(x, Math.Log(2 * ratio) + Math.Log(Math.Log(2 * ratio)) + 1);
        for (var step = 0; step < 32; step++)
        {
            var change = (Math.Sinh(x) - ratio * x) / (Math.Cosh(x) - ratio);
            if (!double.IsFinite(change)) break;
            x -= change;
            if (Math.Abs(change) < 1e-9 * x) break;
        }
        if (!(x > 1e-4))
        {
            for (var index = 0; index <= last; index++) points[index] = Vector3.Lerp(start, end, (float)index / last);
            return;
        }
        var a = width / (2 * x);
        var lowest = width / 2 - a * Math.Atanh(drop / total);
        var before = a * Math.Sinh(lowest / a);
        var height = Math.Sqrt(a * a + before * before);
        for (var index = 0; index <= last; index++)
        {
            var along = total * index / last - before;
            var sideways = (lowest + a * Math.Asinh(along / a)) * (across / width);
            points[index] = start + level * (float)sideways + Vector3.UnitY * (float)(Math.Sqrt(a * a + along * along) - height);
        }
        (points[0], points[last]) = (start, end);
    }

    public static int Rings(int segments, int smoothness) => segments * smoothness + 1;

    public static int VertexCount(int rings, int sides) => (rings + 2) * (sides + 1);

    public static uint[] Indices(int rings, int sides)
    {
        var row = sides + 1;
        var indices = new uint[(rings - 1) * sides * 6 + 2 * (sides - 2) * 3];
        var at = 0;
        for (var ring = 0; ring + 1 < rings; ring++)
            for (var side = 0; side < sides; side++)
            {
                var near = (uint)(ring * row + side);
                var far = near + (uint)row;
                Triangle(near, near + 1, far);
                Triangle(near + 1, far + 1, far);
            }
        var (front, back) = ((uint)(rings * row), (uint)((rings + 1) * row));
        for (var side = 1u; side + 1 < sides; side++)
        {
            Triangle(front, front + side + 1, front + side);
            Triangle(back, back + side, back + side + 1);
        }
        return indices;

        void Triangle(uint a, uint b, uint c) => (indices[at++], indices[at++], indices[at++]) = (a, b, c);
    }

    /// <summary>A Catmull-Rom curve through the joints, <paramref name="smoothness"/> points per link.</summary>
    public static void Smooth(ReadOnlySpan<Vector3> joints, int smoothness, Span<Vector3> centers)
    {
        if (smoothness == 1)
        {
            joints.CopyTo(centers);
            return;
        }
        for (var link = 0; link + 1 < joints.Length; link++)
        {
            var (b, c) = (joints[link], joints[link + 1]);
            var a = link > 0 ? joints[link - 1] : 2 * b - c;
            var d = link + 2 < joints.Length ? joints[link + 2] : 2 * c - b;
            for (var step = 0; step < smoothness; step++) centers[link * smoothness + step] = Between(a, b, c, d, (float)step / smoothness);
        }
        centers[(joints.Length - 1) * smoothness] = joints[^1];
    }

    private static Vector3 Between(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float t) =>
        b + 0.5f * t * (c - a + t * (2 * a - 5 * b + 4 * c - d + t * (3 * (b - c) + d - a)));

    /// <summary>
    /// Writes a tube with closed ends around <paramref name="centers"/>. The rings are carried along without twisting, from
    /// <paramref name="side"/>, which it leaves as the first ring has it so that the next frame starts from there.
    /// </summary>
    /// <param name="v">Texture repeats over the whole tube.</param>
    public static void Tube(ReadOnlySpan<Vector3> centers, float radius, int sides, float v, ref Vector3 side, Span<Vertex> vertices)
    {
        Span<Vector2> circle = stackalloc Vector2[sides + 1];
        for (var index = 0; index <= sides; index++)
        {
            var (sin, cos) = MathF.SinCos(index == sides ? 0 : index * MathF.Tau / sides);
            circle[index] = new(cos, sin);
        }
        var row = sides + 1;
        var rings = centers.Length;
        var tangent = Vector3.UnitX;
        // A cable folded onto itself starts with whatever direction it has.
        for (var ring = 1; ring < rings && !Direction(centers[ring] - centers[0], ref tangent); ring++) { }
        var right = Across(side, tangent);
        for (var ring = 0; ring < rings; ring++)
        {
            Direction(centers[Math.Min(ring + 1, rings - 1)] - centers[Math.Max(ring - 1, 0)], ref tangent);
            right = Across(right, tangent);
            if (ring == 0) side = right;
            var up = Vector3.Cross(right, tangent);
            var along = v * ring / (rings - 1);
            for (var index = 0; index <= sides; index++)
            {
                var (cos, sin) = (circle[index].X, circle[index].Y);
                var normal = right * cos - up * sin;
                vertices[ring * row + index] = new(centers[ring] + normal * radius, normal, new((float)index / sides, along),
                    new(right * -sin - up * cos, -1));
            }
            if (ring == 0) Cap(vertices[(rings * row)..], centers[0], -tangent, 1, circle);
            if (ring == rings - 1) Cap(vertices[((rings + 1) * row)..], centers[ring], tangent, -1, circle);

            void Cap(Span<Vertex> cap, Vector3 center, Vector3 facing, float handedness, ReadOnlySpan<Vector2> circle)
            {
                for (var index = 0; index <= sides; index++)
                {
                    var spot = circle[index];
                    cap[index] = new(center + (right * spot.X - up * spot.Y) * radius, facing, new(0.5f + spot.X * 0.5f, 0.5f - spot.Y * 0.5f),
                        new(right, handedness));
                }
            }
        }
    }

    private static bool Direction(Vector3 way, ref Vector3 tangent)
    {
        var length = way.Length();
        if (!(length > 1e-6f)) return false;
        tangent = way / length;
        return true;
    }

    /// <summary>The unit vector across <paramref name="tangent"/> closest to <paramref name="wanted"/>.</summary>
    private static Vector3 Across(Vector3 wanted, Vector3 tangent)
    {
        var across = wanted - tangent * Vector3.Dot(wanted, tangent);
        if (across.LengthSquared() < 1e-6f)
            across = Vector3.Cross(tangent, MathF.Abs(tangent.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
        return Vector3.Normalize(across);
    }
}
