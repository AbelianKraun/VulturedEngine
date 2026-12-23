using System.Numerics;

namespace Vultured;

/// <summary>An edge of something solid, which lies to the left of the way from <paramref name="A"/> to <paramref name="B"/>.</summary>
internal readonly record struct SolidEdge(Vector2 A, Vector2 B);

/// <summary>
/// The edges of the solid tiles of a map, per chunk. The sides two solid tiles share are left out, across chunks too, and
/// sides in a row are one edge, so a floor of a hundred tiles is a few long edges.
/// </summary>
internal sealed class TileShadowOutline
{
    private static readonly Vector2[] FullCell = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
    private static readonly TileCell[] Around = [default, new(1, 0), new(-1, 0), new(0, 1), new(0, -1)];

    private sealed record Chunk(TileChunk?[] Sources, SolidEdge[] Edges);

    private readonly Dictionary<TileCell, Chunk> _chunks = [];
    private readonly Dictionary<int, Vector2[]?> _shapes = [];
    private readonly HashSet<TileCell> _present = [];
    private TilemapLayer[] _layers = [];
    private TilemapSettings? _settings;
    private Tileset? _tileset;

    /// <summary>Goes up when any edge changes.</summary>
    public int Version { get; private set; }
    /// <summary>The edges of every chunk that has any, in cells from the map's corner.</summary>
    public IEnumerable<SolidEdge[]> Chunks => _chunks.Values.Select(chunk => chunk.Edges).Where(edges => edges.Length > 0);

    public void Update(TilemapSettings? settings, Tileset? tileset)
    {
        if (settings is not { Enabled: true }) settings = null;
        if (ReferenceEquals(settings, _settings) && ReferenceEquals(tileset, _tileset)) return;
        if (!ReferenceEquals(tileset, _tileset))
        {
            _shapes.Clear();
            if (_chunks.Count > 0) Version++;
            _chunks.Clear();
        }
        (_settings, _tileset) = (settings, tileset);
        _layers = settings is null || tileset is null ? [] : [.. settings.Layers.Where(layer => layer.Collision)];
        _present.Clear();
        foreach (var layer in _layers) _present.UnionWith(layer.Tiles.Chunks.Keys);
        foreach (var at in _present)
        {
            TileChunk?[] sources = [.. _layers.SelectMany(layer => Around.Select(step => layer.Tiles.Chunk(new(at.X + step.X, at.Y + step.Y))))];
            if (_chunks.TryGetValue(at, out var known) && known.Sources.AsSpan().SequenceEqual(sources)) continue;
            _chunks[at] = new(sources, Build(at));
            Version++;
        }
        foreach (var at in _chunks.Keys)
            if (!_present.Contains(at))
            {
                _chunks.Remove(at);
                Version++;
            }
    }

    /// <summary>Whether a point, in cells, is inside a solid tile.</summary>
    public bool Contains(Vector2 point)
    {
        var (x, y) = ((int)MathF.Floor(point.X), (int)MathF.Floor(point.Y));
        var local = point - new Vector2(x, y);
        foreach (var layer in _layers)
            if (Shape(layer, x, y) is { } shape && (ReferenceEquals(shape, FullCell) || Inside(shape, local))) return true;
        return false;

        static bool Inside(Vector2[] shape, Vector2 at)
        {
            for (var index = 0; index < shape.Length; index++)
            {
                var (a, b) = (shape[index], shape[(index + 1) % shape.Length]);
                if ((b.X - a.X) * (at.Y - a.Y) - (b.Y - a.Y) * (at.X - a.X) < 0) return false;
            }
            return true;
        }
    }

    private SolidEdge[] Build(TileCell chunk)
    {
        var edges = new List<SolidEdge>();
        // The sides of cells by the line they lie on and the side of it that is solid, to join those that touch.
        var lines = new Dictionary<(bool Vertical, int Line, bool Positive), List<Vector2>>();
        var corner = new TileCell(chunk.X * TileChunk.Size, chunk.Y * TileChunk.Size);
        for (var y = corner.Y; y < corner.Y + TileChunk.Size; y++)
        for (var x = corner.X; x < corner.X + TileChunk.Size; x++)
        foreach (var layer in _layers)
        {
            if (Shape(layer, x, y) is not { } shape) continue;
            var origin = new Vector2(x, y);
            for (var index = 0; index < shape.Length; index++)
            {
                var (a, b) = (shape[index], shape[(index + 1) % shape.Length]);
                if (SideOf(a, b) is not { } side)
                {
                    if (a != b) edges.Add(new(origin + a, origin + b));
                    continue;
                }
                var (vertical, line, positive) = side switch
                {
                    0 => (false, y, true), 1 => (true, x + 1, true), 2 => (false, y + 1, false), _ => (true, x, false),
                };
                var (from, to) = vertical ? (MathF.Min(a.Y, b.Y), MathF.Max(a.Y, b.Y)) : (MathF.Min(a.X, b.X), MathF.Max(a.X, b.X));
                if (!lines.TryGetValue((vertical, line, positive), out var spans)) lines.Add((vertical, line, positive), spans = []);
                AddUncovered(spans, side, x, y, from, to);
            }
        }
        foreach (var ((vertical, line, positive), spans) in lines)
        {
            spans.Sort((a, b) => a.X.CompareTo(b.X));
            for (var index = 0; index < spans.Count;)
            {
                var (from, to) = (spans[index].X, spans[index].Y);
                while (++index < spans.Count && spans[index].X <= to + 1e-5f) to = MathF.Max(to, spans[index].Y);
                var (a, b) = vertical ? (new Vector2(line, from), new Vector2(line, to)) : (new Vector2(from, line), new Vector2(to, line));
                edges.Add(positive ? new(a, b) : new(b, a));
            }
        }
        return [.. edges];
    }

    /// <summary>Adds the part of a cell's side that no solid tile across it covers.</summary>
    private void AddUncovered(List<Vector2> spans, int side, int x, int y, float from, float to)
    {
        var (dx, dy, opposite) = side switch { 0 => (0, -1, 2), 1 => (1, 0, 3), 2 => (0, 1, 0), _ => (-1, 0, 1) };
        var offset = side is 0 or 2 ? x : y;
        List<Vector2> open = [new(from, to)];
        foreach (var layer in _layers)
        {
            if (Shape(layer, x + dx, y + dy) is not { } shape) continue;
            for (var index = 0; index < shape.Length; index++)
            {
                var (a, b) = (shape[index], shape[(index + 1) % shape.Length]);
                if (SideOf(a, b) != opposite) continue;
                var (low, high) = opposite is 0 or 2 ? (MathF.Min(a.X, b.X), MathF.Max(a.X, b.X)) : (MathF.Min(a.Y, b.Y), MathF.Max(a.Y, b.Y));
                for (var part = open.Count - 1; part >= 0; part--)
                {
                    var (start, end) = (open[part].X, open[part].Y);
                    if (high <= start || low >= end) continue;
                    open.RemoveAt(part);
                    if (low > start) open.Add(new(start, low));
                    if (high < end) open.Add(new(high, end));
                }
            }
        }
        foreach (var part in open) spans.Add(new(offset + part.X, offset + part.Y));
    }

    /// <summary>The side of the cell an edge lies on: 0 bottom, 1 right, 2 top, 3 left.</summary>
    private static int? SideOf(Vector2 a, Vector2 b) =>
        a.Y == b.Y && a.X != b.X ? a.Y == 0 ? 0 : a.Y == 1 ? 2 : null
        : a.X == b.X && a.Y != b.Y ? a.X == 1 ? 1 : a.X == 0 ? 3 : null : null;

    private Vector2[]? Shape(TilemapLayer layer, int x, int y)
    {
        var tile = layer.Tiles[new(x, y)];
        if (tile == 0) return null;
        if (_shapes.TryGetValue(tile, out var known)) return known;
        var shape = _tileset!.Find(tile) switch
        {
            { Collision: TileCollision.Full } => FullCell,
            { Collision: TileCollision.Polygon } solid => SpriteOutline.Area(solid.Polygon) < 0 ? [.. solid.Polygon.Reverse()] : solid.Polygon,
            _ => null,
        };
        _shapes.Add(tile, shape);
        return shape;
    }
}
