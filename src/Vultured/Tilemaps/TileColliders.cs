using System.Numerics;

namespace Vultured;

/// <summary>One solid piece of a tilemap, in cells from the map's corner: a rectangle, or a convex polygon inside one cell.</summary>
internal readonly record struct TileCollider(Vector2 Min, Vector2 Max, Vector2[]? Polygon, bool OneWay, string? Surface = null)
{
    /// <summary>The corners, after <paramref name="scale"/>, going counterclockwise when the scale is positive.</summary>
    public Vector2[] Outline(Vector2 scale)
    {
        Vector2[] corners = Polygon is null ? [Min, new(Max.X, Min.Y), Max, new(Min.X, Max.Y)] : [.. Polygon];
        for (var index = 0; index < corners.Length; index++) corners[index] *= scale;
        return corners;
    }

    /// <summary>How high the top of a convex outline is at <paramref name="x"/>, or at its nearest end beyond it.</summary>
    public static float TopAt(ReadOnlySpan<Vector2> outline, float x)
    {
        var (left, right) = (float.PositiveInfinity, float.NegativeInfinity);
        foreach (var corner in outline) (left, right) = (MathF.Min(left, corner.X), MathF.Max(right, corner.X));
        x = Math.Clamp(x, left, right);
        var top = float.NegativeInfinity;
        for (var index = 0; index < outline.Length; index++)
        {
            var (a, b) = (outline[index], outline[(index + 1) % outline.Length]);
            if (a.X > b.X) (a, b) = (b, a);
            if (x < a.X || x > b.X) continue;
            top = MathF.Max(top, b.X - a.X < 1e-6f ? MathF.Max(a.Y, b.Y) : float.Lerp(a.Y, b.Y, (x - a.X) / (b.X - a.X)));
        }
        return top;
    }
}

/// <summary>The solid pieces of a map per chunk, made again only for the chunks that changed.</summary>
internal sealed class TilemapShapes
{
    private sealed record Chunk(TileChunk?[] Sources, List<TileCollider> Pieces);

    private readonly Dictionary<TileCell, Chunk> _chunks = [];
    private readonly HashSet<TileCell> _present = [];
    private TilemapSettings? _settings;
    private Tileset? _tileset;

    /// <summary>The chunks the last <see cref="Update"/> made again or emptied.</summary>
    public List<TileCell> Changed { get; } = [];
    public IEnumerable<TileCell> Chunks => _chunks.Keys;
    /// <summary>Whether any chunk has a piece.</summary>
    public bool Solid { get; private set; }
    public IReadOnlyList<TileCollider> Pieces(TileCell chunk) => _chunks.TryGetValue(chunk, out var found) ? found.Pieces : [];

    /// <summary>Follows the map's tiles. A map that is off has no pieces.</summary>
    public void Update(Tilemap map)
    {
        Changed.Clear();
        var settings = map.Node.Components?.Tilemap is { Enabled: true } enabled ? enabled : null;
        var tileset = settings is null ? null : map.Tileset;
        if (ReferenceEquals(settings, _settings) && ReferenceEquals(tileset, _tileset)) return;
        var rebuild = !ReferenceEquals(tileset, _tileset);
        (_settings, _tileset) = (settings, tileset);
        _present.Clear();
        if (settings is not null && tileset is not null)
        {
            var layers = settings.Layers.Where(layer => layer.Collision).ToArray();
            foreach (var layer in layers) _present.UnionWith(layer.Tiles.Chunks.Keys);
            foreach (var at in _present)
            {
                if (!rebuild && _chunks.TryGetValue(at, out var known) && Same(known.Sources, layers, at)) continue;
                _chunks[at] = new([.. layers.Select(layer => layer.Tiles.Chunk(at))], TileColliders.Build(settings, tileset, at));
                Changed.Add(at);
            }
        }
        foreach (var at in _chunks.Keys)
            if (!_present.Contains(at))
            {
                _chunks.Remove(at);
                Changed.Add(at);
            }
        if (Changed.Count > 0) Solid = _chunks.Values.Any(chunk => chunk.Pieces.Count > 0);
    }

    private static bool Same(TileChunk?[] sources, TilemapLayer[] layers, TileCell at)
    {
        if (sources.Length != layers.Length) return false;
        for (var index = 0; index < layers.Length; index++)
            if (!ReferenceEquals(sources[index], layers[index].Tiles.Chunk(at))) return false;
        return true;
    }
}

/// <summary>Joins the solid tiles of a chunk into few pieces.</summary>
internal static class TileColliders
{
    /// <summary>
    /// The pieces of one chunk over every layer that collides. Whole cells join into rectangles; rectangles that span
    /// the width of their cell, such as platforms and half blocks, join along their row; other shapes stay as they are.
    /// Only tiles with the same surface join.
    /// </summary>
    public static List<TileCollider> Build(TilemapSettings settings, Tileset tileset, TileCell at)
    {
        var pieces = new List<TileCollider>();
        var solids = new List<(string? Surface, bool[] Cells)>();
        var rows = new Dictionary<(float Bottom, float Top, bool OneWay, string? Surface), bool[]>();
        var origin = new Vector2(at.X, at.Y) * TileChunk.Size;
        foreach (var layer in settings.Layers)
        {
            if (!layer.Collision || layer.Tiles.Chunk(at) is not { } chunk) continue;
            var tiles = chunk.Tiles;
            for (var index = 0; index < TileChunk.Area; index++)
            {
                if (tiles[index] == 0 || tileset.Find(tiles[index]) is not { Collision: not TileCollision.None } tile) continue;
                var surface = string.IsNullOrEmpty(tile.Surface) ? null : tile.Surface;
                var (min, max) = tile.Collision == TileCollision.Full ? (Vector2.Zero, Vector2.One) : Box(tile.Polygon);
                if (tile.Collision == TileCollision.Polygon && !IsBox(tile.Polygon, min, max) || min.X > 0 || max.X < 1)
                {
                    var corner = origin + new Vector2(index % TileChunk.Size, index / TileChunk.Size);
                    pieces.Add(IsBox(tile.Polygon, min, max) ? new(corner + min, corner + max, null, tile.OneWay, surface)
                        : new(corner + min, corner + max, [.. tile.Polygon.Select(point => corner + point)], tile.OneWay, surface));
                }
                else if (!tile.OneWay && min.Y <= 0 && max.Y >= 1)
                {
                    // Where layers overlap the upper one is what shows.
                    foreach (var (_, other) in solids) other[index] = false;
                    var same = solids.FindIndex(group => group.Surface == surface);
                    if (same < 0)
                    {
                        same = solids.Count;
                        solids.Add((surface, new bool[TileChunk.Area]));
                    }
                    solids[same].Cells[index] = true;
                }
                else
                {
                    var key = (min.Y, max.Y, tile.OneWay, surface);
                    if (!rows.TryGetValue(key, out var row)) rows.Add(key, row = new bool[TileChunk.Area]);
                    row[index] = true;
                }
            }
        }

        // Rows first suits floors and columns first suits walls; the chunk takes whichever leaves fewer pieces.
        foreach (var (surface, solid) in solids)
        {
            var wide = Rectangles(solid, across: true);
            var tall = Rectangles(solid, across: false);
            foreach (var (x, y, width, height) in tall.Count < wide.Count ? tall : wide)
                pieces.Add(new(origin + new Vector2(x, y), origin + new Vector2(x + width, y + height), null, false, surface));
        }
        foreach (var ((bottom, top, oneWay, surface), cells) in rows)
            for (var y = 0; y < TileChunk.Size; y++)
            for (var x = 0; x < TileChunk.Size; x++)
            {
                if (!cells[y * TileChunk.Size + x]) continue;
                var first = x;
                while (x + 1 < TileChunk.Size && cells[y * TileChunk.Size + x + 1]) x++;
                pieces.Add(new(origin + new Vector2(first, y + bottom), origin + new Vector2(x + 1, y + top), null, oneWay, surface));
            }
        return pieces;
    }

    /// <summary>Covers the cells with rectangles, each grown as far as it goes along one axis and then along the other.</summary>
    private static List<(int X, int Y, int Width, int Height)> Rectangles(bool[] cells, bool across)
    {
        var free = (bool[])cells.Clone();
        var found = new List<(int, int, int, int)>();
        for (var v = 0; v < TileChunk.Size; v++)
        for (var u = 0; u < TileChunk.Size; u++)
        {
            if (!Free(u, v)) continue;
            var (length, depth) = (1, 1);
            while (u + length < TileChunk.Size && Free(u + length, v)) length++;
            while (v + depth < TileChunk.Size && Row(u, v + depth, length)) depth++;
            for (var j = v; j < v + depth; j++)
            for (var i = u; i < u + length; i++)
                free[At(i, j)] = false;
            found.Add(across ? (u, v, length, depth) : (v, u, depth, length));
        }
        return found;

        int At(int u, int v) => across ? v * TileChunk.Size + u : u * TileChunk.Size + v;
        bool Free(int u, int v) => free[At(u, v)];
        bool Row(int u, int v, int length)
        {
            for (var i = u; i < u + length; i++)
                if (!Free(i, v)) return false;
            return true;
        }
    }

    private static (Vector2 Min, Vector2 Max) Box(Vector2[] points)
    {
        var (min, max) = (points[0], points[0]);
        foreach (var point in points) (min, max) = (Vector2.Min(min, point), Vector2.Max(max, point));
        return (min, max);
    }

    private static bool IsBox(Vector2[] points, Vector2 min, Vector2 max) =>
        points.Length == 4 && points.All(point => (point.X == min.X || point.X == max.X) && (point.Y == min.Y || point.Y == max.Y));
}
