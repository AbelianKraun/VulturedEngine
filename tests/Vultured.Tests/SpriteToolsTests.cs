using System.Numerics;
using System.Text.Json;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>The 2D editor workflow through the editor's tools, on a project on disk.</summary>
public sealed class SpriteToolsTests : IDisposable
{
    private const string Main = "Main";
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-sprite-tools-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public SpriteToolsTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Tools", demo: false);
        _assets = new ProjectAssets(_project.Assets);
        // Two blocks and a lone pixel.
        Save("sheet.png", 32, 16, (x, y) => x is >= 2 and < 10 && y is >= 3 and < 13 || x is >= 20 and < 30 && y is >= 1 and < 5 || (x, y) == (15, 14));
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    [Fact]
    public async Task The_scene_view_opens_in_2D_when_the_project_says_so()
    {
        Assert.False((await Call("scene_view", new { })).GetProperty("mode2D").GetBoolean());
        await Call("project_configure", new { sceneView2D = true });
        Assert.True((await Call("scene_view", new { })).GetProperty("mode2D").GetBoolean());

        Assert.False((await Call("scene_view", new { mode2D = "Off", snap2D = "Tile", hiddenLayers = new[] { "Default" }, physics2D = true })).GetProperty("mode2D").GetBoolean());
        var view = new SceneViewFile(_project).Read();
        Assert.Equal((false, SceneSnap2D.Tile, true, true), (view.Mode2D, view.Snap2D, view.Physics2D, view.Hides("Default")));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("scene_view", new { lockedLayers = new[] { "Nope" } }));
        Assert.True((await Call("scene_view", new { mode2D = "Project", hiddenLayers = Array.Empty<string>() })).GetProperty("mode2D").GetBoolean());
        Assert.False((await Call("scene_view", new { mode2D = false })).GetProperty("mode2D").GetBoolean());
        Assert.True((await Call("scene_view", new { mode2D = true })).GetProperty("mode2D").GetBoolean());
    }

    [Fact]
    public async Task Slicing_finds_the_islands_and_regions_can_be_named_changed_and_removed()
    {
        var regions = (await Call("sprite_slice", new { asset = "sheet.png", prefix = "part_" })).GetProperty("regions");
        Assert.Equal([("part_0", 2, 3, 8, 10), ("part_1", 20, 1, 10, 4)], Boxes(regions));

        _assets.SetImportSettings("sheet.png", _assets.ImportSettings("sheet.png") with { Sprites = _assets.ImportSettings("sheet.png").Sprites! with { Clips = [SpriteClip.Create("Idle", ["part_1"], 10)] } });
        await Call("sprite_region_set", new { asset = "sheet.png", region = "part_1", rename = "body", pivot = new[] { 0.5, 0 }, borders = new[] { 1, 2, 1, 2 } });
        await Call("sprite_region_set", new { asset = "sheet.png", region = "dot", rectangle = new[] { 15, 14, 1, 1 } });
        await Call("sprite_region_set", new { asset = "sheet.png", region = "part_0", remove = true });

        var sheet = _assets.ReadSprites("sheet.png")!;
        Assert.Equal(["body", "dot"], sheet.Regions.Select(region => region.Name).Order());
        Assert.Equal("body", sheet.Clips![0].Frames[0].Region);
        Assert.Equal((new Vector2(0.5f, 0), new Vector4(1, 2, 1, 2)), (sheet.Find("body")!.Pivot, sheet.Find("body")!.Borders));

        await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("sprite_region_set", new { asset = "sheet.png", region = "body", rectangle = new[] { 30, 0, 8, 8 } }));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("sprite_slice", new { asset = "sheet.png", alphaThreshold = 255 }));
        Assert.Equal(2, _assets.ReadSprites("sheet.png")!.Regions.Count);
        Assert.Equal(8, (await Call("sprite_slice", new { asset = "sheet.png", mode = "Grid", cellWidth = 8, skipEmpty = false })).GetProperty("regions").GetArrayLength());
    }

    [Fact]
    public async Task Several_images_become_an_atlas_of_only_them_and_an_animated_sprite()
    {
        foreach (var name in new[] { "run_1", "run_2", "run_10" }) Save($"Hero/{name}.png", 16, 16, (_, _) => true);

        var id = Changed(await Call("sprite_create", new { scene = Main, images = new[] { "Hero/run_10.png", "Hero/run_1.png", "Hero/run_2.png" }, position = new[] { 2, 3 }, framesPerSecond = 5, loop = "Once" }));

        var node = Node(id);
        var clip = Assert.Single(node.Components!.SpriteAnimator!.Clips);
        Assert.Equal(("run", SpriteLoop.Once, 0.2f), (clip.Name, clip.Loop, clip.Frames[0].Duration));
        Assert.Equal(["run_1", "run_2", "run_10"], clip.Frames.Select(frame => frame.Region));
        Assert.Equal(new Vector3(2, 3, 0), node.Transform.Position);
        var atlas = node.Components.Sprite!.Texture!;
        Assert.Equal(3, _assets.ReadSprites(atlas)!.Regions.Count);

        Save("Hero/portrait.png", 16, 16, (_, _) => true);
        Assert.Contains($"Assets/{atlas}", _assets.ReferencesTo("Hero/run_1.png"));
        Assert.DoesNotContain($"Assets/{atlas}", _assets.ReferencesTo("Hero/portrait.png"));

        // An image keeps its place in the atlas under its new name, and one that is lost is a problem.
        await Call("sprite_region_set", new { asset = atlas, region = "run_1", pivot = new[] { 0.5, 0 } });
        _assets.MoveAsset("Hero/run_1.png", "Hero/step_1.png");
        Assert.Equal(["run_10", "run_2", "step_1"], _assets.ReadSprites(atlas)!.Regions.Select(region => region.Name).Order(StringComparer.Ordinal));
        Assert.Equal(new Vector2(0.5f, 0), _assets.ReadSprites(atlas)!.Find("step_1")!.Pivot);
        Assert.DoesNotContain(_assets.UnreadableAssets(), failure => failure.Asset == atlas);
        File.Delete(Path.Combine(_project.Assets, "Hero", "run_2.png"));
        Assert.Contains("run_2", Assert.Single(_assets.UnreadableAssets(), failure => failure.Asset == atlas).Message);
        _assets.MoveAsset("Hero/step_1.png", "step_1.png");
        Assert.Equal(["run_10"], _assets.ReadSprites(atlas)!.Regions.Select(region => region.Name));
    }

    [Fact]
    public async Task Slicing_joins_boxes_that_meet_and_takes_noisy_alpha()
    {
        // An L of two boxes around a dot, a dot beside it, and a far one.
        Save("joined.png", 80, 80, (x, y) => x is >= 2 and < 4 && y < 40 || y is >= 38 and < 40 && x is >= 2 and < 40 || (x, y) is (20, 10) or (41, 20) or (70, 70));
        var regions = (await Call("sprite_slice", new { asset = "joined.png", prefix = "p", minimumSize = 1, gap = 3 })).GetProperty("regions");
        Assert.Equal([("p0", 2, 0, 40, 40), ("p1", 70, 70, 1, 1)], Boxes(regions));

        // A pixel in every fourth makes 65536 islands. Comparing each with all others took 20 seconds.
        Save("noise.png", 1024, 1024, (x, y) => x % 4 == 0 && y % 4 == 0);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var error = await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("sprite_slice", new { asset = "noise.png" }));
        Assert.Contains("minimumSize", error.Message);
        Assert.Contains("65536 pieces", (await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("sprite_slice", new { asset = "noise.png", minimumSize = 1 }))).Message);
        Assert.Single((await Call("sprite_slice", new { asset = "noise.png", gap = 4 })).GetProperty("regions").EnumerateArray());
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 10);
    }

    [Fact]
    public async Task Clip_frames_are_set_inserted_moved_and_removed_and_sampled()
    {
        await Call("sprite_slice", new { asset = "sheet.png", mode = "Grid", cellWidth = 8, prefix = "f", skipEmpty = false });
        var id = Changed(await Call("sprite_create", new { scene = Main, asset = "sheet.png", regions = new[] { "f0", "f1" }, name = "Walk" }));
        Task<JsonElement> Edit(object arguments) => Call("sprite_clip_edit", arguments);
        await Edit(new { scene = Main, nodeId = id, clip = "Walk", frame = 0, duration = 0.5, @event = "step" });
        await Edit(new { scene = Main, nodeId = id, clip = "Walk", action = "Insert", frame = 2, region = "f3" });
        await Edit(new { scene = Main, nodeId = id, clip = "Walk", action = "Move", frame = 2, to = 1 });
        await Edit(new { scene = Main, nodeId = id, clip = "Walk", action = "Remove", frame = 2 });

        Assert.Equal([("f0", 0.5f, "step"), ("f3", 0.1f, null)], Node(id).Components!.SpriteAnimator!.Clips[0].Frames.Select(frame => (frame.Region, frame.Duration, frame.Event)));
        var sample = await Call("sprite_clip_sample", new { scene = Main, nodeId = id, clip = "Walk", time = 0.55 });
        Assert.Equal((1, "f3"), (sample.GetProperty("frame").GetInt32(), sample.GetProperty("region").GetString()));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Edit(new { scene = Main, nodeId = id, clip = "Walk", frame = 7 }));
    }

    [Fact]
    public async Task Sprites_are_picked_ordered_and_edited_by_their_rectangle()
    {
        Save("box.png", 16, 16, (_, _) => true);
        async Task<string> Add(string name, float x) => Changed(await Call("sprite_create", new { scene = Main, asset = "box.png", name, position = new[] { x, 0 }, pixelsPerUnit = 16 }));
        var (low, high) = (await Add("Low", 0), await Add("High", 0.5f));
        async Task<string[]> Pick(object at) => [.. (await Call("sprite_pick", at)).GetProperty("nodes").EnumerateArray().Select(node => node.GetProperty("name").GetString()!)];

        await Call("sprite_order", new { scene = Main, nodeId = low, move = "Front" });
        Assert.Equal(["Low", "High"], await Pick(new { scene = Main, point = new[] { 0.25, 0 } }));
        await Call("sprite_order", new { scene = Main, nodeId = low, orderInLayer = -4 });
        Assert.Equal(["High", "Low"], await Pick(new { scene = Main, point = new[] { 0.25, 0 } }));
        Assert.Equal(["High"], await Pick(new { scene = Main, rectangle = new[] { 0.8, -2, 3, 2 } }));
        Assert.Empty(await Pick(new { scene = Main, rectangle = new[] { 0.1, -0.1, 0.2, 0.1 } }));
        await Call("scene_view", new { lockedLayers = new[] { "Default" } });
        Assert.Empty(await Pick(new { scene = Main, point = new[] { 0.25, 0 } }));

        await Call("sprite_rect", new { scene = Main, nodeId = high, handle = "Right", to = new[] { 2.96, 0 }, snap = "Tile" });
        Assert.Equal((3f, 1.5f), (Node(high).Transform.Scale.X, Node(high).Transform.Position.X));
        await Call("sprite_rect", new { scene = Main, nodeId = high, pivot = new[] { 0, 0 } });
        Assert.Equal(new Vector3(0, -0.5f, 0), Node(high).Transform.Position);
        await Call("sprite_rect", new { scene = Main, nodeId = low, position = new[] { 1.03, 2 }, snap = "Pixel", rotate = 90 });
        Assert.Equal(1, Node(low).Transform.Position.X, 4);
        Assert.Equal(1, Vector3.Transform(Vector3.UnitX, Node(low).Transform.Rotation).Y, 4);
    }

    [Fact]
    public async Task Points_of_an_outline_are_moved_inserted_deleted_and_checked()
    {
        var id = Changed(await Call("node_add", new { scene = Main, name = "Body" }));
        await Call("component_set", new { scene = Main, nodeId = id, component = "rigidBody2D", settings = new { colliders = new[] { new { shape = "Polygon", points = new[] { new { x = 0, y = 0 }, new { x = 2, y = 0 }, new { x = 0, y = 2 } } } } } });
        await Call("component_set", new { scene = Main, nodeId = id, component = "light2D", settings = new { type = "Freeform" } });
        Task<JsonElement> Edit(object arguments) => Call("outline_2d_edit", arguments);

        await Edit(new { scene = Main, nodeId = id, component = "rigidBody2D", action = "Insert", index = 2, point = new[] { 2, 2 } });
        await Edit(new { scene = Main, nodeId = id, component = "rigidBody2D", index = 0, point = new[] { -1, 0 } });
        Assert.Equal([new(-1, 0), new(2, 0), new(2, 2), new(0, 2)], Node(id).Components!.RigidBody2D!.Colliders[0].Outline);
        await Edit(new { scene = Main, nodeId = id, component = "rigidBody2D", action = "Delete", index = 3 });
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Edit(new { scene = Main, nodeId = id, component = "rigidBody2D", action = "Delete", index = 0 }));
        Assert.Equal(3, Node(id).Components!.RigidBody2D!.Colliders[0].Outline.Length);

        await Edit(new { scene = Main, nodeId = id, component = "light2D", action = "Set", points = new[] { new[] { 0, 0 }, new[] { 4, 0 }, new[] { 0, 4 } } });
        Assert.Equal(new Vector2(4, 0), Node(id).Components!.Light2D!.Points[1]);
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Edit(new { scene = Main, nodeId = id, component = "shadowCaster2D", index = 0, point = new[] { 0, 0 } }));
    }

    /// <summary>The importer moves the regions apart in a new texture, so those of the import are not places in the file.</summary>
    [Fact]
    public void A_grid_that_is_packed_again_becomes_regions_of_the_file()
    {
        var grid = new SpriteImport { CellWidth = 16, CellHeight = 16, SkipEmpty = false, Extrude = 1, Padding = 2 };
        _assets.SetImportSettings("sheet.png", _assets.ImportSettings("sheet.png") with { Sprites = grid });
        Assert.NotEqual(0, _assets.ReadSprites("sheet.png")!.Regions[0].X);

        var regions = SpriteSlicer.Regions(_assets, "sheet.png", grid);
        Assert.Equal([(0, 0), (16, 0)], regions.Select(region => (region.X, region.Y)));
        _assets.SetImportSettings("sheet.png", _assets.ImportSettings("sheet.png") with { Sprites = grid with { Regions = regions } });
        Assert.Equal(2, _assets.ReadSprites("sheet.png")!.Regions.Count);

        // The draft counts, saved or not.
        Assert.Equal(8, SpriteSlicer.Regions(_assets, "sheet.png", new() { CellWidth = 8, CellHeight = 8, SkipEmpty = false }).Length);
        Assert.Empty(SpriteSlicer.Regions(_assets, "sheet.png", null));
    }

    [Fact]
    public void Reading_the_regions_of_an_image_leaves_its_pixels_on_disk()
    {
        Save("large.png", 1024, 1024, (_, _) => true);
        _assets.SetImportSettings("large.png", _assets.ImportSettings("large.png") with { Lossless = true, Sprites = new() { CellWidth = 512, CellHeight = 512 } });
        Assert.Equal(4, _assets.ReadSprites("large.png")!.Regions.Count);

        var before = GC.GetAllocatedBytesForCurrentThread();
        _ = _assets.ReadSprites("large.png");
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1 << 20);
    }

    [Fact]
    public void Slicing_changes_a_draft_only_where_it_cuts_and_several_regions_only_where_they_were_edited()
    {
        var draft = new SpriteImport { CellWidth = 8, CellHeight = 8, Extrude = 3, Clips = [SpriteClip.Create("Idle", ["old", "kept"], 10)] };
        var cut = SpriteSlicer.WithRegions(draft, [new("new", 0, 0, 8, 8), new("kept", 8, 0, 8, 8)], new Dictionary<string, string> { ["old"] = "new" });
        Assert.Equal((3, 2), (cut.Extrude, cut.Regions!.Length));
        Assert.Equal(["new", "kept"], cut.Clips![0].Frames.Select(frame => frame.Region));

        Assert.Equal(new Vector2(0.9f, 0), SpriteSlicer.Edited(new Vector2(0.9f, 0.5f), new(0.1f, 0.5f), new(0.1f, 0)));
        Assert.Equal(new Vector4(1, 2, 7, 4), SpriteSlicer.Edited(new Vector4(1, 2, 3, 4), new(5, 5, 5, 5), new(5, 5, 7, 5)));
    }

    private void Save(string name, int width, int height, Func<int, int, bool> opaque)
    {
        var file = Path.Combine(_project.Assets, name);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        PngEncoder.Save(file, width, height, [.. Enumerable.Range(0, width * height).SelectMany(at => new byte[] { 255, 255, 255, opaque(at % width, at / width) ? (byte)255 : (byte)0 })]);
    }

    private static IEnumerable<(string, int, int, int, int)> Boxes(JsonElement regions) => regions.EnumerateArray().Select(region =>
        (region.GetProperty("name").GetString()!, region.GetProperty("x").GetInt32(), region.GetProperty("y").GetInt32(), region.GetProperty("width").GetInt32(), region.GetProperty("height").GetInt32()));

    private static string Changed(JsonElement result) => result.GetProperty("changed").GetProperty("id").GetString()!;
    private Node Node(string id) => SceneEditing.Find(_project.Load(Main).Scene, Guid.Parse(id));

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);
}
