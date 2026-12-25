using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

public sealed class TerrainToolsTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-terrain-tools-").FullName;
    private readonly Workspace _project;

    public TerrainToolsTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Terrain", demo: false);
        _project.CreateScene("Hill", demo: false);
        foreach (var name in new[] { "Brick.png", "BrickNormal.png", "BrickHeight.png" })
            PngEncoder.Save(Path.Combine(_project.Assets, name), 1, 1, [128, 128, 255, 255]);
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private async Task<JsonElement> Call(string tool, object args) =>
        JsonSerializer.SerializeToElement(await new EditorTools(_project).Execute(tool, JsonSerializer.SerializeToElement(args), default), Workspace.Json);

    private Task Create() => Call("terrain_set", new { scene = "Hill", settings = new { size = 64, height = 0, samples = 65, options = new { chunkCells = 32 } } });

    private async Task<string[]> Names() =>
        [.. (await Call("terrain_layers", new { scene = "Hill" })).GetProperty("layers").EnumerateArray().Select(layer => layer.GetProperty("name").GetString()!)];

    [Fact]
    public async Task Layers_are_added_painted_moved_replaced_and_removed()
    {
        await Create();
        await Call("terrain_layer_add", new { scene = "Hill", layer = new { name = "Brick", texture = "Brick.png", normalMap = "BrickNormal.png", heightMap = "BrickHeight.png", triplanar = true } });
        await Call("terrain_paint", new { scene = "Hill", layer = 4, center = new[] { 10, 10 }, radius = 6, strength = 1, falloff = 0 });
        var weight = Assert.Single((await Call("terrain_sample", new { scene = "Hill", x = 10, z = 10 })).GetProperty("weights").EnumerateArray());
        Assert.Equal((4, "Brick", 1f), (weight.GetProperty("layer").GetInt32(), weight.GetProperty("name").GetString(), weight.GetProperty("weight").GetSingle()));

        await Call("terrain_layer_move", new { scene = "Hill", index = 4, to = 0 });
        Assert.Equal(["Brick", "Grass", "Dirt", "Rock", "Snow"], await Names());
        weight = Assert.Single((await Call("terrain_sample", new { scene = "Hill", x = 10, z = 10 })).GetProperty("weights").EnumerateArray());
        Assert.Equal("Brick", weight.GetProperty("name").GetString());

        await Call("terrain_layer_replace", new { scene = "Hill", index = 0, layer = new { name = "Slate", tint = new { x = 0.3, y = 0.3, z = 0.4 } } });
        var first = (await Call("terrain_layers", new { scene = "Hill" })).GetProperty("layers")[0];
        Assert.Equal("Slate", first.GetProperty("name").GetString());
        Assert.InRange(first.GetProperty("coverage").GetSingle(), 0.02f, 0.04f); // A circle of 6 m on 64 x 64 m.

        await Call("terrain_layer_remove", new { scene = "Hill", index = 0 });
        Assert.Equal(["Grass", "Dirt", "Rock", "Snow"], await Names());
        Assert.Empty(_project.Load("Hill").Scene.Landscape!.Brushes ?? []);
    }

    [Fact]
    public async Task Holes_are_cut_and_filled()
    {
        await Create();
        var cut = (await Call("terrain_hole", new { scene = "Hill", center = new[] { 0, 0 }, radius = 3, square = true })).GetProperty("changed");
        Assert.Equal(36, cut.GetProperty("cells").GetInt32());
        Assert.False((await Call("terrain_sample", new { scene = "Hill", x = 1, z = 1 })).GetProperty("ground").GetBoolean());
        cut = (await Call("terrain_hole", new { scene = "Hill", center = new[] { 0, 0 }, radius = 4, fill = true, square = true })).GetProperty("changed");
        Assert.Equal(0, cut.GetProperty("cells").GetInt32());
        Assert.True((await Call("terrain_sample", new { scene = "Hill", x = 1, z = 1 })).GetProperty("ground").GetBoolean());
    }

    [Fact]
    public async Task Wrong_layers_and_holes_change_nothing()
    {
        await Create();
        var before = _project.Load("Hill").Revision;
        foreach (var (tool, args) in new (string, object)[]
        {
            ("terrain_layer_add", new { scene = "Hill", layer = new { colour = "red" } }),
            ("terrain_layer_add", new { scene = "Hill", layer = new { texture = "Missing.png" } }),
            ("terrain_layer_move", new { scene = "Hill", index = 0, to = 9 }),
            ("terrain_paint", new { scene = "Hill", layer = 4, center = new[] { 0, 0 }, radius = 3 }),
            ("terrain_hole", new { scene = "Hill", center = new[] { 0, 0 }, radius = 0 }),
            ("terrain_hole", new { scene = "Hill", center = new[] { 0, 0, 0 }, radius = 2 }),
        })
            await Assert.ThrowsAnyAsync<Exception>(() => Call(tool, args));
        for (var i = 0; i < 12; i++) await Call("terrain_layer_add", new { scene = "Hill", layer = new { name = $"Layer {i}" } });
        await Assert.ThrowsAnyAsync<Exception>(() => Call("terrain_layer_add", new { scene = "Hill", layer = new { name = "One too many" } }));
        Assert.Equal(16, (await Names()).Length);
        Assert.NotEqual(before, _project.Load("Hill").Revision);
    }

    [Fact]
    public async Task The_ground_is_sculpted_read_written_and_reset()
    {
        await Create();
        await Call("terrain_set", new { scene = "Hill", settings = new { baseHeight = 0 } });
        var done = (await Call("terrain_sculpt", new { scene = "Hill", mode = "Raise", center = new[] { 10, 0 }, radius = 5, amount = 3, curve = "Dome" })).GetProperty("changed");
        Assert.Equal(3, done.GetProperty("terrain").GetProperty("max").GetSingle());
        Assert.InRange(done.GetProperty("samples")[2].GetInt32(), 9, 11);
        Assert.Equal(3, (await Call("terrain_sample", new { scene = "Hill", x = 10, z = 0 })).GetProperty("height").GetSingle());
        await Call("terrain_sculpt", new { scene = "Hill", mode = "Ramp", center = new[] { -20, 0 }, end = new[] { 0, 0 }, endHeight = 2, radius = 3, falloff = 0 });
        Assert.Equal(1, (await Call("terrain_sample", new { scene = "Hill", x = -10, z = 0 })).GetProperty("height").GetSingle(), 0.001f);

        await Call("terrain_heights_set", new { scene = "Hill", samples = new[] { 2, 3, 2, 1 }, heights = new[] { 1.5, -2 } });
        var read = await Call("terrain_heights_get", new { scene = "Hill", samples = new[] { 1, 3, 4, 1 } });
        Assert.Equal([0, 1.5f, -2, 0], read.GetProperty("heights").EnumerateArray().Select(height => height.GetSingle()));
        Assert.Equal(-2, read.GetProperty("min").GetSingle());
        Assert.Equal([31, 31, 3, 3], (await Call("terrain_heights_get", new { scene = "Hill", center = new[] { 0, 0 }, radius = 1 })).GetProperty("samples").EnumerateArray().Select(value => value.GetInt32()));

        // Other settings leave the sculpting alone.
        var set = await Call("terrain_set", new { scene = "Hill", settings = new { baseHeight = 10 } });
        // The answer counts the sculpted tiles and leaves their data out.
        Assert.True(set.GetRawText().Contains("\"sculptedTiles\"") && set.GetRawText().Length < 4000 && !set.GetRawText().Contains("\"data\""), set.GetRawText());
        Assert.Equal(13, (await Call("terrain_sample", new { scene = "Hill", x = 10, z = 0 })).GetProperty("height").GetSingle());
        await Call("terrain_heights_reset", new { scene = "Hill" });
        Assert.Null(_project.Load("Hill").Scene.Landscape!.Sculpt);

        var revision = _project.Load("Hill").Revision;
        foreach (var args in new object[]
        {
            new { scene = "Hill", mode = "Raise", center = new[] { 0, 0 }, radius = 0 }, new { scene = "Hill", mode = "SetHeight", center = new[] { 0, 0 }, radius = 2 },
            new { scene = "Hill", mode = "Stamp", center = new[] { 0, 0 }, radius = 2 }, new { scene = "Hill", mode = "Dig", center = new[] { 0, 0 }, radius = 2 },
        }) await Assert.ThrowsAnyAsync<Exception>(() => Call("terrain_sculpt", args));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("terrain_heights_set", new { scene = "Hill", samples = new[] { 64, 0, 2, 1 }, heights = new[] { 1, 1 } }));
        Assert.Equal(revision, _project.Load("Hill").Revision);
    }

    [Fact]
    public async Task An_exported_heightmap_comes_back_as_the_same_ground_and_as_a_stamp()
    {
        await Create();
        await Call("terrain_set", new { scene = "Hill", settings = new { baseHeight = 0 } });
        await Call("terrain_sculpt", new { scene = "Hill", mode = "Raise", center = new[] { 10, 0 }, radius = 9, amount = 3 });
        await Call("terrain_sculpt", new { scene = "Hill", mode = "Lower", center = new[] { -10, 0 }, radius = 9, amount = 2 });
        foreach (var name in new[] { "Hill.png", "Hill.raw" })
        {
            var written = await Call("terrain_heightmap_export", new { scene = "Hill", path = $"Exports/{name}" });
            await Assert.ThrowsAnyAsync<Exception>(() => Call("terrain_heightmap_export", new { scene = "Hill", path = $"Exports/{name}" }));
            var key = (await Call("asset_import_heightmap", new { source = written.GetProperty("path").GetString(), name = "Back" })).GetProperty("asset").GetString()!;
            await Call("scene_create", new { scene = "Copy" + name[5..] });
            await Call("terrain_set", new { scene = "Copy" + name[5..], settings = new { size = 64, heightmap = key, baseHeight = written.GetProperty("baseHeight"), height = written.GetProperty("height"), options = new { chunkCells = 32 } } });
            foreach (var (x, height) in new[] { (10, 3f), (-10, -2f), (25, 0f) })
                Assert.Equal(height, (await Call("terrain_sample", new { scene = "Copy" + name[5..], x, z = 0 })).GetProperty("height").GetSingle(), 0.001f);

            await Call("terrain_heights_reset", new { scene = "Hill" });
            await Call("terrain_sculpt", new { scene = "Hill", mode = "Stamp", center = new[] { 0, 0 }, radius = 32, amount = 5, falloff = 0.2, stamp = key });
            Assert.Equal(5, (await Call("terrain_sample", new { scene = "Hill", x = 10, z = 0 })).GetProperty("height").GetSingle(), 0.01f);
            await Call("terrain_heights_reset", new { scene = "Hill" });
            await Call("terrain_sculpt", new { scene = "Hill", mode = "Raise", center = new[] { 10, 0 }, radius = 9, amount = 3 });
            await Call("terrain_sculpt", new { scene = "Hill", mode = "Lower", center = new[] { -10, 0 }, radius = 9, amount = 2 });
        }
    }

    [Theory]
    [InlineData(129, null, false)]
    [InlineData(33, null, false)]
    [InlineData(null, 96f, true)]
    [InlineData(65, 32f, true)]
    [InlineData(null, 128f, false)]
    public async Task A_resized_terrain_keeps_its_landscape(int? samples, float? size, bool keepGround)
    {
        await Call("terrain_set", new { scene = "Hill", settings = new { size = 64, height = 4, samples = 65, options = new { chunkCells = 32 }, erosion = new { iterations = 8 } } });
        await Call("terrain_sculpt", new { scene = "Hill", mode = "Raise", center = new[] { 6, 4 }, radius = 9, amount = 6 });
        await Call("terrain_hole", new { scene = "Hill", center = new[] { -8, 0 }, radius = 3 });
        var before = new LandscapeEditing(new ProjectAssets(_project.Assets)).Field(_project.Load("Hill").Scene.Landscape!);
        await Call("terrain_resize", new { scene = "Hill", samples, size, keepGround });
        var after = new LandscapeEditing(new ProjectAssets(_project.Assets)).Field(_project.Load("Hill").Scene.Landscape!);
        Assert.Equal((samples ?? 65, size ?? 64), (after.Samples, after.WorldSize));
        var stretch = keepGround || size is null ? 1 : size.Value / 64;
        for (var x = -14; x <= 14; x += 4)
        for (var z = -14; z <= 14; z += 4)
            Assert.Equal(before.GetHeight(x, z), after.GetHeight(x * stretch, z * stretch), samples == 33 ? 0.6f : size == 96 ? 0.3f : 0.15f);
        Assert.False(after.HasGround(-8 * stretch, 0));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("terrain_resize", new { scene = "Hill", samples = 100 }));
    }

    [Fact]
    public async Task Edit_layers_roads_and_the_points_of_their_splines_are_changed_by_command()
    {
        await Create();
        var ground = await Height(-20, -20);
        var layer = (await Call("terrain_edit_layer_add", new { scene = "Hill", settings = new { name = "Mound" } })).GetProperty("changed").GetProperty("editLayer").GetString();
        await Call("terrain_sculpt", new { scene = "Hill", editLayer = layer, mode = "Raise", center = new[] { -20, -20 }, radius = 6, amount = 4, falloff = 0 });
        Assert.Equal(ground + 4, await Height(-20, -20), 0.01f);
        await Call("terrain_edit_layer_set", new { scene = "Hill", editLayer = layer, settings = new { opacity = 0.25f } });
        Assert.Equal(ground + 1, await Height(-20, -20), 0.01f);
        Assert.Null(_project.Load("Hill").Scene.Landscape!.Sculpt);

        var road = (await Call("terrain_road_create", new { scene = "Hill", name = "Road", points = new[] { new[] { -25, 2, 10 }, [0, 2, 10], [25, 2, 10] }, width = 5, layer = 1 })).GetProperty("changed").GetProperty("nodeId").GetString();
        Assert.Equal(1.94f, await Height(0, 10), 0.01f);
        await Call("spline_point_set", new { scene = "Hill", nodeId = road, index = 1, position = new[] { 0, 5, 14 }, scale = 2 });
        Assert.Equal(4.94f, await Height(0, 14), 0.01f);
        await Call("spline_point_add", new { scene = "Hill", nodeId = road, position = new[] { 12, 4, 12 } });
        Assert.Equal(3.94f, await Height(12, 12), 0.05f);
        await Call("spline_point_remove", new { scene = "Hill", nodeId = road, index = 2 });
        await Call("terrain_edit_layer_move", new { scene = "Hill", editLayer = layer, to = 1 });
        Assert.Equal(["Road", "Mound"], (await Call("terrain_edit_layers", new { scene = "Hill" })).GetProperty("layers").EnumerateArray().Select(item => item.GetProperty("name").GetString()!));
        await Call("terrain_edit_layer_remove", new { scene = "Hill", editLayer = layer });
        Assert.Equal(ground, await Height(-20, -20));

        async Task<float> Height(float x, float z) => (await Call("terrain_sample", new { scene = "Hill", x, z })).GetProperty("height").GetSingle();
    }

    [Fact]
    public async Task Scattered_objects_stay_on_the_ground_when_layers_and_roads_change_and_a_stamp_follows_its_image()
    {
        await Create();
        var project = new Workspace(_path);
        project.Edit("Hill", null, scene =>
        {
            foreach (var x in new[] { -10, 0, 10 }) scene.Root.Add(new Node($"Bush {x}") { ScatterGroup = "Bushes", Transform = { Position = new(x, 0.5f, 0) } });
            return 0;
        });
        var layer = (await Call("terrain_edit_layer_add", new { scene = "Hill", settings = new { name = "Hill" } })).GetProperty("changed").GetProperty("editLayer").GetString();
        await Call("terrain_sculpt", new { scene = "Hill", mode = "Raise", center = new[] { 0, 0 }, radius = 6, amount = 5, falloff = 0, editLayer = layer });
        Assert.Equal([0.5f, 5.5f, 0.5f], Heights());
        await Call("terrain_edit_layer_set", new { scene = "Hill", editLayer = layer, settings = new { enabled = false } });
        Assert.Equal([0.5f, 0.5f, 0.5f], Heights());
        await Call("terrain_edit_layer_set", new { scene = "Hill", editLayer = layer, settings = new { enabled = true } });
        Assert.Equal([0.5f, 5.5f, 0.5f], Heights());
        await Call("terrain_edit_layer_remove", new { scene = "Hill", editLayer = layer });

        var road = (await Call("terrain_road_create", new { scene = "Hill", points = new[] { new[] { -30, 3, 0 }, new[] { 30, 3, 0 } } })).GetProperty("changed").GetProperty("nodeId").GetString();
        // The flat ground of this terrain is a metre below zero.
        Assert.All(Heights(), height => Assert.Equal(0.5f + 1 + 2.94f, height, 0.01f));
        await Call("node_update", new { scene = "Hill", nodeId = road, position = new[] { 0, 0, 100 } });
        Assert.All(Heights(), height => Assert.Equal(0.5f, height, 0.01f));

        File.WriteAllBytes(Path.Combine(project.Assets, "Rel.raw"), new byte[33 * 33 * 2]);
        await Call("terrain_edit_layer_add", new { scene = "Hill", settings = new { stamp = new { image = "Rel.raw", size = 20, height = 2 } } });
        Assert.NotEmpty((await Call("asset_references", new { asset = "Rel.raw" })).GetProperty("references").EnumerateArray());
        await Call("asset_move", new { asset = "Rel.raw", destination = "Other.raw" });
        Assert.Contains(project.Load("Hill").Scene.Landscape!.EditLayers!, edit => edit.Stamp?.Image == "Other.raw");

        float[] Heights() => [.. project.Load("Hill").Scene.Root.Children.Where(node => node.ScatterGroup is not null).Select(node => node.Transform.Position.Y)];
    }

    [Fact]
    public async Task An_export_takes_every_image_of_a_layer()
    {
        await Create();
        await Call("terrain_layer_add", new { scene = "Hill", layer = new { texture = "Brick.png", normalMap = "BrickNormal.png", heightMap = "BrickHeight.png" } });
        var assets = BuildDependencies.ForScene(_project.Load("Hill").Scene).Where(asset => asset.Kind == BuildAssetKind.Pixels).Select(asset => asset.Key);
        Assert.Equal(["Brick.png", "BrickHeight.png", "BrickNormal.png"], assets.Order());
        Assert.Empty(BuildReport.WebWarnings(_project.Load("Hill")));
    }
}
