using System.Numerics;

namespace Vultured.Tests;

public class GeometryTests
{
    [Fact]
    public void Ray_hits_a_plane_in_front_and_misses_one_behind_or_parallel()
    {
        var ground = new Plane(Vector3.UnitY, -1); // y = 1
        var ray = new Ray(new Vector3(0, 5, 0), new Vector3(0, -1, 0));

        Assert.True(ray.Intersects(ground, out var t));
        Assert.Equal(4f, t, 1e-5f);
        Assert.False(new Ray(ray.Origin, Vector3.UnitY).Intersects(ground, out _));
        Assert.False(new Ray(ray.Origin, Vector3.UnitX).Intersects(ground, out _));
    }

    [Fact]
    public void Ray_box_slab_test_reports_entry_exit_and_zero_from_inside()
    {
        var box = new Aabb(new Vector3(-1), new Vector3(1));

        Assert.True(new Ray(new Vector3(-5, 0.5f, 0), Vector3.UnitX).Intersects(box, out var enter, out var exit));
        Assert.Equal(4f, enter, 1e-5f);
        Assert.Equal(6f, exit, 1e-5f);
        Assert.True(new Ray(Vector3.Zero, Vector3.UnitX).Intersects(box, out enter));
        Assert.Equal(0f, enter);
        Assert.False(new Ray(new Vector3(-5, 2, 0), Vector3.UnitX).Intersects(box, out _));
        Assert.False(new Ray(new Vector3(5, 0, 0), Vector3.UnitX).Intersects(box, out _));
        Assert.False(new Ray(new Vector3(0, 5, 0), Vector3.UnitX).Intersects(box, out _)); // Parallel and outside.
    }

    [Fact]
    public void Ray_sphere_returns_the_nearer_root()
    {
        var sphere = new BoundingSphere(new Vector3(0, 0, -10), 2);
        Assert.True(new Ray(Vector3.Zero, -Vector3.UnitZ).Intersects(sphere, out var t));
        Assert.Equal(8f, t, 1e-4f);
        Assert.False(new Ray(Vector3.Zero, Vector3.UnitZ).Intersects(sphere, out _));
        Assert.False(new Ray(new Vector3(3, 0, 0), -Vector3.UnitZ).Intersects(sphere, out _));
    }

    [Fact]
    public void Moller_Trumbore_gives_distance_and_barycentric_weights()
    {
        Vector3 a = new(0, 0, 0), b = new(4, 0, 0), c = new(0, 0, -4);
        // Counter-clockwise seen from above (+Y), so the front faces up.
        var ray = new Ray(new Vector3(1, 3, -1), -Vector3.UnitY);

        Assert.True(ray.Intersects(a, b, c, cullBackFaces: true, out var t, out var u, out var v));
        Assert.Equal(3f, t, 1e-5f);
        Assert.Equal(0.25f, u, 1e-5f); // 1/4 of the way to b.
        Assert.Equal(0.25f, v, 1e-5f);

        var below = new Ray(new Vector3(1, -3, -1), Vector3.UnitY);
        Assert.False(below.Intersects(a, b, c, cullBackFaces: true, out _, out _, out _));
        Assert.True(below.Intersects(a, b, c, cullBackFaces: false, out t, out _, out _));
        Assert.Equal(3f, t, 1e-5f);

        Assert.False(new Ray(new Vector3(3, 3, -3), -Vector3.UnitY).Intersects(a, b, c, false, out _, out _, out _));
        Assert.False(new Ray(new Vector3(1, -3, -1), -Vector3.UnitY).Intersects(a, b, c, false, out _, out _, out _)); // Pointing away.
    }

    [Fact]
    public void Aabb_transform_matches_transforming_all_eight_corners()
    {
        var box = new Aabb(new Vector3(-1, -2, -0.5f), new Vector3(3, 1, 2));
        var matrix = Matrix4x4.CreateScale(1.5f, 0.5f, 2f) * Matrix4x4.CreateFromYawPitchRoll(0.7f, 0.3f, -0.4f) * Matrix4x4.CreateTranslation(4, -1, 2);

        var expected = Aabb.Empty;
        for (var i = 0; i < 8; i++)
        {
            var corner = new Vector3(
                (i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z);
            expected = expected.Encapsulate(Vector3.Transform(corner, matrix));
        }

        var actual = box.Transform(matrix);
        Assert.Equal(expected.Min, actual.Min, VectorComparer.Instance);
        Assert.Equal(expected.Max, actual.Max, VectorComparer.Instance);
    }

    [Fact]
    public void Aabb_encapsulate_contains_and_distance()
    {
        var box = Aabb.Empty;
        Assert.True(box.IsEmpty);
        box = box.Encapsulate(new Vector3(1, 2, 3)).Encapsulate(new Vector3(-1, 0, 5));

        Assert.Equal(new Vector3(-1, 0, 3), box.Min);
        Assert.Equal(new Vector3(1, 2, 5), box.Max);
        Assert.True(box.Contains(new Vector3(0, 1, 4)));
        Assert.False(box.Contains(new Vector3(0, 3, 4)));
        Assert.Equal(2f, box.Distance(new Vector3(0, 4, 4)), 1e-5f);
        Assert.True(box.Intersects(new Aabb(new Vector3(0.5f, 1, 4), new Vector3(9))));
        Assert.False(box.Intersects(new Aabb(new Vector3(2, 0, 0), new Vector3(9))));
        Assert.True(box.Intersects(new BoundingSphere(new Vector3(2, 1, 4), 1.01f)));
        Assert.False(box.Intersects(new BoundingSphere(new Vector3(2, 1, 4), 0.9f)));
    }

    [Theory]
    [InlineData(0.2f, 0.2f, 0f, 0.2f, 0.2f, 0f)]       // Inside the triangle: the point itself.
    [InlineData(-1f, -1f, 0f, 0f, 0f, 0f)]             // Vertex region of a.
    [InlineData(2f, 2f, 0f, 0.5f, 0.5f, 0f)]           // Edge bc.
    [InlineData(0.5f, -1f, 0f, 0.5f, 0f, 0f)]          // Edge ab.
    [InlineData(0.3f, 0.3f, 2f, 0.3f, 0.3f, 0f)]       // Above the face.
    [InlineData(3f, 0f, 0f, 1f, 0f, 0f)]               // Vertex region of b.
    public void Closest_point_on_triangle_covers_every_region(float px, float py, float pz, float ex, float ey, float ez)
    {
        Vector3 a = new(0, 0, 0), b = new(1, 0, 0), c = new(0, 1, 0);
        Assert.Equal(new Vector3(ex, ey, ez), Geometry.ClosestPointOnTriangle(new Vector3(px, py, pz), a, b, c), VectorComparer.Instance);
    }

    [Fact]
    public void Closest_point_on_triangle_is_never_beaten_by_a_sampled_point()
    {
        var random = new Random(7);
        Vector3 a = new(0, 0, 0), b = new(2, 0.5f, 0), c = new(0.3f, 1.7f, 0.4f);
        for (var i = 0; i < 200; i++)
        {
            var p = new Vector3(random.NextSingle() * 6 - 3, random.NextSingle() * 6 - 3, random.NextSingle() * 6 - 3);
            var best = Vector3.Distance(p, Geometry.ClosestPointOnTriangle(p, a, b, c));
            for (var j = 0; j < 40; j++)
            {
                var u = random.NextSingle();
                var v = random.NextSingle() * (1 - u);
                var sample = a + (b - a) * u + (c - a) * v;
                Assert.True(best <= Vector3.Distance(p, sample) + 1e-4f);
            }
        }
    }

    [Fact]
    public void Segment_segment_closest_points_for_skew_parallel_and_clamped_cases()
    {
        // Skew: the x axis and a line parallel to y one unit above it.
        var skew = Geometry.ClosestPointsOnSegments(new Vector3(-2, 0, 0), new Vector3(2, 0, 0),
            new Vector3(0.5f, -2, 1), new Vector3(0.5f, 2, 1), out var c1, out var c2, out var s, out var t);
        Assert.Equal(1f, skew, 1e-5f);
        Assert.Equal(new Vector3(0.5f, 0, 0), c1, VectorComparer.Instance);
        Assert.Equal(new Vector3(0.5f, 0, 1), c2, VectorComparer.Instance);
        Assert.Equal(0.625f, s, 1e-5f);
        Assert.Equal(0.5f, t, 1e-5f);

        Assert.Equal(2f, Geometry.DistanceBetweenSegments(new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(0, 2, 0), new Vector3(1, 2, 0)), 1e-5f); // Parallel.
        Assert.Equal(1f, Geometry.DistanceBetweenSegments(new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(2, 0, 0), new Vector3(3, 0, 0)), 1e-5f); // Collinear, apart.
        Assert.Equal(5f, Geometry.DistanceBetweenSegments(new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 5, 0), new Vector3(1, 5, 0)), 1e-5f); // A point.
        Assert.Equal(0f, Geometry.DistanceBetweenSegments(new Vector3(-1, 0, 0), new Vector3(1, 0, 0), new Vector3(0, -1, 0), new Vector3(0, 1, 0)), 1e-5f); // Crossing.
    }

    [Fact]
    public void Point_and_box_tests_against_a_frustum()
    {
        var camera = new Camera { Position = Vector3.Zero, Near = 1, Far = 20 };
        var frustum = camera.GetFrustum(new Vector2(1600, 900));

        Assert.True(frustum.Contains(new Vector3(0, 0, -5)));
        Assert.False(frustum.Contains(new Vector3(0, 0, 5)));      // Behind.
        Assert.False(frustum.Contains(new Vector3(0, 0, -0.5f)));  // In front of the near plane.
        Assert.False(frustum.Contains(new Vector3(0, 0, -25)));    // Past the far plane.
        Assert.False(frustum.Contains(new Vector3(50, 0, -5)));    // Far to the side.

        Assert.True(frustum.Intersects(new Aabb(new Vector3(-1, -1, -6), new Vector3(1, 1, -4))));
        Assert.True(frustum.Intersects(new Aabb(new Vector3(-100, -100, -100), new Vector3(100, 100, 100)))); // Contains the whole frustum.
        Assert.False(frustum.Intersects(new Aabb(new Vector3(30, 0, -6), new Vector3(32, 1, -4))));
        Assert.False(frustum.Intersects(new Aabb(new Vector3(-1, -1, 4), new Vector3(1, 1, 6))));
    }

    [Fact]
    public void Barycentric_weights_rebuild_the_point()
    {
        Vector3 a = new(1, 0, 0), b = new(0, 2, 0), c = new(0, 0, 3);
        var point = a * 0.2f + b * 0.3f + c * 0.5f;
        var w = Geometry.Barycentric(point, a, b, c);
        Assert.Equal(0.2f, w.X, 1e-5f);
        Assert.Equal(0.3f, w.Y, 1e-5f);
        Assert.Equal(0.5f, w.Z, 1e-5f);
    }
}
