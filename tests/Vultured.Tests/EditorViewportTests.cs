using System.Numerics;
using Vultured.Editor;

namespace Vultured.Tests;

public class EditorViewportTests
{
    [Fact]
    public void Selection_supports_replace_add_toggle_and_prune()
    {
        var selection = new EditorSelection();
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var c = Guid.NewGuid();

        selection.Replace(a);
        selection.Apply([b, c], SelectionMode.Add);
        Assert.Equal(c, selection.Active);
        selection.Apply([c], SelectionMode.Toggle);
        selection.Retain(new HashSet<Guid> { b });

        Assert.Equal([b], selection.Ids);
        Assert.Equal(b, selection.Active);
        selection.Replace();
        Assert.Null(selection.Active);
    }

    [Fact]
    public void World_move_transforms_a_selected_subtree_once_through_rotated_scaled_parent()
    {
        var parent = new Node();
        parent.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        parent.Transform.Scale = new(2, 3, 4);
        var child = parent.Add(new Node());
        var grandchild = child.Add(new Node());
        grandchild.Transform.Position = Vector3.UnitZ;
        var startChild = child.WorldMatrix.Translation;
        var startGrandchild = grandchild.WorldMatrix.Translation;

        var roots = EditorSelection.Roots([child, grandchild], new HashSet<Guid> { child.Id, grandchild.Id }).ToArray();
        var gesture = new TransformGesture(roots, startChild, Vector3.UnitX, TransformTool.Move);
        gesture.Apply(1);
        gesture.Apply(2);

        Near(startChild + 2 * Vector3.UnitX, child.WorldMatrix.Translation);
        Near(startGrandchild + 2 * Vector3.UnitX, grandchild.WorldMatrix.Translation);
        Assert.Equal(Vector3.UnitZ, grandchild.Transform.Position);
        gesture.Apply(0);
        Assert.Equal(Vector3.Zero, child.Transform.Position);
    }

    [Fact]
    public void The_gizmo_pivot_follows_a_drag_before_it_commits()
    {
        var scene = new Scene();
        var light = scene.Root.Add(new Node("Light") { Components = new() { PointLight = new() } });
        light.Transform.Position = new(1, 2, 3);
        var start = light.WorldMatrix.Translation;
        var before = SceneEditState.Capture(scene, [light]);
        var history = new EditHistory(scene);
        var gesture = new TransformGesture([light], start, Vector3.UnitX, TransformTool.Move);

        gesture.Apply(1.5f);
        Near(light.WorldMatrix.Translation, gesture.CurrentPivot);
        gesture.Translate(new(0, 0, -2));
        Near(light.WorldMatrix.Translation, gesture.CurrentPivot);
        gesture.Place(Vector3.UnitY, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1));
        Near(light.WorldMatrix.Translation, gesture.CurrentPivot);
        gesture.Stretch(Vector3.Zero, Vector3.UnitX, 2, Vector3.UnitY, 3);
        Near(light.WorldMatrix.Translation, gesture.CurrentPivot);
        Assert.False(history.CanUndo);

        gesture.Apply(0);
        Near(start, gesture.CurrentPivot);
        gesture.Apply(2);
        Assert.True(history.Record("Move Light", before, SceneEditState.Capture(scene, [light])));
        Assert.True(history.CanUndo);
    }

    [Fact]
    public void Group_rotation_changes_positions_and_orientations_about_the_shared_pivot()
    {
        var a = new Node();
        var b = new Node();
        a.Transform.Position = -Vector3.UnitX;
        b.Transform.Position = Vector3.UnitX;
        Node[] nodes = [a, b];
        var gesture = new TransformGesture(nodes, TransformGesture.Pivot(nodes), Vector3.UnitZ, TransformTool.Rotate);
        var angle = TransformGesture.SignedAngle(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
        gesture.Apply(TransformGesture.Snap(angle + 0.1f, MathF.PI / 6));

        Near(-Vector3.UnitY, a.Transform.Position);
        Near(Vector3.UnitY, b.Transform.Position);
        Near(Vector3.UnitY, Vector3.Transform(Vector3.UnitX, a.Transform.Rotation));
    }

    [Fact]
    public void Local_scale_stretches_the_active_axis_and_preserves_a_negative_scale()
    {
        var node = new Node();
        node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        node.Transform.Scale = new(-2, 3, 4);
        var axis = Vector3.Transform(Vector3.UnitX, TransformGesture.WorldRotation(node));
        var gesture = new TransformGesture([node], Vector3.Zero, axis, TransformTool.Scale);

        gesture.Apply(0.5f);

        Near(new(-3, 3, 4), node.Transform.Scale);
        Near(Vector3.Zero, node.Transform.Position);
    }

    [Fact]
    public void A_group_drag_serializes_one_undo_step_and_redo_restores_both_objects()
    {
        var scene = new Scene();
        var a = scene.Root.Add(new Node());
        var b = scene.Root.Add(new Node());
        var before = SceneEditState.Capture(scene, [a, b]);
        var history = new EditHistory(scene);
        var gesture = new TransformGesture([a, b], Vector3.Zero, Vector3.UnitX, TransformTool.Move);
        gesture.Apply(1);
        gesture.Apply(2);
        Assert.True(history.Record("Move 2 objects", before, SceneEditState.Capture(scene, [a, b])));

        history.Jump(0, scene, json => scene = Workspace.Decode(json));
        Assert.All(scene.Root.Children, node => Assert.Equal(Vector3.Zero, node.Transform.Position));
        Assert.False(history.CanUndo);
        history.Jump(1, scene, json => scene = Workspace.Decode(json));
        Assert.All(scene.Root.Children, node => Assert.Equal(2 * Vector3.UnitX, node.Transform.Position));
    }

    [Theory]
    [InlineData(ProjectionMode.Perspective)]
    [InlineData(ProjectionMode.Orthographic)]
    public void Marquee_intersects_projected_bounds_and_clips_at_near_and_far(ProjectionMode projection)
    {
        var camera = new Camera { Position = Vector3.Zero, Projection = projection, Near = 1, Far = 10, OrthographicSize = 2 };
        var local = Aabb.FromCenterExtents(Vector3.Zero, new Vector3(0.75f));
        var size = new Vector2(100, 100);
        var min = new Vector2(45, 45);
        var max = new Vector2(55, 55);

        Assert.True(ViewportSelection.Intersects(camera, size, min, max, local, Matrix4x4.CreateTranslation(0, 0, -1)));
        Assert.False(ViewportSelection.Intersects(camera, size, min, max, local, Matrix4x4.CreateTranslation(3, 0, -2)));
        Assert.False(ViewportSelection.Intersects(camera, size, min, max, local, Matrix4x4.CreateTranslation(0, 0, 2)));
        Assert.False(ViewportSelection.Intersects(camera, size, min, max, local, Matrix4x4.CreateTranslation(0, 0, -11)));
    }

    [Fact]
    public void Top_view_projects_and_picks_with_the_same_exact_camera_basis()
    {
        var camera = new Camera { Position = new(5, 6, 8) };
        SceneViewPose.Align(camera, Vector3.UnitY, Vector3.Zero);
        Assert.Equal(ProjectionMode.Orthographic, camera.Projection);
        Assert.Equal(-Vector3.UnitY, camera.Forward);
        Assert.Equal(-Vector3.UnitZ, camera.Up);
        var point = new Vector3(2, 0, 3);
        var screenSize = new Vector2(800, 600);
        var pixel = camera.WorldToScreenPoint(point, screenSize);
        var ray = camera.ScreenPointToRay(pixel.Position, screenSize);
        Assert.Equal(-Vector3.UnitY, ray.Direction);
        Near(point, ray.GetPoint(ray.Origin.Y));

        var restored = new Camera();
        SceneViewPose.Read(camera).Apply(restored);
        Assert.Equal(camera.ViewProjection(screenSize), restored.ViewProjection(screenSize));
    }

    [Fact]
    public void A_rolled_camera_is_leveled_unless_its_roll_is_asked_for()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Camera") { Components = new() { Camera = new() { Main = true } } });
        node.Transform.Rotation = Camera.Orientation(0.6f, -0.4f) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        var game = scene.MainCamera;
        var copy = new Camera();
        Assert.True(MathF.Abs(game.Right.Y) > 0.1f);

        SceneViewPose.Read(game, roll: true).Apply(copy);
        Near(game.Forward, copy.Forward);
        Near(game.Up, copy.Up);

        SceneViewPose.Read(game).Apply(copy);
        Near(game.Forward, copy.Forward);
        Assert.Equal(0, copy.Right.Y, 6);

        // The same along an axis.
        node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        SceneViewPose.Read(game).Apply(copy);
        Near(game.Forward, copy.Forward);
        Near(Vector3.UnitY, copy.Up);

        // Straight down, yaw and pitch cannot say which way is up.
        SceneViewPose.Align(copy, Vector3.UnitY, Vector3.Zero);
        copy.ViewBasis = (-Vector3.UnitY, Vector3.UnitX);
        Assert.Equal(Vector3.UnitX, SceneViewPose.Read(copy).Up);
    }

    [Fact]
    public void A_bookmark_from_before_the_up_direction_was_saved_still_opens_the_axis_view()
    {
        var camera = new Camera();
        SceneViewPose.Align(camera, Vector3.UnitY, Vector3.Zero);
        var saved = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(SceneViewPose.Read(camera), Workspace.Json))!.AsObject();
        Assert.True(saved.Remove("up"));

        var restored = new Camera();
        System.Text.Json.JsonSerializer.Deserialize<SceneViewPose>(saved.ToJsonString(), Workspace.Json)!.Apply(restored);

        Assert.Equal(-Vector3.UnitY, restored.Forward);
        Near(-Vector3.UnitZ, restored.Up);

        // One that is a little off an axis is a view by yaw and pitch.
        saved["axis"] = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(new Vector3(0, 0.8f, 0.6f), Workspace.Json));
        System.Text.Json.JsonSerializer.Deserialize<SceneViewPose>(saved.ToJsonString(), Workspace.Json)!.Apply(restored);
        Assert.Null(restored.ViewBasis);
    }

    [Theory]
    [InlineData("[null, nu")]
    [InlineData("[null]")]
    public void Saving_a_bookmark_replaces_a_damaged_file(string damaged)
    {
        var path = Directory.CreateTempSubdirectory("vultured-bookmarks-").FullName;
        try
        {
            var project = new Workspace(path);
            project.Initialize("Views", demo: false);
            var file = Path.Combine(path, ".editor-views", "Main.json");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, damaged);
            Assert.ThrowsAny<Exception>(() => SceneViewBookmarks.Read(project, "Main"));

            var bookmark = new SceneViewBookmark(SceneViewPose.Read(new Camera()), Vector3.One);
            SceneViewBookmarks.Update(project, "Main", 2, bookmark);

            var slots = SceneViewBookmarks.Read(project, "Main");
            Assert.Equal(bookmark, slots[2]);
            Assert.Single(slots, slot => slot is not null);
        }
        finally { Directory.Delete(path, recursive: true); }
    }

    [Fact]
    public void Orthographic_tiles_and_shadow_slices_keep_the_same_width_at_every_depth()
    {
        var camera = new Camera { Projection = ProjectionMode.Orthographic, OrthographicSize = 10 };
        const float aspect = 2;
        var view = new ClusterView(MathF.Tan(camera.FieldOfView / 2), aspect, camera.Near, camera.Far, camera.OrthographicSize);
        var (near, _) = LightClusters.Bounds(0, 0, 0, view);
        var (far, _) = LightClusters.Bounds(0, 0, LightClusters.Slices - 1, view);
        Assert.Equal(-20, near.X);
        Assert.Equal(near.X, far.X);
        Assert.Equal(near.Y, far.Y);
        var ranges = new ClusterRange[LightClusters.Count];
        var indices = new uint[1024];
        var lights = new ViewSphere[] { new(new Vector3(-15, 5, -2), 0.1f) };
        new ClusterAssigner().Assign(view, lights, ranges, indices);
        var tile = LightClusters.Index(2, 2, LightClusters.SliceOf(2, camera.Near, camera.Far));
        Assert.Equal(1u, ranges[tile].Count);

        Span<Vector3> corners = stackalloc Vector3[8];
        ShadowCascades.SliceCorners(camera, aspect, 1, 10, corners);
        Assert.Equal(40, Vector3.Distance(corners[0], corners[1]));
        Assert.Equal(40, Vector3.Distance(corners[4], corners[5]));
    }

    [Fact]
    public void Group_clipboard_remaps_references_between_selected_subtrees()
    {
        var scene = new Scene();
        var a = scene.Root.Add(new Node("A"));
        var b = scene.Root.Add(new Node("B"));
        a.Components = new() { Joint = new() { BodyB = b.Id.ToString() } };

        var copies = NodeClipboard.Duplicate(scene, [a, b]);

        Assert.Equal(["A", "A (1)", "B", "B (1)"], scene.Root.Children.Select(node => node.Name));
        Assert.NotEqual(b.Id, copies[1].Id);
        Assert.Equal(copies[1].Id.ToString(), copies[0].Components!.Joint!.BodyB);
    }

    private static void Near(Vector3 expected, Vector3 actual) =>
        Assert.True(Vector3.Distance(expected, actual) < 0.0001f, $"Expected {expected}, got {actual}");
}
