using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

public class ColliderGizmoTests
{
    private static readonly Vector2 Framebuffer = new(800, 600);

    [Theory]
    [InlineData(ProjectionMode.Orthographic)]
    [InlineData(ProjectionMode.Perspective)]
    public void Picking_uses_pixel_tolerance_in_the_camera_viewport(ProjectionMode projection)
    {
        var camera = CameraLookingAlongZ();
        camera.Projection = projection;
        camera.Viewport = new(0.25f, 0, 0.75f, 1);
        var gizmo = Build(camera, new ColliderShape.Box(Vector3.One), ColliderGizmoMode.Resize);
        var padding = camera.FrustumHeightAt(10) * 24 / Framebuffer.Y;
        var tip = camera.WorldToScreenPoint(Vector3.UnitX * (0.5f + padding), Framebuffer).Position;

        Assert.Equal(ColliderGizmoHandle.ExtentX, gizmo.Pick(camera.ScreenPointToRay(tip + new Vector2(0, 6), Framebuffer)));
        Assert.Null(gizmo.Pick(camera.ScreenPointToRay(tip + new Vector2(0, 20), Framebuffer)));
        Assert.Null(gizmo.Pick(Pointer(camera, Vector3.Zero)));
    }

    [Fact]
    public void Dragging_a_box_face_resizes_only_its_half_extent()
    {
        var camera = CameraLookingAlongZ();
        var box = new ColliderShape.Box(new(2, 3, 4));
        var drag = Start(camera, box, ColliderGizmoHandle.ExtentX, new(1.24f, 0, 0));
        Assert.True(drag.TryDelta(Pointer(camera, new(1.74f, 0, 0)), out var delta));
        var resized = Assert.IsType<ColliderShape.Box>(drag.Resize(box, delta));
        Assert.Equal(3, resized.Size.X, 4);
        Assert.Equal(3, resized.Size.Y);
        Assert.Equal(4, resized.Size.Z);
        Assert.Equal(0.001f, Assert.IsType<ColliderShape.Box>(drag.Resize(box, -10)).Size.X);
    }

    [Fact]
    public void Sphere_and_capsule_dimensions_drag_independently()
    {
        var camera = CameraLookingAlongZ();
        var sphere = new ColliderShape.Sphere(0.5f);
        var radius = Start(camera, sphere, ColliderGizmoHandle.Radius, new(0.74f, 0, 0));
        Assert.True(radius.TryDelta(Pointer(camera, new(0.99f, 0, 0)), out var delta));
        Assert.Equal(0.75f, Assert.IsType<ColliderShape.Sphere>(radius.Resize(sphere, delta)).Radius, 4);

        var capsule = new ColliderShape.Capsule(0.5f, 3);
        radius = Start(camera, capsule, ColliderGizmoHandle.Radius, new(-0.74f, 0, 0));
        Assert.True(radius.TryDelta(Pointer(camera, new(-0.99f, 0, 0)), out delta));
        var wider = Assert.IsType<ColliderShape.Capsule>(radius.Resize(capsule, delta));
        Assert.Equal(0.75f, wider.Radius, 4);
        Assert.Equal(2f, wider.Height - 2 * wider.Radius, 4);

        var height = Start(camera, wider, ColliderGizmoHandle.HalfHeight, new(0, 1.99f, 0));
        Assert.True(height.TryDelta(Pointer(camera, new(0, 1.49f, 0)), out delta));
        var shorter = Assert.IsType<ColliderShape.Capsule>(height.Resize(wider, delta));
        Assert.Equal(wider.Radius, shorter.Radius);
        Assert.Equal(2.5f, shorter.Height, 4);
        Assert.Equal(2 * wider.Radius, Assert.IsType<ColliderShape.Capsule>(height.Resize(wider, -10)).Height);
    }

    [Fact]
    public void Offset_and_rotation_use_the_body_local_frame()
    {
        var camera = CameraLookingAlongZ();
        var sphere = new ColliderShape.Sphere(0.5f);
        var body = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        var move = Build(camera, sphere, ColliderGizmoMode.Move, body)
            .BeginDrag(ColliderGizmoHandle.MoveX, Pointer(camera, new(0, 0.7f, 0)))!;
        Assert.True(move.TryDelta(Pointer(camera, new(0, 1.2f, 0)), out var delta));
        Assert.InRange(Vector3.Distance(move.LocalTranslation(body, delta), Vector3.UnitX * 0.5f), 0, 0.0001f);

        var gizmo = Build(camera, sphere, ColliderGizmoMode.Rotate, body);
        var click = Pointer(camera, new(0.74f, 0, 0));
        Assert.Equal(ColliderGizmoHandle.RotateZ, gizmo.Pick(click));
        var ring = Assert.IsType<ColliderGizmoDrag>(gizmo.BeginDrag(ColliderGizmoHandle.RotateZ, click));
        Assert.True(ring.TryDelta(Pointer(camera, new(0, 0.74f, 0)), out delta));
        Assert.Equal(MathF.PI / 2, delta, 4);
        var actual = Vector3.Transform(Vector3.UnitX, ring.LocalRotation(body, Quaternion.Identity, delta));
        Assert.InRange(Vector3.Distance(Vector3.UnitY, actual), 0, 0.0001f);
    }

    private static Camera CameraLookingAlongZ() => new()
    {
        Position = new(0, 0, 10), Projection = ProjectionMode.Orthographic, OrthographicSize = 3,
    };

    private static ColliderGizmo Build(Camera camera, ColliderShape shape, ColliderGizmoMode mode, Quaternion? body = null) =>
        new(camera, Framebuffer, shape, Vector3.Zero, body ?? Quaternion.Identity, body ?? Quaternion.Identity, mode);

    private static Ray Pointer(Camera camera, Vector3 point) =>
        camera.ScreenPointToRay(camera.WorldToScreenPoint(point, Framebuffer).Position, Framebuffer);

    private static ColliderGizmoDrag Start(Camera camera, ColliderShape shape, ColliderGizmoHandle handle, Vector3 point)
    {
        var gizmo = Build(camera, shape, ColliderGizmoMode.Resize);
        var ray = Pointer(camera, point);
        Assert.Equal(handle, gizmo.Pick(ray));
        return Assert.IsType<ColliderGizmoDrag>(gizmo.BeginDrag(handle, ray));
    }
}
