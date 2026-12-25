using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Tilemaps in the editor: the project tools, the assets behind them, picking and what a build carries.</summary>
public sealed class TilemapEditingTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-tilemap-editing-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public TilemapEditingTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Tiles", demo: false);
        _assets = new ProjectAssets(_project.Assets);
        // 24 cells of one colour each: 16 for a rule and 8 more.
        PngEncoder.Save(Path.Combine(_project.Assets, "Tiles.png"), 32, 12, [.. Enumerable.Range(0, 32 * 12).SelectMany(i => new byte[] { (byte)(i % 32 * 8), (byte)(i / 32 * 20), 0, 255 })]);
        _assets.SetImportSettings("Tiles.png", _assets.ImportSettings("Tiles.png") with { Sprites = new() { CellWidth = 4, CellHeight = 4, Prefix = "t" } });
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private async Task<string> Map(object? settings = null)
    {
        _project.CreateScene("Level", demo: false);
        await Call("tileset_set", new { asset = "World.tileset", settings = new { texture = "Tiles.png" }, addRegions = true });
        var id = (await Call("node_add", new { scene = "Level", primitive = "Tilemap", name = "Map" })).GetProperty("changed").GetProperty("id").GetString()!;
        await Call("component_set", new { scene = "Level", nodeId = id, component = "tilemap", settings = settings ?? new { tileset = "World.tileset" } });
        return id;
    }

    /// <summary>A map is painted once: neither an edit on several maps nor a preset may replace its cells.</summary>
    [Fact]
    public void Several_maps_and_presets_share_settings_and_not_their_tiles()
    {
        var scene = new Scene();
        var type = ComponentEditing.Find("tilemap");
        Node[] maps = [.. new[] { 1, 2 }.Select(tile => scene.Root.Add(new Node($"Map {tile}")
        {
            Components = new() { Tilemap = new() { Layers = [new() { Name = "Ground", Tiles = TileGrid.Empty.With([(new TileCell(tile, 0), tile)]) }] } },
        }))];
        TilemapSettings Of(int index) => maps[index].Components!.Tilemap!;

        var card = new ComponentCard([.. maps.Select(map => map.Id)], type);
        TilemapLayer[] edited = [Of(0).Layers[0] with { Name = "Floor", OrderInLayer = 4 }];
        Assert.True(card.Edit(maps, "layers", JsonSerializer.SerializeToNode(edited, Workspace.Json), _assets, new EditHistory(scene)));
        for (var index = 0; index < 2; index++)
        {
            var layer = Assert.Single(Of(index).Layers);
            Assert.Equal(("Floor", (short)4, index + 1), (layer.Name, layer.OrderInLayer, layer.Tiles[new(index + 1, 0)]));
        }

        ComponentPresets.Save(_assets, "Cave", type, Of(0) with { CellSize = new(2, 2) }, overwrite: false);
        ComponentEditing.Apply([maps[1]], type, ComponentPresets.Find(_assets, "Cave").Values, _assets);
        Assert.Equal((new System.Numerics.Vector2(2, 2), 2, 0), (Of(1).CellSize, Of(1).Layers[0].Tiles[new(2, 0)], Of(1).Layers[0].Tiles[new(1, 0)]));
        var fresh = scene.Root.Add(new Node("New"));
        ComponentEditing.Apply([fresh], type, ComponentPresets.Find(_assets, "Cave").Values, _assets);
        Assert.Equal(("Floor", 0), (fresh.Components!.Tilemap!.Layers[0].Name, fresh.Components.Tilemap.Layers[0].Tiles[new(1, 0)]));
    }

    [Fact]
    public async Task The_tools_paint_fill_and_read_a_map()
    {
        var id = await Map(new { tileset = "World.tileset", layers = new object[] { new { name = "Ground" }, new { name = "Front", orderInLayer = 1 } } });

        await Call("tilemap_fill", new { scene = "Level", nodeId = id, from = new[] { 0, 0 }, to = new[] { 3, 2 }, tile = "t0" });
        await Call("tilemap_set", new { scene = "Level", nodeId = id, cells = new object[] { new { x = 1, y = 1, tile = 2 }, new { x = 2, y = 1, tile = "t1" }, new { x = 0, y = 0, tile = 0 } } });
        await Call("tilemap_fill", new { scene = "Level", nodeId = id, from = new[] { 1, 1 }, tile = "5", flood = true });
        await Call("tilemap_set", new { scene = "Level", nodeId = id, layer = "Front", cells = new object[] { new { x = -40, y = 7, tile = 3 } } });
        var read = await Call("tilemap_read", new { scene = "Level", nodeId = id });
        var front = await Call("tilemap_read", new { scene = "Level", nodeId = id, layer = "1", from = new[] { -40, 7 } });

        Assert.Equal("[[1,1,1,1],[1,5,5,1],[0,1,1,1]]", read.GetProperty("rows").GetRawText().Replace("\n", "").Replace("\r", "").Replace(" ", ""));
        Assert.Equal("Front", read.GetProperty("layers")[1].GetProperty("name").GetString());
        Assert.Equal(3, front.GetProperty("rows")[0][0].GetInt32());
        var error = await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("tilemap_set", new { scene = "Level", nodeId = id, cells = new object[] { new { x = 0, y = 0, tile = "lava" } } }));
        Assert.Contains("lava", error.Message);

        await Call("tilemap_clear", new { scene = "Level", nodeId = id, layer = "Ground" });
        var cleared = _project.Load("Level").Scene.Root.Find("Map")!.Components!.Tilemap!;
        Assert.Equal([0, 1], cleared.Layers.Select(layer => layer.Tiles.Count));
    }

    [Fact]
    public async Task A_tile_takes_its_rule_from_consecutive_regions()
    {
        await Map();

        await Call("tileset_tile_set", new { asset = "World.tileset", tile = new { id = 30, name = "Path", rule = new { kind = "Edge16" }, collision = "Full", properties = new { sound = "stone" } }, ruleFrom = "t4" });
        await Call("tileset_tile_set", new { asset = "World.tileset", tile = new { id = 30, oneWay = true } });

        var tile = _assets.ReadTileset("World.tileset").Find("Path")!;
        Assert.Equal(("t4", "t19", 16), (tile.Rule!.Regions[0], tile.Rule.Regions[^1], tile.Rule.Regions.Length));
        Assert.Equal((TileCollision.Full, true, "stone"), (tile.Collision, tile.OneWay, tile.Property("sound")));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("tileset_tile_set", new { asset = "World.tileset", tile = new { id = 30 }, ruleFrom = "t10" }));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("tileset_tile_set", new { asset = "World.tileset", tile = new { id = 1, colision = "Full" } }));
    }

    [Fact]
    public async Task Moving_the_texture_and_the_tileset_keeps_the_map()
    {
        var id = await Map();
        await Call("tilemap_set", new { scene = "Level", nodeId = id, cells = new object[] { new { x = 0, y = 0, tile = 1 } } });

        Assert.Contains("Assets/World.tileset", _assets.ReferencesTo("Tiles.png"));
        Directory.CreateDirectory(Path.Combine(_project.Assets, "Art"));
        _assets.MoveAsset("Tiles.png", "Art/Ground.png");
        _assets.MoveAsset("World.tileset", "Art/World.tileset");

        var settings = _project.Load("Level").Scene.Root.Find("Map")!.Components!.Tilemap!;
        Assert.Equal("Art/World.tileset", settings.Tileset);
        Assert.Equal("Art/Ground.png", _assets.ReadTileset(settings.Tileset!).Texture);
        Assert.Empty(_assets.MissingReferences());
    }

    [Fact]
    public async Task A_build_carries_the_tileset_and_its_texture()
    {
        await Map();
        var scene = _project.Load("Level").Scene;

        var cache = new CookCache(Path.Combine(_path, "cook"));
        var pack = Path.Combine(_path, "game.pack");
        AssetPack.Write(pack, BuildDependencies.ForScene(scene, _assets).ToDictionary(asset => asset.Entry, asset => cache.Asset(asset, _assets)), default);

        using var opened = new AssetPack(pack);
        var shipped = new ProjectAssets(Path.Combine(_path, "nothing"), opened);
        var tileset = shipped.ReadTileset("World.tileset");
        Assert.Equal(24, tileset.Tiles.Length);
        using var stream = shipped.OpenTexture(tileset.Texture!, srgb: true)!;
        Assert.Equal(24, CookedTexture.ReadData(stream).Sprites!.Regions.Count);
    }

    /// <summary>Only a script names the tileset, as in the guide's App.Spawn example.</summary>
    [Fact]
    public async Task An_export_carries_the_image_of_a_tileset_that_only_a_script_names()
    {
        await Map(new { });
        _project.SetStartup("Level");
        File.WriteAllText(Path.Combine(_project.Assets, "Spawner.cs"), "public sealed class Spawner : Behaviour { public override void Start() => App.Spawn(new Node(\"Map\") { Components = new() { Tilemap = new() { Tileset = \"World.tileset\" } } }); }");

        var assets = BuildExport.Requested(_project, _assets, [_project.Load("Level")], [], []);

        Assert.Contains(assets, asset => asset is { Key: "World.tileset", Kind: BuildAssetKind.Raw });
        Assert.Contains(assets, asset => asset is { Key: "Tiles.png", Kind: BuildAssetKind.Color });
    }

    [Fact]
    public async Task Layer_settings_change_without_losing_the_tiles()
    {
        var id = await Map(new { tileset = "World.tileset", layers = new object[] { new { name = "Ground" }, new { name = "Front" } } });
        await Call("tilemap_fill", new { scene = "Level", nodeId = id, from = new[] { 0, 0 }, to = new[] { 3, 0 }, tile = 1 });

        await Call("component_set", new { scene = "Level", nodeId = id, component = "tilemap", settings = new { layers = new object[] { new { name = "Ground", lit = true } } } });
        Assert.Equal((4, true), (Layers()[0].Tiles.Count, Layers()[0].Lit));

        await Call("tilemap_layer_set", new { scene = "Level", nodeId = id, layer = "Ground", settings = new { collision = false, tint = new { x = 1, y = 0, z = 0, w = 1 } } });
        await Call("tilemap_layer_set", new { scene = "Level", nodeId = id, add = true, index = 0, settings = new { name = "Back", orderInLayer = -1 } });
        Assert.Equal(["Back", "Ground"], Layers().Select(layer => layer.Name));
        Assert.Equal((4, true, false, new Vector4(1, 0, 0, 1)), (Layers()[1].Tiles.Count, Layers()[1].Lit, Layers()[1].Collision, Layers()[1].Tint));

        await Call("tilemap_layer_set", new { scene = "Level", nodeId = id, layer = "Ground", index = 0 });
        await Call("tilemap_layer_set", new { scene = "Level", nodeId = id, layer = "Back", remove = true });
        Assert.Equal([("Ground", 4)], Layers().Select(layer => (layer.Name, layer.Tiles.Count)));
        await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("tilemap_layer_set", new { scene = "Level", nodeId = id, settings = new { colour = 1 } }));

        TilemapLayer[] Layers() => _project.Load("Level").Scene.Root.Find("Map")!.Components!.Tilemap!.Layers;
    }

    [Fact]
    public void A_tool_paints_only_with_a_tile_of_the_map()
    {
        var tileset = new Tileset { Tiles = [new() { Id = 5 }] };

        Assert.True(TilemapEditing.CanPaint(TileTool.Brush, erasing: false, tileset, 5));
        Assert.False(TilemapEditing.CanPaint(TileTool.Brush, erasing: false, tileset, 0));
        Assert.False(TilemapEditing.CanPaint(TileTool.Rectangle, erasing: false, tileset, 12));
        Assert.False(TilemapEditing.CanPaint(TileTool.Fill, erasing: true, tileset, 0));
        Assert.True(TilemapEditing.CanPaint(TileTool.Rectangle, erasing: true, tileset, 0));
        Assert.True(TilemapEditing.CanPaint(TileTool.Eraser, erasing: false, null, 0));
    }

    [Fact]
    public async Task The_physics_query_meets_the_solid_tiles()
    {
        var id = await Map();
        await Call("tileset_tile_set", new { asset = "World.tileset", tile = new { id = 1, collision = "Full" } });
        await Call("tilemap_fill", new { scene = "Level", nodeId = id, from = new[] { -3, 0 }, to = new[] { 3, 0 }, tile = 1 });

        var hit = await Call("physics_query", new { scene = "Level", query = new { kind = "Ray", origin = new { x = 0.5, y = 5, z = 0 }, direction = new { x = 0, y = -1, z = 0 } } });

        Assert.Contains(id, hit.GetRawText());
    }

    [Fact]
    public void A_click_selects_the_map_only_where_it_has_a_tile()
    {
        var scene = new Scene();
        var map = scene.CreateTilemap("Map", Vector3.Zero, new() { Layers = [new() { OrderInLayer = 1, Tiles = TileGrid.Empty.With(new(0, 0), 1) }] });
        map.Runtime.Tilemap!.Tileset = new() { Tiles = [new() { Id = 1 }] };
        var sprite = scene.CreateSprite("Sprite", new(0.5f, 0.5f, 0), new() { OrderInLayer = 1 });
        var camera = new Camera { Position = new(0, 0, 5) };
        camera.LookAt(Vector3.Zero);

        Node? Click(float x, float y) => SpriteEditing.Pick(scene, camera, new Ray(new(x, y, 5), -Vector3.UnitZ), 100);

        Assert.Same(sprite, Click(0.5f, 0.5f));
        sprite.Components = sprite.Components! with { Sprite = sprite.Components.Sprite! with { OrderInLayer = 0 } };
        Assert.Same(map, Click(0.5f, 0.5f));
        Assert.Null(Click(1.5f, 0.5f));
    }

    [Fact]
    public void A_stroke_leaves_no_gap_and_the_picker_prefers_the_painted_layer()
    {
        var cells = TilemapEditing.Line(new(-2, 1), new(5, -3)).ToArray();
        var settings = new TilemapSettings { Layers = [new() { Tiles = TileGrid.Empty.With(new(0, 0), 1) }, new() { Tiles = TileGrid.Empty.With(new(0, 0), 2) }, new() { Visible = false, Tiles = TileGrid.Empty.With(new(0, 0), 3) }] };

        Assert.Equal((new TileCell(-2, 1), new TileCell(5, -3)), (cells[0], cells[^1]));
        Assert.All(cells.Zip(cells.Skip(1)), pair => Assert.True(Math.Abs(pair.First.X - pair.Second.X) <= 1 && Math.Abs(pair.First.Y - pair.Second.Y) <= 1));
        Assert.Equal((0, 1), TilemapEditing.Pick(settings, 0, new(0, 0)));
        settings = settings with { Layers = [settings.Layers[0] with { Tiles = TileGrid.Empty }, .. settings.Layers[1..]] };
        Assert.Equal((1, 2), TilemapEditing.Pick(settings, 0, new(0, 0)));
        Assert.Null(TilemapEditing.Pick(settings, 0, new(9, 9)));
    }

    /// <summary>A name being typed can be that of another layer for a moment, and older scenes hold layers of one name.</summary>
    [Fact]
    public void Renaming_a_layer_of_several_maps_keeps_the_tiles_of_each()
    {
        var scene = new Scene();
        Node[] maps = [.. new[] { 10, 20 }.Select(tile => scene.Root.Add(new Node($"Map {tile}")
        {
            Components = new() { Tilemap = new() { Layers = [Layer("Layer 1", tile + 1), Layer("Layer 2", tile + 2)] } },
        }))];
        var card = new ComponentCard([.. maps.Select(map => map.Id)], ComponentEditing.Find("tilemap"));
        foreach (var name in new[] { "Layer ", "Layer 1", "Layer 10" }) Edit(layers => [layers[0], layers[1] with { Name = name }]);
        Assert.Equal([("Layer 1", 11), ("Layer 10", 12)], Of(0));
        Assert.Equal([("Layer 1", 21), ("Layer 10", 22)], Of(1));

        Edit(layers => [layers[1], layers[0]]);
        Edit(layers => [layers[0], Layer("New", 0), layers[1]]);
        Edit(layers => [layers[0] with { Visible = false }, .. layers[1..]]);
        Assert.Equal([("Layer 10", 12), ("New", 0), ("Layer 1", 11)], Of(0));
        Assert.Equal([("Layer 10", 22), ("New", 0), ("Layer 1", 21)], Of(1));

        static TilemapLayer Layer(string name, int tile) => new() { Name = name, Tiles = tile == 0 ? TileGrid.Empty : TileGrid.Empty.With(new(0, 0), tile) };
        void Edit(Func<TilemapLayer[], TilemapLayer[]> change) =>
            Assert.True(card.Edit(maps, "layers", JsonSerializer.SerializeToNode(change(maps[0].Components!.Tilemap!.Layers), Workspace.Json), _assets, new EditHistory(scene)));
        IEnumerable<(string, int)> Of(int map) => maps[map].Components!.Tilemap!.Layers.Select(layer => (layer.Name, layer.Tiles[new(0, 0)]));
    }

    [Fact]
    public void A_tile_names_the_region_its_sheet_has_lost()
    {
        var sheet = new SpriteSheet(8, 8, [new("grass", 0, 0, 8, 8)]);
        Assert.Null(TilemapEditing.MissingRegion(new() { Id = 1, Region = "grass" }, sheet));
        Assert.Equal("stone", TilemapEditing.MissingRegion(new() { Id = 1, Region = "stone" }, sheet));
        Assert.Equal("water_0", TilemapEditing.MissingRegion(new() { Id = 1, Region = "grass", Frames = ["water_0"] }, sheet));
        // Without a region a tile shows the whole texture, in the game too.
        Assert.Null(TilemapEditing.MissingRegion(new() { Id = 1 }, null));
    }

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);
}
