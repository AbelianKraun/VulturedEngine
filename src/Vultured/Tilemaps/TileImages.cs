using System.Numerics;

namespace Vultured;

/// <summary>A tile's place in the texture: coordinates at the left, bottom, right and top, and the bounds a filter must stay in.</summary>
internal readonly record struct TileImage(Vector4 Uv, Vector4 Clamp);

/// <summary>Images picked by weight. The first one is the tile's own.</summary>
internal readonly struct TileChoice(TileImage[] images, float[] totals)
{
    public TileImage Pick(uint hash)
    {
        if (images.Length == 1 || totals[^1] <= 0) return images[0];
        var at = hash * (1.0 / 4294967296.0) * totals[^1];
        for (var index = 0; index < images.Length; index++)
            if (at < totals[index]) return images[index];
        return images[^1];
    }
}

/// <summary>What one tile draws, ready for the chunks.</summary>
internal sealed class TileLook(int id, TileChoice own, TileImage[] frames, float frameRate, TileRuleKind kind, TileChoice[]? slots, HashSet<int> connects)
{
    public TileImage[] Frames => frames;
    public float FrameRate => frameRate;
    public bool HasRule => slots is not null;

    public bool Connects(int tile) => tile == id || tile != 0 && connects.Contains(tile);
    public TileImage Pick(int neighbours, uint hash) => (slots is null ? own : slots[TileRules.Slot(kind, neighbours)]).Pick(hash);
}

/// <summary>The regions of a tileset looked up in the texture it draws with.</summary>
internal sealed class TileImages
{
    private readonly Dictionary<int, TileLook> _looks = [];

    /// <param name="missing">Called with the name of each region the texture does not have; such a tile shows the whole texture.</param>
    public TileImages(Tileset tileset, Texture? texture, Action<string> missing)
    {
        var sheet = texture?.Sprites;
        // Regions are measured in the imported size, which a web export may have reduced.
        var (width, height) = sheet is null ? (1f, 1f) : (sheet.Width, sheet.Height);
        var half = texture is null ? default : new Vector2(0.5f / texture.Width, 0.5f / texture.Height);
        foreach (var tile in tileset.Tiles)
        {
            if (_looks.ContainsKey(tile.Id)) continue;
            TileChoice[]? slots = null;
            if (tile.Rule is { } rule && tile.Frames.Length == 0)
            {
                slots = new TileChoice[TileRules.SlotCount(rule.Kind)];
                for (var slot = 0; slot < slots.Length; slot++)
                {
                    var region = slot < rule.Regions.Length && rule.Regions[slot] is { Length: > 0 } named ? named : tile.Region;
                    slots[slot] = Choice(region, 1, rule.Variants.Where(variant => variant.Slot == slot).Select(variant => (variant.Region, variant.Weight)));
                }
            }
            _looks.Add(tile.Id, new(tile.Id, Choice(tile.Region, tile.Weight, tile.Variants.Select(variant => (variant.Region, variant.Weight))),
                [.. tile.Frames.Select(Image)], tile.FrameRate, tile.Rule?.Kind ?? default, slots, [.. tile.Rule?.ConnectsTo ?? []]));
        }

        TileChoice Choice(string? region, float weight, IEnumerable<(string Region, float Weight)> variants)
        {
            var images = new List<TileImage> { Image(region) };
            var totals = new List<float> { weight };
            foreach (var variant in variants)
            {
                images.Add(Image(variant.Region));
                totals.Add(totals[^1] + variant.Weight);
            }
            return new([.. images], [.. totals]);
        }

        TileImage Image(string? name)
        {
            var region = name is { Length: > 0 } ? sheet?.Find(name) : null;
            if (region is null && name is { Length: > 0 } && texture is not null) missing(name);
            var (u0, v0, u1, v1) = region is null ? (0, 0, 1, 1)
                : (region.X / width, region.Y / height, (region.X + region.Width) / width, (region.Y + region.Height) / height);
            var (x, y) = (MathF.Min(half.X, (u1 - u0) / 2), MathF.Min(half.Y, (v1 - v0) / 2));
            return new(new(u0, v1, u1, v0), new(u0 + x, v0 + y, u1 - x, v1 - y));
        }
    }

    public TileLook? this[int tile] => _looks.GetValueOrDefault(tile);

    /// <summary>A number that looks random and never changes for a cell.</summary>
    public static uint Hash(int x, int y, int seed)
    {
        var hash = (uint)x * 0x8da6b343 ^ (uint)y * 0xd8163841 ^ (uint)seed * 0xcb1ab31f;
        hash = (hash ^ hash >> 16) * 0x7feb352d;
        hash = (hash ^ hash >> 15) * 0x846ca68b;
        return hash ^ hash >> 16;
    }
}
