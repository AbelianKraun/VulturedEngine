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
    public async Task An_export_takes_every_image_of_a_layer()
    {
        await Create();
        await Call("terrain_layer_add", new { scene = "Hill", layer = new { texture = "Brick.png", normalMap = "BrickNormal.png", heightMap = "BrickHeight.png" } });
        var assets = BuildDependencies.ForScene(_project.Load("Hill").Scene).Where(asset => asset.Kind == BuildAssetKind.Pixels).Select(asset => asset.Key);
        Assert.Equal(["Brick.png", "BrickHeight.png", "BrickNormal.png"], assets.Order());
        Assert.Empty(BuildReport.WebWarnings(_project.Load("Hill")));
    }
}
