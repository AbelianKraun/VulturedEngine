using System.Collections.Frozen;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>The solid part of a tile.</summary>
public enum TileCollision
{
    None,
    /// <summary>The whole cell.</summary>
    Full,
    /// <summary>The convex <see cref="TileDefinition.Polygon"/>.</summary>
    Polygon,
}

/// <summary>An image that takes the place of a tile's own in some cells.</summary>
/// <param name="Weight">How often it shows, relative to the tile's own image, which has <see cref="TileDefinition.Weight"/>, and to the other variants.</param>
public sealed record TileVariant(string Region, float Weight = 1);

/// <summary>An image that takes the place of one slot of a rule tile in some cells. The slot's own image has weight 1.</summary>
public sealed record TileRuleVariant(int Slot, string Region, float Weight = 1);

/// <summary>Makes a tile pick its image from the cells around it, so a painted area gets its borders and corners.</summary>
public sealed record TileRule
{
    public TileRuleKind Kind { get; init; }
    /// <summary>One region of the texture per slot, in the order of <see cref="TileRules.SlotMask"/>. An empty or missing one shows the tile's own <see cref="TileDefinition.Region"/>.</summary>
    public string?[] Regions { get; init; } = [];
    public TileRuleVariant[] Variants { get; init; } = [];
    /// <summary>IDs of the other tiles this one joins. It always joins itself.</summary>
    public int[] ConnectsTo { get; init; } = [];
}

/// <summary>One kind of tile.</summary>
public sealed record TileDefinition
{
    public const int MaxId = 0xffff;

    /// <summary>What the map stores in a cell: 1 to <see cref="MaxId"/>. Keep it when the tileset changes.</summary>
    public int Id { get; init; }
    public string Name { get; init; } = "";
    /// <summary>Name of a region of the tileset's texture. The image fills the cell. Null shows the whole texture.</summary>
    public string? Region { get; init; }
    /// <summary>How often <see cref="Region"/> shows among the <see cref="Variants"/>.</summary>
    public float Weight { get; init; } = 1;
    /// <summary>Other images; each cell keeps the one it picks.</summary>
    public TileVariant[] Variants { get; init; } = [];
    /// <summary>Regions shown one after the other, in a loop, in place of <see cref="Region"/>. An animated tile has no variants and no rule.</summary>
    public string[] Frames { get; init; } = [];
    public float FrameRate { get; init; } = 8;
    public TileRule? Rule { get; init; }
    public TileCollision Collision { get; init; }
    /// <summary>The corners of a convex shape inside the cell, from (0, 0) at the lower left to (1, 1).</summary>
    public Vector2[] Polygon { get; init; } = [];
    /// <summary>A platform: a character stands on it, and passes through it from below and from the sides.</summary>
    public bool OneWay { get; init; }
    /// <summary>What the solid part is made of: the asset key of a <see cref="SurfaceType"/>, or a name a script registered. A friction or bounce of the type takes the place of the map's.</summary>
    public string? Surface { get; init; }
    /// <summary>Values for scripts, such as <c>damage = 10</c>.</summary>
    public Dictionary<string, string> Properties { get; init; } = [];

    /// <summary>A value of <see cref="Properties"/>, or null.</summary>
    public string? Property(string name) => Properties.GetValueOrDefault(name);
}

/// <summary>The tiles a <see cref="TilemapSettings"/> paints with: one texture, and what each tile shows, stops and means. Saved as a <c>.tileset</c> asset.</summary>
public sealed record Tileset
{
    public const string Extension = ".tileset";
    public const int MaxTiles = 16384;

    private (TileDefinition[] Tiles, FrozenDictionary<int, TileDefinition> ById)? _index;

    /// <summary>Asset key of an image with a sprite sheet, or of an atlas. Null draws white tiles.</summary>
    public string? Texture { get; init; }
    /// <summary>Tangent-space normal map with the same layout as the texture, for lit layers.</summary>
    public string? NormalMap { get; init; }
    public TileDefinition[] Tiles { get; init; } = [];

    /// <summary>The tile with an ID, or null.</summary>
    public TileDefinition? Find(int id) => ById.GetValueOrDefault(id);

    /// <summary>The first tile with a name, or null.</summary>
    public TileDefinition? Find(string name) => Array.Find(Tiles, tile => tile.Name == name);

    private FrozenDictionary<int, TileDefinition> ById
    {
        get
        {
            // A copy made with "with" keeps this field, so it only counts for the list it was made from.
            if (_index is { } index && ReferenceEquals(index.Tiles, Tiles)) return index.ById;
            var byId = Tiles.DistinctBy(tile => tile.Id).ToFrozenDictionary(tile => tile.Id);
            _index = (Tiles, byId);
            return byId;
        }
    }

    public bool Equals(Tileset? other) => other is not null && Texture == other.Texture && NormalMap == other.NormalMap && ReferenceEquals(Tiles, other.Tiles);
    public override int GetHashCode() => HashCode.Combine(Texture, NormalMap, Tiles);

    /// <summary>One tile per region of a texture, with IDs from 1 in the regions' order.</summary>
    public static Tileset FromSheet(string? texture, SpriteSheet sheet, TileCollision collision = TileCollision.None) => new()
    {
        Texture = texture,
        Tiles = [.. sheet.Regions.Select((region, index) => new TileDefinition { Id = index + 1, Name = region.Name, Region = region.Name, Collision = collision })],
    };

    /// <exception cref="InvalidDataException">The text is not a tileset.</exception>
    public static Tileset Parse(string json)
    {
        try
        {
            var tileset = JsonSerializer.Deserialize(json, TilesetJson.Default.Tileset) ?? throw new InvalidDataException("The tileset is empty.");
            tileset.Validate();
            return tileset;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidDataException($"The tileset cannot be read. {error.Message}", error);
        }
    }

    public string ToJson() => JsonSerializer.Serialize(this, TilesetJson.Default.Tileset);

    /// <exception cref="ArgumentException">A tile repeats an ID or holds a value out of range.</exception>
    public void Validate()
    {
        if (Tiles is null) throw new ArgumentException("A tileset needs a list of tiles.");
        if (Tiles.Length > MaxTiles) throw new ArgumentException($"A tileset holds at most {MaxTiles} tiles.");
        var ids = new HashSet<int>();
        foreach (var tile in Tiles)
        {
            if (tile is null) throw new ArgumentException("A tileset cannot hold an empty tile.");
            if (tile.Id is < 1 or > TileDefinition.MaxId) throw new ArgumentException($"The tile '{tile.Name}' needs an ID from 1 to {TileDefinition.MaxId}.");
            if (!ids.Add(tile.Id)) throw new ArgumentException($"Two tiles have the ID {tile.Id}.");
            Check(tile);
        }
    }

    private static void Check(TileDefinition tile)
    {
        var name = tile.Name is { Length: > 0 } text ? $"{tile.Id} '{text}'" : tile.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (tile.Name is null || tile.Variants is null || tile.Frames is null || tile.Polygon is null || tile.Properties is null)
            throw new ArgumentException($"The lists of tile {name} cannot be null.");
        if (!Enum.IsDefined(tile.Collision)) throw new ArgumentException($"Choose a listed collision for tile {name}.");
        if (!(tile.FrameRate is > 0 and <= 1000)) throw new ArgumentException($"The frame rate of tile {name} must be positive, up to 1000.");
        if (!Weight(tile.Weight) || tile.Variants.Any(variant => variant is null || !Weight(variant.Weight)))
            throw new ArgumentException($"The weights of tile {name} cannot be negative.");
        if (tile.Collision == TileCollision.Polygon && !IsConvex(tile.Polygon))
            throw new ArgumentException($"The collision polygon of tile {name} needs 3 to 16 corners of a convex shape, from 0 to 1.");
        if (tile.Rule is not { } rule) return;
        if (!Enum.IsDefined(rule.Kind)) throw new ArgumentException($"Choose a listed rule for tile {name}.");
        var slots = TileRules.SlotCount(rule.Kind);
        if (rule.Regions is null || rule.Variants is null || rule.ConnectsTo is null) throw new ArgumentException($"The lists of tile {name} cannot be null.");
        if (rule.Regions.Length > slots) throw new ArgumentException($"The rule of tile {name} has {slots} images.");
        if (rule.Variants.Any(variant => variant is null || variant.Slot < 0 || variant.Slot >= slots || !Weight(variant.Weight)))
            throw new ArgumentException($"The rule variants of tile {name} need a slot from 0 to {slots - 1} and a weight that is not negative.");

        static bool Weight(float value) => value >= 0 && float.IsFinite(value);
    }

    private static bool IsConvex(Vector2[] points)
    {
        if (points.Length is < 3 or > 16 || points.Any(point => !(point.X is >= 0 and <= 1 && point.Y is >= 0 and <= 1))) return false;
        var (area, sign) = (0f, 0);
        for (var index = 0; index < points.Length; index++)
        {
            var (a, b, c) = (points[index], points[(index + 1) % points.Length], points[(index + 2) % points.Length]);
            area += a.X * b.Y - b.X * a.Y;
            var turn = (b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X);
            if (MathF.Abs(turn) < 1e-7f) continue;
            if (sign == -Math.Sign(turn)) return false;
            sign = Math.Sign(turn);
        }
        return MathF.Abs(area) > 1e-4f;
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, UseStringEnumConverter = true, WriteIndented = true, IncludeFields = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Tileset))]
internal sealed partial class TilesetJson : JsonSerializerContext;
