using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private const int MaxTilemapRead = 1 << 18;

    private static Parameter Layer() => new("layer", "string or integer", "Layer index or name. Omit for the first layer.", false);
    private static Parameter Cell(string name, string description, bool required = true) => new(name, "array", description, required, 2, "integer");
    private static Parameter TileParameter() => new("tile", "string or integer", "Tile ID or name. 0 empties the cells.");

    private Operation[] TilemapTools() =>
    [
        Sync("tileset_read", "Read a .tileset file: its texture and, for each tile, the ID, regions, rule, collision and properties.", true, a =>
            new { asset = a.Text("asset"), tileset = Assets.ReadTileset(a.Text("asset")) }, [AssetPath()]),
        Sync("tileset_set", "Create or change a .tileset file, the tiles that tilemaps paint with.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var exists = File.Exists(Assets.TextureFile(key));
            var tileset = Merge(exists ? Assets.ReadTileset(key) : new(), a.TryGetProperty("settings", out var settings) ? settings : null);
            if (a.Flag("addRegions") == true) tileset = TilemapEditing.WithRegions(tileset, SheetOf(tileset));
            Assets.WriteTileset(key, tileset, overwrite: exists);
            return new { asset = key, tileset };
        }, [Value("asset", "Path relative to Assets, ending in .tileset."),
            new Parameter("settings", "object", "texture, normalMap and tiles. The tiles replace the whole list; use tileset_tile_set for one.", false),
            Flag("addRegions", "Add a tile for each region of the texture that no tile shows yet.", false)]),
        Sync("tileset_tile_set", "Add a tile to a .tileset file or change the one with the same ID.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var tileset = Assets.ReadTileset(key);
            var change = a.GetProperty("tile");
            var id = change.Index("id") ?? tileset.Tiles.Select(tile => tile.Id).DefaultIfEmpty().Max() + 1;
            var tile = Merge(tileset.Find(id) ?? new() { Id = id }, change);
            if (a.TextOrNull("ruleFrom") is { } first)
                tile = tile with { Rule = TilemapEditing.RuleFrom(tile.Rule ?? throw new ArgumentException("Give the tile a rule with a kind first."), SheetOf(tileset), first) };
            tileset = tileset with { Tiles = tileset.Find(id) is null ? [.. tileset.Tiles, tile] : [.. tileset.Tiles.Select(other => other.Id == id ? tile : other)] };
            Assets.WriteTileset(key, tileset, overwrite: true);
            return new { asset = key, tile };
        }, [Value("asset", "Path relative to Assets, ending in .tileset."),
            new Parameter("tile", "object", "id (omit for a new one), name, region, weight, variants [{region, weight}], frames, frameRate, rule {kind: Blob47, Edge16 or Corner16, "
                + "regions, variants, connectsTo}, collision (None, Full, Polygon), polygon [{x, y}] from 0 to 1, oneWay and properties."),
            Value("ruleFrom", "Fill the rule's regions with consecutive regions of the texture, starting from this one.", false)]),
        Sync("tilemap_read", "Read a tilemap's layers, and the tile IDs of a rectangle as rows from top to bottom.", true, a =>
        {
            var node = MapNode(project.Load(a.Text("scene")).Scene, a);
            var settings = node.Components!.Tilemap!;
            var layers = settings.Layers.Select((layer, index) => new
            {
                index, layer.Name, layer.Visible, layer.SortingLayer, layer.OrderInLayer, layer.Lit, layer.Collision, tiles = layer.Tiles.Count,
                min = layer.Tiles.Bounds is { } bounds ? Numbers(bounds.Min) : null, max = layer.Tiles.Bounds is { } outer ? Numbers(outer.Max) : null,
            }).ToArray();
            var at = TilemapEditing.Layer(settings, a.TryGetProperty("layer", out var named) ? named : null);
            var grid = settings.Layers[at].Tiles;
            if (!a.TryGetProperty("from", out _) && grid.Bounds is null) return new { settings.Tileset, layers, layer = at };
            var from = CellOf(a, "from") ?? grid.Bounds!.Value.Min;
            var to = CellOf(a, "to") ?? (a.TryGetProperty("from", out _) ? from : grid.Bounds!.Value.Max);
            var (min, max) = (new TileCell(Math.Min(from.X, to.X), Math.Min(from.Y, to.Y)), new TileCell(Math.Max(from.X, to.X), Math.Max(from.Y, to.Y)));
            var (width, height) = (max.X - (long)min.X + 1, max.Y - (long)min.Y + 1);
            if (width * height > MaxTilemapRead) throw new ArgumentException($"Read at most {MaxTilemapRead} cells at a time: give from and to.");
            var rows = Enumerable.Range(0, (int)height).Select(row => Enumerable.Range(min.X, (int)width).Select(x => grid[x, max.Y - row]).ToArray()).ToArray();
            return new { settings.Tileset, layers, layer = at, min = Numbers(min), max = Numbers(max), rows };
        }, [Scene(), NodeId(), Layer(), Cell("from", "One corner [x, y]. Omit both corners for the whole layer.", false), Cell("to", "The other corner [x, y].", false)]),
        Change("tilemap_set", "Put tiles in cells of a tilemap. X grows to the right and Y up.", (scene, a) => Paint(scene, a, (settings, grid, tileset) =>
            grid.With(a.GetProperty("cells").EnumerateArray().Select(cell =>
                (new TileCell(cell.GetProperty("x").GetInt32(), cell.GetProperty("y").GetInt32()), TilemapEditing.Tile(tileset, cell.GetProperty("tile")))).ToArray())),
            [NodeId(), new Parameter("cells", "array", "Cells {x, y, tile}, where tile is an ID or a name and 0 empties the cell.", ElementType: "object"), Layer()]),
        Change("tilemap_fill", "Fill a rectangle of a tilemap, or with flood the connected cells that hold the same tile as from.", (scene, a) => Paint(scene, a, (settings, grid, tileset) =>
        {
            var tile = TilemapEditing.Tile(tileset, a.GetProperty("tile"));
            var from = CellOf(a, "from")!.Value;
            if (a.Flag("flood") != true) return grid.WithRectangle(from, CellOf(a, "to") ?? from, tile);
            return settings.Bounds() is { } bounds ? grid.WithFlood(from, tile, bounds.Min, bounds.Max) : grid;
        }), [NodeId(), Cell("from", "First cell [x, y]."), Cell("to", "Opposite corner [x, y] of the rectangle.", false), TileParameter(), Layer(),
            Flag("flood", "Fill the connected area instead. It stays inside the rectangle around the tiles of all layers.", false)]),
        Change("tilemap_layer_set", "Add, change, move or remove a layer of a tilemap. The tiles stay.", (scene, a) =>
        {
            var node = MapNode(scene, a);
            var settings = node.Components!.Tilemap!;
            var layers = settings.Layers.ToList();
            var at = a.Flag("add") == true ? layers.Count : TilemapEditing.Layer(settings, a.TryGetProperty("layer", out var named) ? named : null);
            if (a.Flag("remove") == true) layers.RemoveAt(at);
            else
            {
                if (a.TryGetProperty("settings", out var change) && change.TryGetProperty("tiles", out _)) throw new ArgumentException("Change tiles with tilemap_set and tilemap_fill.");
                var layer = Merge(at < layers.Count ? layers[at] : TilemapEditing.NewLayer(settings.Layers), a.TryGetProperty("settings", out change) ? change : null);
                if (at < layers.Count) layers.RemoveAt(at);
                layers.Insert(Math.Clamp(a.Index("index") ?? at, 0, layers.Count), layer);
            }
            settings = settings with { Layers = [.. layers] };
            TilemapEditing.Check(settings, Assets);
            node.Components = node.Components with { Tilemap = settings };
            return SceneEditing.Describe(node);
        }, [NodeId(), Layer(), new Parameter("settings", "object", "name, visible, sortingLayer, orderInLayer, tint, lit, normalStrength and collision; what you leave out stays.", false),
            Flag("add", "Add a layer instead of changing one.", false), new Parameter("index", "integer", "Position of the layer afterwards, from 0.", false),
            Flag("remove", "Remove the layer with its tiles.", false)]),
        Change("tilemap_clear", "Empty one layer of a tilemap, or all of them.", (scene, a) =>
        {
            var node = MapNode(scene, a);
            var settings = node.Components!.Tilemap!;
            int? only = a.TryGetProperty("layer", out var named) ? TilemapEditing.Layer(settings, named) : null;
            node.Components = node.Components with
            {
                Tilemap = settings with { Layers = [.. settings.Layers.Select((layer, index) => only is null || only == index ? layer with { Tiles = TileGrid.Empty } : layer)] },
            };
            return SceneEditing.Describe(node);
        }, [NodeId(), new Parameter("layer", "string or integer", "Layer index or name. Omit to empty every layer.", false)], destructive: true),
    ];

    private object Paint(Scene scene, JsonElement a, Func<TilemapSettings, TileGrid, Tileset?, TileGrid> edit)
    {
        var node = MapNode(scene, a);
        var settings = node.Components!.Tilemap!;
        var index = TilemapEditing.Layer(settings, a.TryGetProperty("layer", out var named) ? named : null);
        var layers = settings.Layers.ToArray();
        var before = layers[index].Tiles;
        var tiles = edit(settings, before, settings.Tileset is { Length: > 0 } key ? Assets.ReadTileset(key) : null);
        layers[index] = layers[index] with { Tiles = tiles };
        node.Components = node.Components with { Tilemap = settings with { Layers = layers } };
        return new { node = node.Id, layer = index, tiles = tiles.Count };
    }

    private static Node MapNode(Scene scene, JsonElement a)
    {
        var node = SceneEditing.Find(scene, a.Id("nodeId"));
        return node.Components?.Tilemap is not null ? node : throw new ArgumentException($"'{node.Name}' has no Tilemap component. Add one with component_set.");
    }

    private SpriteSheet SheetOf(Tileset tileset) => tileset.Texture is { Length: > 0 } texture && Assets.ReadSprites(texture) is { } sheet ? sheet
        : throw new ArgumentException("The tileset needs a texture that is cut into regions: set its Sprites import settings, or use an atlas.");

    private static T Merge<T>(T current, JsonElement? changes) where T : notnull
    {
        if (changes is not { } patch) return current;
        var merged = JsonSerializer.SerializeToNode(current, Workspace.Json)!.AsObject();
        foreach (var member in patch.EnumerateObject())
        {
            if (!merged.ContainsKey(member.Name) && !typeof(T).GetProperties().Any(property => JsonNamingPolicy.CamelCase.ConvertName(property.Name) == member.Name))
                throw new ArgumentException($"Unknown {typeof(T).Name} setting '{member.Name}'.");
            merged[member.Name] = JsonNode.Parse(member.Value.GetRawText());
        }
        return merged.Deserialize<T>(Workspace.Json)!;
    }

    private static int[] Numbers(TileCell cell) => [cell.X, cell.Y];

    private static TileCell? CellOf(JsonElement a, string name)
    {
        if (!a.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null) return null;
        var numbers = value.EnumerateArray().Select(part => part.GetInt32()).ToArray();
        return numbers is [var x, var y] ? new(x, y) : throw new ArgumentException($"{name} is a cell [x, y].");
    }
}
