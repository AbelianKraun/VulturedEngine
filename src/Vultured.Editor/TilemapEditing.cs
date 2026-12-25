using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Vultured.Editor;

internal enum TileTool { Brush, Rectangle, Fill, Eraser, Picker }

/// <summary>What the editor and its tools know about tilemaps: valid settings, the cells a gesture covers, and tilesets made from a sheet.</summary>
internal static class TilemapEditing
{
    public static void Check(TilemapSettings settings, ProjectAssets assets)
    {
        settings.Validate();
        if (settings.Tileset is not { Length: > 0 } key) return;
        if (!ProjectAssets.IsTileset(key)) throw new ArgumentException($"Choose a {Tileset.Extension} file in Assets.");
        if (!File.Exists(assets.TextureFile(key))) throw new FileNotFoundException($"The tileset '{key}' was not found.");
    }

    /// <summary>A layer with a free name in front of the others.</summary>
    public static TilemapLayer NewLayer(TilemapLayer[] layers)
    {
        var number = 1;
        while (layers.Any(layer => layer.Name == Name(number))) number++;
        return new() { Name = Name(number), OrderInLayer = (short)Math.Min(short.MaxValue, layers.Select(layer => layer.OrderInLayer + 1).DefaultIfEmpty().Max()) };

        static string Name(int number) => $"Layer {number}";
    }

    /// <summary>Whether a tool has what it needs: the brush, the rectangle and the fill write <paramref name="tile"/>, unless they erase.</summary>
    public static bool CanPaint(TileTool tool, bool erasing, Tileset? tileset, int tile) =>
        tool is TileTool.Eraser or TileTool.Picker || erasing && tool != TileTool.Fill || tileset?.Find(tile) is not null;

    /// <summary>A change of the component whose layers say nothing about their tiles keeps the ones painted in the layers of the same names.</summary>
    public static JsonObject KeepTiles(TilemapSettings current, JsonObject patch)
    {
        if (patch["layers"] is not JsonArray) return patch;
        patch = patch.DeepClone().AsObject();
        foreach (var layer in patch["layers"]!.AsArray().OfType<JsonObject>())
            if (!layer.ContainsKey("tiles") && current.Layers.FirstOrDefault(old => old.Name == (layer["name"]?.GetValue<string>() ?? new TilemapLayer().Name)) is { } painted)
                layer["tiles"] = JsonSerializer.SerializeToNode(painted.Tiles, Workspace.Json);
        return patch;
    }

    /// <summary>Takes the painted cells out of the layers of a patch, which then says nothing about them.</summary>
    public static void WithoutTiles(JsonNode? layers)
    {
        foreach (var layer in layers as JsonArray ?? []) layer!.AsObject().Remove("tiles");
    }

    /// <summary>
    /// The layers of an edit made on the map <paramref name="shown"/>, for another map of the selection: what changed in the
    /// layers, with the cells that map has painted in them.
    /// </summary>
    public static JsonNode? LayersFor(TilemapSettings map, TilemapSettings shown, JsonNode? value)
    {
        if (value is not JsonArray || value.DeepClone() is not JsonArray layers) return value;
        var names = layers.Select(layer => layer!["name"]?.GetValue<string>()).ToArray();
        // Only a layer that is added, removed or moved changes places. Another keeps its own, whatever it is called now: a new name may be that of another layer.
        var inPlace = names.Length == shown.Layers.Length && !names.Order(StringComparer.Ordinal).SequenceEqual(shown.Layers.Select(old => old.Name).Order(StringComparer.Ordinal));
        for (var index = 0; index < layers.Count; index++)
        {
            var layer = layers[index]!.AsObject();
            var at = inPlace || index < shown.Layers.Length && shown.Layers[index].Name == names[index] ? index : Array.FindIndex(shown.Layers, old => old.Name == names[index]);
            var name = at >= 0 ? shown.Layers[at].Name : names[index];
            var own = at >= 0 && at < map.Layers.Length && map.Layers[at].Name == name ? map.Layers[at] : map.Layers.FirstOrDefault(old => old.Name == name);
            layer["tiles"] = JsonSerializer.SerializeToNode(own?.Tiles ?? TileGrid.Empty, Workspace.Json);
        }
        return layers;
    }

    /// <summary>The cell of the map's plane under a ray, or null when the ray does not meet the plane within <paramref name="limit"/>.</summary>
    public static TileCell? CellAt(Node node, Vector2 cellSize, Ray ray, float limit = float.MaxValue)
    {
        if (!Matrix4x4.Invert(node.WorldMatrix, out var inverse)) return null;
        var origin = Vector3.Transform(ray.Origin, inverse);
        var direction = Vector3.TransformNormal(ray.Direction, inverse);
        var distance = -origin.Z / direction.Z;
        if (!(distance >= 0 && distance <= limit)) return null;
        var cell = Tilemap.LocalToCell(origin + direction * distance, cellSize);
        return Math.Abs((long)cell.X) <= TileGrid.MaxCoordinate && Math.Abs((long)cell.Y) <= TileGrid.MaxCoordinate ? cell : null;
    }

    /// <summary>The cells a stroke crosses from one cell to another, both included.</summary>
    public static IEnumerable<TileCell> Line(TileCell from, TileCell to)
    {
        var steps = Math.Max(Math.Abs(to.X - from.X), Math.Abs(to.Y - from.Y));
        for (var step = 0; step <= steps; step++)
        {
            var at = steps == 0 ? 0 : (float)step / steps;
            yield return new((int)MathF.Round(float.Lerp(from.X, to.X, at)), (int)MathF.Round(float.Lerp(from.Y, to.Y, at)));
        }
    }

    /// <summary>The tile a click on the picker takes: from the layer being painted, or else from the last visible layer with one there.</summary>
    public static (int Layer, int Tile)? Pick(TilemapSettings settings, int layer, TileCell cell)
    {
        if (layer >= 0 && layer < settings.Layers.Length && settings.Layers[layer].Tiles[cell] is not 0 and var own) return (layer, own);
        for (var index = settings.Layers.Length - 1; index >= 0; index--)
            if (settings.Layers[index] is { Visible: true } other && other.Tiles[cell] is not 0 and var tile) return (index, tile);
        return null;
    }

    /// <summary>The layer a value names, by index or by name.</summary>
    public static int Layer(TilemapSettings settings, JsonElement? value)
    {
        var index = value switch
        {
            null => 0,
            { ValueKind: JsonValueKind.Number } number => number.GetInt32(),
            { } text when Array.FindIndex(settings.Layers, layer => layer.Name == text.GetString()) is >= 0 and var named => named,
            { } text => int.TryParse(text.GetString(), out var number) ? number : -1,
        };
        return index >= 0 && index < settings.Layers.Length ? index
            : throw new ArgumentException($"The tilemap has no layer {value}. It has: {string.Join(", ", settings.Layers.Select((layer, at) => $"{at} '{layer.Name}'"))}.");
    }

    /// <summary>The tile a value names, by ID or by name; 0 empties a cell.</summary>
    public static int Tile(Tileset? tileset, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number)
        {
            if (value.GetString() is not { Length: > 0 } name) return 0;
            if (tileset?.Find(name) is { } named) return named.Id;
            return int.TryParse(name, out var number) ? Known(number) : throw new ArgumentException($"The tileset has no tile '{name}'.");
        }
        return Known(value.GetInt32());

        int Known(int id) => id == 0 || tileset is null || tileset.Find(id) is not null ? id : throw new ArgumentException($"The tileset has no tile {id}.");
    }

    /// <summary>The tileset with one more tile for every region of its sheet that no tile shows yet.</summary>
    public static Tileset WithRegions(Tileset tileset, SpriteSheet sheet)
    {
        var used = tileset.Tiles.SelectMany(Regions).ToHashSet(StringComparer.Ordinal);
        var next = tileset.Tiles.Select(tile => tile.Id).DefaultIfEmpty().Max();
        return tileset with
        {
            Tiles = [.. tileset.Tiles, .. sheet.Regions.Where(region => !used.Contains(region.Name))
                .Select(region => new TileDefinition { Id = ++next, Name = region.Name, Region = region.Name })],
        };

        static IEnumerable<string> Regions(TileDefinition tile) => new[] { tile.Region }.Concat(tile.Variants.Select(variant => variant.Region))
            .Concat(tile.Frames).Concat(tile.Rule?.Regions ?? []).Concat(tile.Rule?.Variants.Select(variant => variant.Region) ?? []).OfType<string>();
    }

    /// <summary>A rule whose images are consecutive regions of the sheet, in slot order from <paramref name="first"/>.</summary>
    public static TileRule RuleFrom(TileRule rule, SpriteSheet sheet, string first)
    {
        var start = sheet.Regions.Select((region, index) => (region, index)).FirstOrDefault(pair => pair.region.Name == first, (null!, -1)).Item2;
        if (start < 0) throw new ArgumentException($"The texture has no region '{first}'.");
        var count = TileRules.SlotCount(rule.Kind);
        if (start + count > sheet.Regions.Count) throw new ArgumentException($"A {rule.Kind} rule needs {count} regions from '{first}' on, and the texture has {sheet.Regions.Count - start}.");
        return rule with { Regions = [.. sheet.Regions.Skip(start).Take(count).Select(region => region.Name)] };
    }

    /// <summary>The region that stands for a tile in the palette.</summary>
    public static string? Icon(TileDefinition tile) =>
        tile.Frames is [var frame, ..] ? frame : tile.Region ?? tile.Rule?.Regions.LastOrDefault(region => region is { Length: > 0 });

    /// <summary>The region that <see cref="Icon"/> names and <paramref name="sheet"/> does not have, or null.</summary>
    public static string? MissingRegion(TileDefinition tile, SpriteSheet? sheet) => Icon(tile) is { Length: > 0 } region && sheet?.Find(region) is null ? region : null;

    /// <summary>What the connections of a rule slot are, for a person: "up, right, upper right".</summary>
    public static string Connections(TileRuleKind kind, int slot)
    {
        string[] names = kind switch
        {
            TileRuleKind.Edge16 => ["up", "right", "down", "left"],
            TileRuleKind.Corner16 => ["upper right", "lower right", "lower left", "upper left"],
            _ => ["up", "upper right", "right", "lower right", "down", "lower left", "left", "upper left"],
        };
        var mask = TileRules.SlotMask(kind, slot);
        return mask == 0 ? "alone" : string.Join(", ", names.Where((_, bit) => (mask & 1 << bit) != 0));
    }
}
