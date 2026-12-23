using System.Buffers;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>A cell of a tilemap: X grows to the right and Y grows up. Cell (0, 0) has its lower left corner on the node.</summary>
public readonly record struct TileCell(int X, int Y)
{
    public static TileCell operator +(TileCell a, TileCell b) => new(a.X + b.X, a.Y + b.Y);
}

/// <summary>32 by 32 tiles, row by row from the bottom left. Never changes once built.</summary>
internal sealed class TileChunk
{
    public const int Size = 32;
    public const int Area = Size * Size;

    private readonly int[] _tiles;
    private string? _encoded;

    /// <summary>Takes ownership of <paramref name="tiles"/>.</summary>
    public TileChunk(int[] tiles)
    {
        _tiles = tiles;
        foreach (var tile in tiles)
            if (tile != 0) Count++;
    }

    /// <summary>Tiles that are not empty.</summary>
    public int Count { get; }
    public ReadOnlySpan<int> Tiles => _tiles;

    /// <summary>Runs of equal tiles as pairs of variable-length numbers (length, tile), in base64. Kept, so saving a map again only encodes the chunks that changed.</summary>
    public string Encoded => _encoded ??= Encode();

    private string Encode()
    {
        var bytes = new ArrayBufferWriter<byte>();
        for (var start = 0; start < Area;)
        {
            var end = start + 1;
            while (end < Area && _tiles[end] == _tiles[start]) end++;
            Write((uint)(end - start));
            Write((uint)_tiles[start]);
            start = end;
        }
        return Convert.ToBase64String(bytes.WrittenSpan);

        void Write(uint value)
        {
            for (; value >= 0x80; value >>= 7) bytes.Write([(byte)(value | 0x80)]);
            bytes.Write([(byte)value]);
        }
    }

    /// <exception cref="FormatException">The text is not a chunk's runs.</exception>
    public static TileChunk Decode(string text)
    {
        var bytes = Convert.FromBase64String(text);
        var tiles = new int[Area];
        var (at, filled) = (0, 0);
        while (at < bytes.Length)
        {
            var length = Read();
            var tile = Read();
            if (length == 0 || length > Area - filled || tile > TileDefinition.MaxId) throw new FormatException("A tilemap chunk is damaged.");
            tiles.AsSpan(filled, (int)length).Fill((int)tile);
            filled += (int)length;
        }
        return filled == Area ? new TileChunk(tiles) { _encoded = text } : throw new FormatException("A tilemap chunk is damaged.");

        uint Read()
        {
            uint value = 0;
            for (var shift = 0; shift < 32; shift += 7)
            {
                if (at >= bytes.Length) break;
                var part = bytes[at++];
                value |= (uint)(part & 0x7f) << shift;
                if (part < 0x80) return value;
            }
            throw new FormatException("A tilemap chunk is damaged.");
        }
    }
}

/// <summary>
/// The tiles of one layer: a tile ID per cell, 0 where it is empty, stored in chunks of 32 by 32 cells. A grid never changes;
/// each <c>With</c> method returns a new one that shares the untouched chunks. To change many cells, use one call for all of
/// them, because every call copies the chunks it touches.
/// </summary>
[JsonConverter(typeof(TileGridConverter))]
public sealed class TileGrid
{
    /// <summary>Cells go from minus this to this, on both axes.</summary>
    public const int MaxCoordinate = 1 << 20;
    /// <summary>The most cells one fill changes.</summary>
    public const int MaxFill = 1 << 24;

    public static TileGrid Empty { get; } = new(ImmutableDictionary<TileCell, TileChunk>.Empty);

    private readonly ImmutableDictionary<TileCell, TileChunk> _chunks;
    private (TileCell Min, TileCell Max)? _bounds;

    private TileGrid(ImmutableDictionary<TileCell, TileChunk> chunks) => _chunks = chunks;

    /// <summary>Cells that hold a tile.</summary>
    public int Count
    {
        get
        {
            var count = 0;
            foreach (var (_, chunk) in _chunks) count += chunk.Count;
            return count;
        }
    }

    /// <summary>The tile at a cell, or 0.</summary>
    public int this[int x, int y] => Chunk(ChunkOf(new(x, y))) is { } chunk ? chunk.Tiles[IndexOf(x, y)] : 0;
    public int this[TileCell cell] => this[cell.X, cell.Y];

    /// <summary>The first and the last cell of the rectangle around every tile, or null when the grid is empty.</summary>
    public (TileCell Min, TileCell Max)? Bounds
    {
        get
        {
            if (_bounds is not null || _chunks.IsEmpty) return _bounds;
            var (minX, minY, maxX, maxY) = (int.MaxValue, int.MaxValue, int.MinValue, int.MinValue);
            foreach (var (at, chunk) in _chunks)
            {
                var tiles = chunk.Tiles;
                for (var index = 0; index < TileChunk.Area; index++)
                {
                    if (tiles[index] == 0) continue;
                    var (x, y) = (at.X * TileChunk.Size + index % TileChunk.Size, at.Y * TileChunk.Size + index / TileChunk.Size);
                    (minX, minY, maxX, maxY) = (Math.Min(minX, x), Math.Min(minY, y), Math.Max(maxX, x), Math.Max(maxY, y));
                }
            }
            return _bounds = (new(minX, minY), new(maxX, maxY));
        }
    }

    internal ImmutableDictionary<TileCell, TileChunk> Chunks => _chunks;
    internal TileChunk? Chunk(TileCell chunk) => _chunks.GetValueOrDefault(chunk);
    internal static TileCell ChunkOf(TileCell cell) => new(cell.X >> 5, cell.Y >> 5);
    internal static int IndexOf(int x, int y) => (y & (TileChunk.Size - 1)) * TileChunk.Size + (x & (TileChunk.Size - 1));

    /// <summary>A grid with <paramref name="tile"/> at a cell; 0 empties it.</summary>
    public TileGrid With(TileCell cell, int tile)
    {
        var edit = new Edit(this);
        edit.Set(cell, tile);
        return edit.Build();
    }

    /// <summary>A grid with every listed cell changed. A cell listed twice keeps the last tile.</summary>
    public TileGrid With(IEnumerable<(TileCell Cell, int Tile)> tiles)
    {
        var edit = new Edit(this);
        foreach (var (cell, tile) in tiles) edit.Set(cell, tile);
        return edit.Build();
    }

    /// <summary>A grid with the rectangle between two cells, both included, filled with <paramref name="tile"/>.</summary>
    public TileGrid WithRectangle(TileCell from, TileCell to, int tile)
    {
        var (min, max) = (new TileCell(Math.Min(from.X, to.X), Math.Min(from.Y, to.Y)), new TileCell(Math.Max(from.X, to.X), Math.Max(from.Y, to.Y)));
        CheckCell(min);
        CheckCell(max);
        if ((max.X - min.X + 1L) * (max.Y - min.Y + 1L) > MaxFill) throw new ArgumentException($"Fill at most {MaxFill} cells at a time.");
        var edit = new Edit(this);
        for (var y = min.Y; y <= max.Y; y++)
        for (var x = min.X; x <= max.X; x++)
            edit.Set(new(x, y), tile);
        return edit.Build();
    }

    /// <summary>
    /// A grid with the connected cells that hold the same tile as <paramref name="cell"/> changed to <paramref name="tile"/>.
    /// The fill stays inside <paramref name="min"/> and <paramref name="max"/>, both included.
    /// </summary>
    public TileGrid WithFlood(TileCell cell, int tile, TileCell min, TileCell max)
    {
        CheckCell(min);
        CheckCell(max);
        CheckTile(tile);
        var replaced = this[cell];
        if (replaced == tile || !Inside(cell)) return this;
        var edit = new Edit(this);
        var filled = 0;
        var pending = new Stack<TileCell>();
        pending.Push(cell);
        while (pending.TryPop(out var at))
        {
            if (edit.Get(at) != replaced) continue;
            // A whole run of the row at once, then the cells above and below that start another run.
            var (left, right) = (at.X, at.X);
            while (left > min.X && edit.Get(new(left - 1, at.Y)) == replaced) left--;
            while (right < max.X && edit.Get(new(right + 1, at.Y)) == replaced) right++;
            if ((filled += right - left + 1) > MaxFill) throw new ArgumentException($"Fill at most {MaxFill} cells at a time.");
            for (var x = left; x <= right; x++) edit.Set(new(x, at.Y), tile);
            for (var step = -1; step <= 1; step += 2)
            {
                var y = at.Y + step;
                if (y < min.Y || y > max.Y) continue;
                for (var x = left; x <= right; x++)
                    if (edit.Get(new(x, y)) == replaced && (x == right || edit.Get(new(x + 1, y)) != replaced)) pending.Push(new(x, y));
            }
        }
        return edit.Build();

        bool Inside(TileCell at) => at.X >= min.X && at.X <= max.X && at.Y >= min.Y && at.Y <= max.Y;
    }

    internal static void CheckCell(TileCell cell)
    {
        if (cell.X is < -MaxCoordinate or > MaxCoordinate || cell.Y is < -MaxCoordinate or > MaxCoordinate)
            throw new ArgumentOutOfRangeException(nameof(cell), $"Tile cells go from -{MaxCoordinate} to {MaxCoordinate}.");
    }

    internal static void CheckTile(int tile)
    {
        if (tile is < 0 or > TileDefinition.MaxId) throw new ArgumentOutOfRangeException(nameof(tile), $"A tile ID is 0, for an empty cell, to {TileDefinition.MaxId}.");
    }

    internal static TileGrid FromChunks(IEnumerable<KeyValuePair<TileCell, TileChunk>> chunks) => new(chunks.ToImmutableDictionary());

    /// <summary>Collects changes and copies each chunk they touch once.</summary>
    private sealed class Edit(TileGrid source)
    {
        private readonly Dictionary<TileCell, int[]> _changed = [];
        private TileCell _at = new(int.MinValue, 0);
        private int[]? _tiles;

        public int Get(TileCell cell) => _changed.TryGetValue(ChunkOf(cell), out var tiles) ? tiles[IndexOf(cell.X, cell.Y)] : source[cell];

        public void Set(TileCell cell, int tile)
        {
            CheckCell(cell);
            CheckTile(tile);
            var at = ChunkOf(cell);
            if (_tiles is null || at != _at)
            {
                if (!_changed.TryGetValue(at, out _tiles))
                {
                    if (source[cell] == tile) return;
                    _changed[at] = _tiles = source.Chunk(at)?.Tiles.ToArray() ?? new int[TileChunk.Area];
                }
                _at = at;
            }
            _tiles[IndexOf(cell.X, cell.Y)] = tile;
        }

        public TileGrid Build()
        {
            if (_changed.Count == 0) return source;
            var chunks = source._chunks.ToBuilder();
            foreach (var (at, tiles) in _changed)
            {
                var chunk = new TileChunk(tiles);
                if (chunk.Count == 0) chunks.Remove(at);
                else chunks[at] = chunk;
            }
            return new(chunks.ToImmutable());
        }
    }
}

/// <summary>Writes a grid as an array of { x, y, tiles } chunks, ordered so that a small edit is a small change in the file.</summary>
internal sealed class TileGridConverter : JsonConverter<TileGrid>
{
    public override void Write(Utf8JsonWriter writer, TileGrid value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var (at, chunk) in value.Chunks.OrderBy(pair => pair.Key.Y).ThenBy(pair => pair.Key.X))
        {
            writer.WriteStartObject();
            writer.WriteNumber("x", at.X);
            writer.WriteNumber("y", at.Y);
            writer.WriteString("tiles", chunk.Encoded);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    public override TileGrid Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        const int limit = TileGrid.MaxCoordinate / TileChunk.Size;
        try
        {
            var chunks = new Dictionary<TileCell, TileChunk>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                var at = new TileCell(item.GetProperty("x").GetInt32(), item.GetProperty("y").GetInt32());
                if (at.X is < -limit or >= limit || at.Y is < -limit or >= limit) throw new FormatException("A tilemap chunk is out of range.");
                var chunk = TileChunk.Decode(item.GetProperty("tiles").GetString() ?? "");
                if (chunk.Count > 0) chunks.Add(at, chunk);
            }
            return TileGrid.FromChunks(chunks);
        }
        catch (Exception error) when (error is FormatException or ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            throw new JsonException($"The tiles of a tilemap cannot be read. {error.Message}", error);
        }
    }
}
