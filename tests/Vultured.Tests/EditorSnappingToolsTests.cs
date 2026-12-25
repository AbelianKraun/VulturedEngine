using System.Numerics;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>Increment, grid, vertex and surface snapping, the Rect tool and the combined Transform tool.</summary>
public sealed class EditorSnappingToolsTests
{
    private static readonly Vector2 ViewSize = new(800, 600);

    [Fact]
    public void Gizmo_hit_testing_ignores_an_unavailable_pointer_and_accepts_both_windings()
    {
        Vector2[] corners = [new(10, 0), new(20, 10), new(10, 20), new(0, 10)];
        Assert.False(TransformGesture.InsideQuad(new(float.MinValue), corners));
        Assert.False(TransformGesture.InsideQuad(new(float.NaN, 0), corners));
        Assert.False(TransformGesture.InsideQuad(Vector2.Zero, corners));
        Assert.True(TransformGesture.InsideQuad(new(10, 10), corners));
        Array.Reverse(corners);
        Assert.True(TransformGesture.InsideQuad(new(5, 5), corners));
        Assert.True(TransformGesture.InsideQuad(new(10, 10), corners));
    }

    [Fact]
    public void Increments_round_to_the_nearest_step_and_the_grid_rounds_every_axis()
    {
        Assert.Equal(1.25f, TransformSnapping.Increment(1.37f, 0.25f), 5);
        Assert.Equal(-0.5f, TransformSnapping.Increment(-0.6f, 0.25f), 5);
        Assert.Equal(15 * MathF.PI / 180, TransformSnapping.Increment(0.27f, 15 * MathF.PI / 180), 5);
        Assert.Equal(new Vector3(2, -1, 0.5f), TransformSnapping.ToGrid(new(2.2f, -0.8f, 0.4f), 0.5f));
        Assert.Equal(0.7f, TransformSnapping.Increment(0.7f, 0), 5);
    }

    [Fact]
    public void Vertex_snap_picks_the_vertex_nearest_the_cursor_on_screen_and_skips_vertices_behind_the_camera()
    {
        var camera = new Camera { Position = new(0, 0, 5) };
        var cube = MeshData.Cube();
        var front = new SnapMesh(new Node(), Matrix4x4.CreateTranslation(2, 0, 0), cube);
        var behind = new SnapMesh(new Node(), Matrix4x4.CreateTranslation(0, 0, 8), cube);
        var corner = new Vector3(2.5f, 0.5f, 0.5f);
        var cursor = camera.WorldToScreenPoint(corner, ViewSize).Position + new Vector2(3, -2);

        Assert.Equal(corner, TransformSnapping.NearestVertex([front, behind], camera, ViewSize, cursor));
        Assert.Null(TransformSnapping.NearestVertex([behind], camera, ViewSize, cursor));
    }

    [Fact]
    public void Vertex_snap_moves_the_selection_so_its_vertex_lands_on_the_other_meshs_vertex()
    {
        var camera = new Camera { Position = new(0, 4, 10) };
        camera.LookAt(Vector3.Zero);
        var cube = MeshData.Cube();
        var moving = new Node("Moving");
        moving.Transform.Position = new(-3, 0, 0);
        var target = Matrix4x4.CreateTranslation(3, 0, 0);
        var source = TransformSnapping.NearestVertex([new SnapMesh(moving, moving.WorldMatrix, cube)], camera, ViewSize,
            camera.WorldToScreenPoint(new(-2.5f, 0.5f, 0.5f), ViewSize).Position)!.Value;
        var destination = TransformSnapping.NearestVertex([new SnapMesh(new Node(), target, cube)], camera, ViewSize,
            camera.WorldToScreenPoint(new(2.5f, 0.5f, -0.5f), ViewSize).Position)!.Value;

        new TransformGesture([moving], moving.WorldMatrix.Translation, Vector3.Zero, TransformTool.Move).Translate(destination - source);

        Assert.Equal(new Vector3(-2.5f, 0.5f, 0.5f), source);
        Assert.Equal(new Vector3(2.5f, 0.5f, -0.5f), destination);
        Near(new Vector3(2, 0, -1), moving.Transform.Position);
    }

    [Fact]
    public void Surface_snap_puts_the_pivot_on_the_hit_point_and_can_turn_up_to_the_normal()
    {
        // A cube tilted 30 degrees about Z, hit from above.
        var cube = MeshData.Cube();
        var tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 6);
        var world = Matrix4x4.CreateFromQuaternion(tilt);
        Matrix4x4.Invert(world, out var inverse);
        var ray = new Ray(new Vector3(0, 5, 0), -Vector3.UnitY);
        var local = new Ray(Vector3.Transform(ray.Origin, inverse), Vector3.Normalize(Vector3.TransformNormal(ray.Direction, inverse)));
        Assert.True(cube.Raycast(local, 100, cullBackFaces: false, out var hit));
        var point = Vector3.Transform(hit.Point, world);
        var normal = Vector3.Normalize(Vector3.TransformNormal(hit.FaceNormal, world));

        var node = new Node();
        node.Transform.Position = new(4, 2, 1);
        var (offset, rotation) = TransformSnapping.OnSurface(node.Transform.Position, Vector3.UnitY, point, normal, alignToNormal: true);
        new TransformGesture([node], node.Transform.Position, Vector3.Zero, TransformTool.Move).Place(offset, rotation);

        Near(point, node.Transform.Position);
        Near(Vector3.Transform(Vector3.UnitY, tilt), Vector3.Transform(Vector3.UnitY, node.Transform.Rotation));
        Assert.Equal(Quaternion.Identity, TransformSnapping.OnSurface(Vector3.Zero, Vector3.UnitY, point, normal, alignToNormal: false).Rotation);
    }

    [Fact]
    public void The_grid_coarsens_as_the_camera_rises_and_fades_with_distance()
    {
        Assert.Equal(1, SceneGrid.Spacing(1, 2));
        Assert.Equal(1, SceneGrid.Spacing(1, 50));
        Assert.Equal(10, SceneGrid.Spacing(1, 150));
        Assert.Equal(100, SceneGrid.Spacing(1, 1500));
        Assert.Equal(1, SceneGrid.Fade(0, 40), 5);
        Assert.True(SceneGrid.Fade(25, 40) < SceneGrid.Fade(15, 40));
        Assert.Equal(0, SceneGrid.Fade(40, 40), 5);

        var segments = new List<GridSegment>();
        SceneGrid.Build(new Vector3(3.4f, 2, 7.9f), new Vector3(0, 0, 0), 0.5f, segments);
        Assert.NotEmpty(segments);
        Assert.All(segments, segment =>
        {
            Assert.InRange(segment.Alpha, 0.01f, 1);
            var fixedCoordinate = segment.From.X == segment.To.X ? segment.From.X : segment.From.Z;
            Assert.Equal(0, MathF.IEEERemainder(fixedCoordinate, 0.5f), 3);
        });
        Assert.Contains(segments, segment => segment.Major);
        Assert.Contains(segments, segment => !segment.Major);
    }

    [Fact]
    public void The_Rect_tool_takes_a_world_canvas_by_the_rectangle_it_draws()
    {
        var scene = new Scene();
        var screen = scene.Root.Add(new Node("Screen") { Components = new() { WorldCanvas = new() { Width = 4, Height = 2 } } });
        screen.Transform.Position = new(1, 2, 3);

        var rect = Aabb.Empty;
        foreach (var point in EditorApp.RectPoints([screen])) rect = rect.Encapsulate(point);

        Assert.Equal(4, rect.Size.X, 3);
        Assert.Equal(2, rect.Size.Y, 3);
        Assert.Equal(EditorApp.WorldBounds([screen]), rect);
        Assert.Equal([new Vector3(1, 2, 3)], EditorApp.RectPoints([scene.Root.Add(new Node { Transform = { Position = new(1, 2, 3) } })]));
    }

    [Theory]
    [InlineData(2.1f, 1)]
    [InlineData(19.9f, 1)]
    [InlineData(20.1f, 10)]
    [InlineData(199, 10)]
    public void The_grid_covers_an_orthographic_view_and_changes_step_as_it_zooms(float halfHeight, float spacing)
    {
        var camera = new Camera();
        var pivot = new Vector3(70, 0, -30);
        SceneViewPose.Align(camera, Vector3.UnitY, pivot);
        camera.OrthographicSize = halfHeight;
        var segments = new List<GridSegment>();

        SceneGrid.Build(SceneGrid.Eye(camera, pivot), pivot, 1, segments);

        Assert.Equal(spacing, SceneGrid.Spacing(1, SceneGrid.Eye(camera, pivot).Y));
        // Lines reach the top and the bottom of the view, still well visible, and several of them cross it.
        foreach (var edge in new[] { pivot.Z - halfHeight, pivot.Z + halfHeight })
            Assert.Contains(segments, segment => segment.Alpha > 0.5f && MathF.Min(segment.From.Z, segment.To.Z) <= edge && MathF.Max(segment.From.Z, segment.To.Z) >= edge);
        Assert.InRange(2 * halfHeight / spacing, 4, 40);
    }

    [Fact]
    public void Rect_fits_the_plane_facing_the_camera_and_a_corner_drag_keeps_the_opposite_corner()
    {
        var node = new Node();
        Vector3[] box = [new(-0.5f, -0.5f, -0.5f), new(0.5f, 0.5f, 0.5f), new(-0.5f, 0.5f, 0.5f), new(0.5f, -0.5f, -0.5f)];
        var rect = GizmoRect.Fit(box, Quaternion.Identity, -Vector3.UnitZ);
        Assert.Equal(Vector3.UnitX, rect.AxisA);
        Assert.Equal(Vector3.UnitY, rect.AxisB);
        Assert.Equal(new Vector2(-0.5f), rect.Min);

        var (anchor, factorA, factorB) = rect.Resize(1, 1, new Vector2(1.5f, 1.5f));
        Near(new Vector3(-0.5f, -0.5f, 0), anchor);
        Assert.Equal((2f, 2f), (factorA, factorB));
        new TransformGesture([node], Vector3.Zero, Vector3.Zero, TransformTool.Move).Stretch(anchor, rect.AxisA, factorA, rect.AxisB, factorB);
        Near(new Vector3(2, 2, 1), node.Transform.Scale);
        Near(new Vector3(0.5f, 0.5f, 0), node.Transform.Position);

        // An edge handle stretches one side only, and a side never turns inside out.
        var (_, edgeA, edgeB) = rect.Resize(-1, 0, new Vector2(-1.5f, 9));
        Assert.Equal((2f, 1f), (edgeA, edgeB));
        Assert.Equal(0.01f, rect.Resize(1, 0, new Vector2(-3, 0)).FactorA, 5);
    }

    [Fact]
    public void Rect_from_above_uses_x_and_z_and_a_single_point_still_gets_a_grabbable_size()
    {
        var rect = GizmoRect.Fit([new Vector3(1, 2, 3)], Quaternion.Identity, -Vector3.UnitY);
        Assert.Equal(Vector3.UnitX, rect.AxisA);
        Assert.Equal(Vector3.UnitZ, rect.AxisB);
        Assert.Equal(Vector3.UnitY, rect.Normal);
        Assert.Equal(2, rect.Depth, 5);
        Assert.Equal(GizmoRect.MinimumSize, rect.Max.X - rect.Min.X, 5);
    }

    [Fact]
    public void Transform_tool_scales_uniformly_about_the_pivot_and_rotates_then_moves_in_one_placement()
    {
        var a = new Node();
        var b = new Node();
        a.Transform.Position = new(1, 0, 0);
        b.Transform.Position = new(3, 0, 0);
        b.Transform.Scale = new(1, 2, 1);
        Node[] nodes = [a, b];
        var pivot = new Vector3(2, 0, 0);

        var scale = new TransformGesture(nodes, pivot, Vector3.Zero, TransformTool.Scale);
        scale.Apply(1);
        Near(new Vector3(0, 0, 0), a.Transform.Position);
        Near(new Vector3(4, 0, 0), b.Transform.Position);
        Near(new Vector3(2, 4, 2), b.Transform.Scale);
        scale.Apply(0);
        Near(new Vector3(1, 2, 1), b.Transform.Scale);

        var quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        new TransformGesture(nodes, pivot, Vector3.Zero, TransformTool.Move).Place(new Vector3(0, 1, 0), quarter);
        Near(new Vector3(2, 1, 1), a.Transform.Position);
        Near(new Vector3(2, 1, -1), b.Transform.Position);
        Near(Vector3.Transform(Vector3.UnitX, quarter), Vector3.Transform(Vector3.UnitX, a.Transform.Rotation));
    }

    [Fact]
    public void A_plane_move_translates_through_a_rotated_parent_in_world_space()
    {
        var parent = new Node();
        parent.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        parent.Transform.Scale = new(2);
        var child = parent.Add(new Node());
        var start = child.WorldMatrix.Translation;

        new TransformGesture([child], start, Vector3.Zero, TransformTool.Move).Translate(new Vector3(1, 0, 2));

        Near(start + new Vector3(1, 0, 2), child.WorldMatrix.Translation);
    }

    private static void Near(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 1e-3f, $"Expected {expected}, got {actual}");
}
