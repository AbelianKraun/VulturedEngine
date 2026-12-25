using System.Numerics;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>The 2D mode of the scene view and what its Rect tool, its picking and the sorting commands do to sprites.</summary>
public sealed class SceneView2DTests
{
    private static readonly Vector2 View = new(800, 600);

    [Theory]
    [InlineData(16)]
    [InlineData(100)]
    public void Zoom_steps_keep_the_point_under_the_cursor_and_whole_pixels(float pixelsPerUnit)
    {
        var camera = new Camera { Position = new(3, 4, 7) };
        SceneView2D.Enter(camera, new(1.3f, -2.1f, 0));
        SceneView2D.SetZoom(camera, View, 1, pixelsPerUnit);
        SceneView2D.Align(camera, View);
        var cursor = new Vector2(620, 140);

        foreach (var zoom in new[] { 2f, 3f, 4f, 5f })
        {
            var under = SceneView2D.Point(camera, cursor, View);
            SceneView2D.ZoomAt(camera, View, cursor, 1, pixelsPerUnit);

            Assert.True(SceneView2D.Shows(camera));
            Assert.Equal(zoom, SceneView2D.Zoom(camera, View.Y, pixelsPerUnit), 3);
            Assert.True((SceneView2D.Point(camera, cursor, View) - under).Length() <= 1 / (zoom * pixelsPerUnit));
            var origin = -camera.Position.X * zoom * pixelsPerUnit + View.X / 2;
            Assert.Equal(MathF.Round(origin), origin, 0.01f);
        }
    }

    [Fact]
    public void Framing_picks_the_closest_step_that_holds_the_bounds()
    {
        var camera = new Camera();
        SceneView2D.Enter(camera, Vector3.Zero);
        SceneView2D.Frame(camera, new Aabb(new(10, 0, 0), new(14, 4, 80)), View, 16);

        Assert.Equal(6, SceneView2D.Zoom(camera, View.Y, 16), 3);
        Assert.Equal(12, camera.Position.X, 0.1f);
        Assert.True(camera.Position.Z > 80);
    }

    [Fact]
    public void The_scene_gives_the_pixel_and_tile_grids()
    {
        var scene = new Scene();
        foreach (var name in new[] { "A", "B" }) scene.CreateSprite(name, Vector3.Zero, new() { Texture = "a.png", PixelsPerUnit = 16 });
        scene.CreateSprite("Large", Vector3.Zero, new() { Texture = "a.png", PixelsPerUnit = 32 });
        var pixels = SceneView2D.Grid(scene, null, SceneSnap2D.Pixel, SceneView2D.PixelsPerUnit(scene))!.Value;
        Assert.Equal(new Vector2(0.0625f, 1.125f), pixels.Snap(new(0.07f, 1.1f)));

        Assert.Equal(Vector2.One, SceneView2D.Grid(scene, null, SceneSnap2D.Tile, 16)!.Value.Step);
        var map = scene.Root.Add(new Node("Map") { Components = new() { Tilemap = new() { CellSize = new(2, 0.5f) } } });
        map.Transform.Position = new(0.25f, 0, 0);
        Assert.Equal(new Vector2(4.25f, 1), SceneView2D.Grid(scene, null, SceneSnap2D.Tile, 16)!.Value.Snap(new(4, 0.9f)));
        Assert.Null(SceneView2D.Grid(scene, null, SceneSnap2D.None, 16));

        var group = scene.Root.Add(new Node("Group"));
        group.Add(map);
        Assert.NotNull(SceneView2D.Tiles(scene, null));
        group.Visible = false;
        Assert.Null(SceneView2D.Tiles(scene, null));
    }

    [Fact]
    public void Asking_for_the_pixels_per_unit_in_every_frame_makes_no_garbage_per_node()
    {
        var scene = new Scene();
        for (var index = 0; index < 2000; index++) scene.CreateSprite("Tile", Vector3.Zero, new() { Texture = "a.png", PixelsPerUnit = index % 3 == 0 ? 32 : 16 });
        Assert.Equal(16, SceneView2D.PixelsPerUnit(scene));

        var before = GC.GetAllocatedBytesForCurrentThread();
        _ = SceneView2D.PixelsPerUnit(scene);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 2000);
    }

    [Fact]
    public void Clicking_again_goes_to_the_sprite_below_and_starts_over()
    {
        var scene = new Scene { SortingLayers = new(["Back", "Default"]) };
        var back = scene.CreateSprite("Back", new(0, 0, 5), new() { SortingLayer = "Back", OrderInLayer = 9 });
        var low = scene.CreateSprite("Low", Vector3.Zero, new());
        var high = scene.CreateSprite("High", Vector3.Zero, new() { OrderInLayer = 1 });
        var camera = new Camera { Position = new(0, 0, 50) };
        camera.LookAt(Vector3.Zero);
        var ray = new Ray(new(0, 0, 50), -Vector3.UnitZ);

        Assert.Equal([high, low, back], SpriteEditing.PickAll(scene, camera, ray, 100));
        Assert.Equal([back], SpriteEditing.PickAll(scene, camera, ray, 100, skip: layer => layer == "Default"));
    }

    [Fact]
    public void Dragging_a_side_scales_a_simple_sprite_and_sizes_a_sliced_one_with_the_other_side_in_place()
    {
        var scene = new Scene();
        var simple = scene.CreateSprite("Simple", new(1, 0, 3), new() { Pivot = Vector2.Zero });
        var gesture = new SpriteGesture(simple, (Vector2.Zero, new(2, 1)));
        gesture.Resize(-1, 0, new(-1, 0));
        Assert.Equal(new Vector3(2, 1, 1), simple.Transform.Scale);
        Assert.Equal(new Vector3(-1, 0, 3), simple.Transform.Position);

        gesture.Cancel();
        Assert.Equal((Vector3.One, new Vector3(1, 0, 3)), (simple.Transform.Scale, simple.Transform.Position));

        var sliced = scene.CreateSprite("Sliced", Vector3.Zero, new() { Mode = SpriteDrawMode.Sliced, Size = new(2, 2) });
        new SpriteGesture(sliced, (-Vector2.One, new(2, 2))).Resize(1, 1, new(3, 2));
        Assert.Equal((new Vector2(4, 3), Vector3.One), (sliced.Components!.Sprite!.Size, sliced.Transform.Scale));
        Assert.Equal(new Vector3(1, 0.5f, 0), sliced.Transform.Position);
    }

    [Fact]
    public void Moving_the_pivot_leaves_the_picture_the_children_and_the_collider_where_they_are()
    {
        var scene = new Scene();
        var node = scene.CreateSprite("Hero", new(5, 5, 0), new());
        node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        node.Transform.Scale = new(2, 2, 1);
        node.Components = node.Components! with { RigidBody2D = new() { Colliders = [new() { Offset = new(0.1f, 0) }] } };
        var child = node.Add(new Node("Hat"));
        child.Transform.Position = new(0, 0.5f, 0);
        var hat = child.WorldMatrix.Translation;
        var corner = Vector3.Transform(new(-0.5f, -0.5f, 0), node.WorldMatrix);
        var collider = Vector3.Transform(new(0.1f, 0, 0), node.WorldMatrix);

        new SpriteGesture(node, (new(-0.5f), Vector2.One)).SetPivot(Vector2.Zero);

        Assert.Equal(Vector2.Zero, node.Components.Sprite!.Pivot);
        Near(corner, node.WorldMatrix.Translation);
        Near(hat, child.WorldMatrix.Translation);
        Near(collider, Vector3.Transform(new(node.Components.RigidBody2D!.Colliders[0].Offset, 0), node.WorldMatrix));

        static void Near(Vector3 expected, Vector3 actual) => Assert.True((expected - actual).Length() < 0.0001f, $"{expected} is not {actual}");
    }

    [Fact]
    public void Order_commands_pass_the_neighbours_of_the_layer_and_keep_the_group_together()
    {
        var scene = new Scene();
        var nodes = Enumerable.Range(0, 4).Select(index => scene.CreateSprite($"S{index}", Vector3.Zero, new() { OrderInLayer = (short)index })).ToArray();
        string Order() => string.Concat(SpriteEditing.Drawn(scene, new Camera { Position = new(0, 0, 10) }, _ => (Vector2.Zero, Vector2.Zero)).Select(item => item.Node.Name[1..]));

        SpriteOrder.Move(scene, [nodes[1]], SpriteOrderMove.Forward);
        Assert.Equal("0213", Order());
        SpriteOrder.Move(scene, [nodes[0], nodes[2]], SpriteOrderMove.Front);
        Assert.Equal("1302", Order());
        SpriteOrder.Move(scene, [nodes[2]], SpriteOrderMove.Back);
        Assert.Equal("2130", Order());
        Assert.Empty(SpriteOrder.Move(scene, [nodes[2]], SpriteOrderMove.Backward));
    }

    [Fact]
    public void A_clip_answers_which_frame_it_shows_and_a_dragged_edge_sets_a_duration()
    {
        var clip = SpriteClip.Create("Walk", ["a", "b", "c"], 10, SpriteLoop.PingPong);
        Assert.Equal([0, 1, 2, 1, 0], new[] { 0.05f, 0.15f, 0.25f, 0.35f, 0.45f }.Select(time => SpriteClipEditing.At(clip, time)));
        Assert.Equal(2, SpriteClipEditing.At(clip with { Loop = SpriteLoop.Once }, 9));

        clip = SpriteClipEditing.DragEdge(clip, 1, 0.35f);
        Assert.Equal([0.1f, 0.25f, 0.1f], clip.Frames.Select(frame => frame.Duration));
        Assert.Equal(["b", "c", "a"], SpriteClipEditing.Move(clip, 0, 2).Frames.Select(frame => frame.Region));
    }

    [Fact]
    public void Region_edges_drag_inside_the_image_and_never_cross()
    {
        var region = new SpriteRegion("r", 4, 4, 8, 8) { Borders = new(3, 0, 3, 0) };
        Assert.Equal((4, 4, 12, 12), Box(SpriteSlicer.Drag(region, 1, 1, (99, 99), 16, 16)));
        Assert.Equal((11, 4, 1, 8), Box(SpriteSlicer.Drag(region, -1, 0, (40, 0), 16, 16)));
        Assert.Equal((8, 0, 8, 8), Box(SpriteSlicer.Drag(region, 0, 0, (50, -50), 16, 16)));
        var narrow = SpriteSlicer.Drag(region, 1, 0, (8, 0), 16, 16);
        Assert.True(narrow.Borders.X + narrow.Borders.Z <= narrow.Width);

        static (int, int, int, int) Box(SpriteRegion region) => (region.X, region.Y, region.Width, region.Height);
    }
}
