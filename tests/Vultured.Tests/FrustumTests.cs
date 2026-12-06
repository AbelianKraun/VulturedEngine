using System.Numerics;

namespace Vultured.Tests;

public class FrustumTests
{
    // Camera at the origin looking down -Z, 90° vertical field of view, square aspect.
    private static Frustum LookingDownNegativeZ()
    {
        var camera = new Camera { Position = Vector3.Zero, FieldOfView = MathF.PI / 2, Near = 1f, Far = 100f };
        return new Frustum(camera.ViewProjection(aspectRatio: 1f));
    }

    [Theory]
    [InlineData(0, 0, -10, true)]    // straight ahead
    [InlineData(0, 0, 10, false)]    // behind the camera
    [InlineData(0, 0, -0.2f, false)] // closer than the near plane
    [InlineData(0, 0, -200, false)]  // beyond the far plane
    [InlineData(30, 0, -10, false)]  // far off to the right
    [InlineData(-30, 0, -10, false)] // far off to the left
    [InlineData(0, 30, -10, false)]  // far above
    [InlineData(0, -30, -10, false)] // far below
    [InlineData(9, 9, -10, true)]    // near the top-right corner, still inside
    public void Small_sphere_visibility(float x, float y, float z, bool visible)
    {
        var sphere = new BoundingSphere(new Vector3(x, y, z), 0.1f);
        Assert.Equal(visible, LookingDownNegativeZ().Intersects(sphere));
    }

    [Fact]
    public void A_sphere_outside_but_overlapping_a_plane_is_kept()
    {
        var frustum = LookingDownNegativeZ();
        // At z = -10 the right edge is at x = 10.
        Assert.False(frustum.Intersects(new BoundingSphere(new Vector3(13, 0, -10), 1f)));
        Assert.True(frustum.Intersects(new BoundingSphere(new Vector3(13, 0, -10), 4f)));
    }

    [Fact]
    public void Bounding_sphere_encloses_every_vertex()
    {
        var data = MeshData.Cube(2f);
        var bounds = BoundingSphere.FromPoints(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(data.Vertices));

        Assert.Equal(Vector3.Zero, bounds.Center, VectorComparer.Instance);
        Assert.Equal(MathF.Sqrt(3), bounds.Radius, 4);
    }

    [Fact]
    public void Transforming_a_sphere_moves_its_centre_and_scales_its_radius_by_the_largest_axis()
    {
        var sphere = new BoundingSphere(new Vector3(1, 0, 0), 2f);
        var matrix = Matrix4x4.CreateScale(1, 3, 2) * Matrix4x4.CreateTranslation(0, 5, 0);

        var transformed = sphere.Transform(matrix);

        Assert.Equal(new Vector3(1, 5, 0), transformed.Center, VectorComparer.Instance);
        Assert.Equal(6f, transformed.Radius, 4);
    }
}
