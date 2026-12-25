using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Breakable objects in the editor's commands, in a project's assets and in exported builds.</summary>
public sealed class BreakableEditingTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-breakables-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;
    private readonly Guid _wall;

    public BreakableEditingTests()
    {
        _project = new(_path);
        _project.Initialize("Breakables", demo: false);
        _assets = new(_project.Assets);
        var wall = new Node("Wall") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" }, Body = new() } };
        _wall = wall.Id;
        _project.Edit("Main", null, scene => scene.Root.Add(wall).Id);
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);

    private BreakableSettings Saved() => SceneEditing.Find(_project.Load("Main").Scene, _wall).Components!.Breakable!;

    [Fact]
    public async Task The_tool_cuts_a_mesh_and_gives_the_node_its_pieces()
    {
        await Call("mesh_fracture", new { scene = "Main", nodeId = _wall, pieces = 20, chunks = 5, seed = 3 });
        var key = Saved().Fracture!;
        var data = _assets.ReadFracture(key);
        Assert.True(data.Pieces.Count >= 20);
        Assert.Equal(1, data.Pieces.Sum(static piece => piece.Volume), 0.01f);

        var info = await Call("fracture_info", new { asset = key });
        var pieces = info.GetProperty("pieces").EnumerateArray().ToArray();
        Assert.Equal(data.Pieces.Count, pieces.Length);
        Assert.All(pieces, static piece => Assert.NotEmpty(piece.GetProperty("neighbours").EnumerateArray()));

        // Cutting again replaces the pieces and keeps how the wall breaks.
        ComponentSet(new() { ["strength"] = 80, ["anchors"] = new JsonArray(1, 4) });
        await Call("mesh_fracture", new { scene = "Main", nodeId = _wall, pieces = 8 });
        Assert.Equal((key, 80f), (Saved().Fracture, Saved().Strength));
        Assert.True(_assets.ReadFracture(key).Pieces.Count < data.Pieces.Count);

        // An object of another size has pieces of its own.
        _project.Edit("Main", null, scene => SceneEditing.Find(scene, _wall).Transform.Scale = new(1, 4, 1));
        await Call("mesh_fracture", new { scene = "Main", nodeId = _wall, pieces = 8 });
        Assert.NotEqual(key, Saved().Fracture);
        Assert.Equal(new(1, 4, 1), _assets.ReadFracture(Saved().Fracture!).Settings.Scale);
    }

    [Fact]
    public async Task A_new_cut_clears_the_anchors_by_number_and_the_same_cut_keeps_them()
    {
        await Call("mesh_fracture", new { scene = "Main", nodeId = _wall, pieces = 20, seed = 3 });
        ComponentSet(new() { ["anchorSides"] = "Bottom", ["anchors"] = new JsonArray(1, 4) });

        // The faces inside get another tiling, and the pieces stay.
        var again = await Call("mesh_fracture", new { scene = "Main", nodeId = _wall, pieces = 20, seed = 3, interiorTiling = 2 });
        Assert.Equal([1, 4], Saved().Anchors);
        Assert.Equal(0, again.GetProperty("changed").GetProperty("anchorsCleared").GetInt32());

        var other = await Call("mesh_fracture", new { scene = "Main", nodeId = _wall, pieces = 20, seed = 4 });
        Assert.Empty(Saved().Anchors);
        Assert.Equal(AnchorSides.Bottom, Saved().AnchorSides);
        Assert.Equal(2, other.GetProperty("changed").GetProperty("anchorsCleared").GetInt32());
    }

    [Fact]
    public async Task A_new_cut_clears_the_anchors_of_every_node_that_uses_the_pieces()
    {
        await Call("mesh_fracture", new { scene = "Main", nodeId = _wall, pieces = 20, seed = 3 });
        var twin = new Node("Twin") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" }, Breakable = Saved() with { Anchors = [1, 4, 5], AnchorSides = AnchorSides.Bottom } } };
        _project.Edit("Main", null, scene => scene.Root.Add(twin).Id);
        BreakableSettings Twin() => SceneEditing.Find(_project.Load("Main").Scene, twin.Id).Components!.Breakable!;

        await Call("mesh_fracture", new { scene = "Main", nodeId = _wall, pieces = 20, seed = 3, interiorTiling = 2 });
        Assert.Equal([1, 4, 5], Twin().Anchors);
        var cut = await Call("mesh_fracture", new { scene = "Main", nodeId = _wall, pieces = 20, seed = 4 });
        Assert.Equal((0, AnchorSides.Bottom), (Twin().Anchors.Length, Twin().AnchorSides));
        Assert.Equal(3, cut.GetProperty("changed").GetProperty("anchorsCleared").GetInt32());
    }

    [Fact]
    public async Task Another_mesh_does_not_write_over_the_pieces_of_the_first()
    {
        await Call("mesh_fracture", new { scene = "Main", nodeId = _wall, pieces = 6 });
        var key = Saved().Fracture!;
        // A copy of the wall that shows another mesh still names the pieces of the wall.
        var copy = new Node("Ball") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Sphere" }, Breakable = Saved() } };
        _project.Edit("Main", null, scene => scene.Root.Add(copy).Id);
        await Call("mesh_fracture", new { scene = "Main", nodeId = copy.Id, pieces = 6 });
        var other = SceneEditing.Find(_project.Load("Main").Scene, copy.Id).Components!.Breakable!.Fracture!;
        Assert.NotEqual(key, other);
        Assert.Equal(("builtin:Cube", "builtin:Sphere"), (_assets.ReadFracture(key).Source, _assets.ReadFracture(other).Source));

        // Nor does a file at its own place that came from something else.
        File.Copy(_assets.TextureFile(key), _assets.TextureFile(other), overwrite: true);
        await Call("mesh_fracture", new { scene = "Main", nodeId = copy.Id, pieces = 6 });
        Assert.Equal("builtin:Cube", _assets.ReadFracture(other).Source);
    }

    [Fact]
    public async Task A_build_ships_the_pieces()
    {
        await Call("mesh_fracture", new { scene = "Main", nodeId = _wall, pieces = 6 });
        var shipped = BuildExport.Requested(_project, _assets, [_project.Load("Main")], [], []).Select(static asset => asset.Key).ToHashSet();
        Assert.Contains(Saved().Fracture!, shipped);
    }

    [Fact]
    public async Task The_scene_keeps_its_debris_budget()
    {
        await Call("debris_budget_set", new { scene = "Main", budget = 35 });
        Assert.Equal(35, _project.Load("Main").Scene.DebrisBudget);
        await Assert.ThrowsAnyAsync<Exception>(() => Call("debris_budget_set", new { scene = "Main", budget = -1 }));
    }

    private void ComponentSet(JsonObject settings) => _project.Edit("Main", null, scene =>
    {
        ComponentEditing.Find("breakable").Set(SceneEditing.Find(scene, _wall), settings, _assets);
        return 0;
    });
}
