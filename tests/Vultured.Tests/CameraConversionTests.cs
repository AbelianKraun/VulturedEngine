using System.Numerics;

namespace Vultured.Tests;

public class CameraConversionTests
{
    private static readonly Vector2 Size = new(1600, 900);

    private static Camera MakeCamera(ViewportRect? viewport = null, ProjectionMode mode = ProjectionMode.Perspective) => new()
    {
        Position = new Vector3(2, 1.5f, 6),
        Yaw = 0.4f,
        Pitch = -0.2f,
        FieldOfView = 1.0f,
        Near = 0.5f,
        Far = 80f,
        Projection = mode,
        OrthographicSize = 4f,
        Viewport = viewport ?? ViewportRect.Full,
    };

    public static TheoryData<ViewportRect, ProjectionMode> Setups => new()
    {
        { ViewportRect.Full, ProjectionMode.Perspective },
        { new ViewportRect(0.5f, 0, 0.5f, 1), ProjectionMode.Perspective },
        { new ViewportRect(0, 0.5f, 1, 0.5f), ProjectionMode.Perspective },
        { new ViewportRect(0.1f, 0.2f, 0.6f, 0.7f), ProjectionMode.Perspective },
        { ViewportRect.Full, ProjectionMode.Orthographic },
        { new ViewportRect(0.5f, 0, 0.5f, 1), ProjectionMode.Orthographic },
    };

    private static readonly Vector3[] PointsInFront =
    [
        new(0, 0, 0), new(3, 1, -4), new(-2, 2, -1), new(5, -1, -10), new(1, 1, 2), new(2.5f, 1.4f, -3),
    ];

    [Theory, MemberData(nameof(Setups))]
    public void Screen_centre_of_the_viewport_looks_straight_ahead(ViewportRect viewport, ProjectionMode mode)
    {
        var camera = MakeCamera(viewport, mode);
        var centre = camera.ViewportToScreen(new Vector2(0.5f, 0.5f), Size);

        var ray = camera.ScreenPointToRay(centre, Size);

        Assert.Equal(camera.Forward, ray.Direction, VectorComparer.Instance);
        // Origin sits on the near plane, straight ahead of the camera.
        Assert.Equal(camera.Position + camera.Forward * camera.Near, ray.Origin, VectorComparer.Instance);
    }

    [Fact]
    public void Centre_of_the_full_screen_is_half_the_target_size()
    {
        var camera = MakeCamera();
        Assert.Equal(Size / 2, camera.ViewportToScreen(new Vector2(0.5f), Size));
        Assert.Equal(new Vector2(0.5f), camera.ScreenToViewport(Size / 2, Size));
    }

    [Theory, MemberData(nameof(Setups))]
    public void World_to_screen_and_back_returns_the_same_point(ViewportRect viewport, ProjectionMode mode)
    {
        var camera = MakeCamera(viewport, mode);
        foreach (var point in PointsInFront)
        {
            var projected = camera.WorldToScreenPoint(point, Size);
            if (projected.Behind) continue;

            var back = camera.ScreenToWorldPoint(projected.Position, projected.ViewDistance, Size);
            Assert.True(Vector3.Distance(point, back) < 2e-3f, $"{point} came back as {back}");

            var ray = camera.ScreenPointToRay(projected.Position, Size);
            Assert.True(DistanceToLine(ray, point) < 2e-3f, $"{point} is off the picking ray");
        }
    }

    [Fact]
    public void Viewport_points_agree_with_screen_points()
    {
        var camera = MakeCamera(new ViewportRect(0.25f, 0.1f, 0.5f, 0.8f));
        var point = new Vector3(1, 1, -3);

        var screen = camera.WorldToScreenPoint(point, Size);
        var viewport = camera.WorldToViewportPoint(point, Size);

        Assert.Equal(camera.ScreenToViewport(screen.Position, Size).X, viewport.Position.X, 1e-4f);
        Assert.Equal(camera.ScreenToViewport(screen.Position, Size).Y, viewport.Position.Y, 1e-4f);
        Assert.Equal(screen.Depth, viewport.Depth, 1e-6f);
        Assert.Equal(camera.ViewportToScreen(viewport.Position, Size).X, screen.Position.X, 1e-2f);
    }

    [Fact]
    public void A_point_up_and_to_the_right_lands_up_and_to_the_right_on_screen()
    {
        var camera = new Camera { Position = Vector3.Zero };
        var screen = camera.WorldToScreenPoint(new Vector3(1, 1, -5), Size);

        Assert.True(screen.Position.X > Size.X / 2);
        Assert.True(screen.Position.Y < Size.Y / 2); // Pixel Y grows downwards.
        Assert.Equal(5f, screen.ViewDistance, 1e-4f);
    }

    [Fact]
    public void Points_behind_the_camera_are_flagged()
    {
        var camera = MakeCamera();
        Assert.True(camera.WorldToScreenPoint(camera.Position - camera.Forward * 3, Size).Behind);
        Assert.True(camera.WorldToScreenPoint(camera.Position, Size).Behind);
        Assert.False(camera.WorldToScreenPoint(camera.Position + camera.Forward * 3, Size).Behind);

        var ortho = MakeCamera(mode: ProjectionMode.Orthographic);
        Assert.True(ortho.WorldToScreenPoint(ortho.Position - ortho.Forward, Size).Behind);
    }

    [Theory]
    [InlineData(ProjectionMode.Perspective)]
    [InlineData(ProjectionMode.Orthographic)]
    public void Depth_is_zero_on_the_near_plane_and_one_on_the_far_plane(ProjectionMode mode)
    {
        var camera = MakeCamera(mode: mode);
        var near = camera.WorldToScreenPoint(camera.Position + camera.Forward * (camera.Near + 1e-3f), Size);
        var far = camera.WorldToScreenPoint(camera.Position + camera.Forward * (camera.Far - 1e-3f), Size);
        var beyond = camera.WorldToScreenPoint(camera.Position + camera.Forward * (camera.Far + 10), Size);

        Assert.Equal(0f, near.Depth, 1e-2f);
        Assert.Equal(1f, far.Depth, 1e-2f);
        Assert.True(near.InDepthRange);
        Assert.False(beyond.InDepthRange);
    }

    [Fact]
    public void Orthographic_rays_are_parallel_and_the_view_height_follows_the_size()
    {
        var camera = MakeCamera(mode: ProjectionMode.Orthographic);
        var a = camera.ScreenPointToRay(new Vector2(100, 100), Size);
        var b = camera.ScreenPointToRay(new Vector2(1500, 800), Size);

        Assert.Equal(a.Direction, b.Direction, VectorComparer.Instance);
        var top = camera.ScreenToWorldPoint(new Vector2(800, 0), 5, Size);
        var bottom = camera.ScreenToWorldPoint(new Vector2(800, 900), 5, Size);
        Assert.Equal(2 * camera.OrthographicSize, Vector3.Distance(top, bottom), 1e-3f);
    }

    [Fact]
    public void Frustum_corners_project_onto_the_corners_of_the_viewport()
    {
        var camera = MakeCamera(new ViewportRect(0.5f, 0, 0.5f, 1));
        Span<Vector3> corners = stackalloc Vector3[4];
        camera.GetFrustumCorners(10f, Size, corners);

        // Top-left, top-right, bottom-right, bottom-left of the right half of the screen.
        Vector2[] expected = [new(800, 0), new(1600, 0), new(1600, 900), new(800, 900)];
        for (var i = 0; i < 4; i++)
        {
            var projected = camera.WorldToScreenPoint(corners[i], Size);
            Assert.Equal(expected[i].X, projected.Position.X, 0.05f);
            Assert.Equal(expected[i].Y, projected.Position.Y, 0.05f);
            Assert.Equal(10f, projected.ViewDistance, 1e-3f);
        }

        var height = Vector3.Distance(corners[0], corners[3]);
        Assert.Equal(camera.FrustumHeightAt(10f), height, 1e-3f);
        Assert.Equal(height * camera.AspectRatio(Size), Vector3.Distance(corners[0], corners[1]), 1e-2f);
    }

    [Fact]
    public void Aspect_ratio_comes_from_the_viewport_rectangle_not_the_whole_target()
    {
        var camera = new Camera { Viewport = new ViewportRect(0, 0, 0.5f, 1) };
        Assert.Equal(800f / 900f, camera.AspectRatio(Size), 1e-5f);
        Assert.Equal(camera.ViewProjection(800f / 900f), camera.ViewProjection(Size));
    }

    [Fact]
    public void Screen_points_are_matched_to_the_camera_whose_viewport_contains_them()
    {
        var left = new Camera { Viewport = new ViewportRect(0, 0, 0.5f, 1) };
        var right = new Camera { Viewport = new ViewportRect(0.5f, 0, 0.5f, 1) };
        var click = new Vector2(1200, 400);

        Assert.False(left.ContainsScreenPoint(click, Size));
        Assert.True(right.ContainsScreenPoint(click, Size));
        Assert.Equal(new Vector2(0.5f, 400f / 900f), right.ScreenToViewport(click, Size));
    }

    [Fact]
    public void Window_units_scale_to_framebuffer_pixels()
    {
        var framebuffer = Camera.WindowToFramebuffer(new Vector2(100, 50), new Vector2(800, 450), new Vector2(1600, 900));
        Assert.Equal(new Vector2(200, 100), framebuffer);
    }

    [Fact]
    public void Screen_point_to_plane_finds_the_ground_under_the_cursor()
    {
        var camera = new Camera { Position = new Vector3(0, 5, 0), Pitch = -MathF.PI / 4 };
        var ground = new Plane(Vector3.UnitY, 0);

        Assert.True(camera.ScreenPointToPlane(Size / 2, Size, ground, out var point));
        Assert.Equal(0f, point.Y, 1e-3f);
        Assert.Equal(-5f, point.Z, 1e-2f); // 45 degrees down from height 5.

        var up = new Camera { Position = new Vector3(0, 5, 0), Pitch = MathF.PI / 4 };
        Assert.False(up.ScreenPointToPlane(Size / 2, Size, ground, out _));
    }

    private static float DistanceToLine(Ray ray, Vector3 point)
    {
        var toPoint = point - ray.Origin;
        return Vector3.Cross(toPoint, ray.Direction).Length();
    }
}
