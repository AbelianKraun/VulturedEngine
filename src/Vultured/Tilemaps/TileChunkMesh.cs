using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vultured;

/// <summary>What a tilemap layer applies to all its tiles at draw time, so moving or fading a map rebuilds nothing.</summary>
/// <param name="Code">What <see cref="SpriteBatcher.Code"/> gives the layer. Sprites carry their own.</param>
internal readonly record struct SpriteSpace(Matrix4x4 World, Vector4 Tint, float NormalStrength, float Code = 0)
{
    public static readonly SpriteSpace Identity = new(Matrix4x4.Identity, Vector4.One, 1);
}

/// <summary>The cells of a chunk with one animated tile: <paramref name="Count"/> instances from <paramref name="First"/> for each frame in turn.</summary>
internal readonly record struct TileAnimation(int First, int Count, int Frames, float Rate)
{
    public int FirstAt(double seconds) => First + (int)((long)(seconds * Rate) % Frames) * Count;
}

/// <summary>The tiles of one chunk in the map's space, made once and drawn until the chunk or a neighbour that a rule reads changes.</summary>
internal sealed class TileChunkMesh
{
    [InlineArray(9)]
    private struct Sources { private TileChunk? _first; }

    private Sources _sources;
    private readonly bool _rules;

    /// <summary>First the tiles that never change, then those of <see cref="Animations"/>.</summary>
    public SpriteInstance[] Tiles { get; }
    public int StaticCount { get; }
    public TileAnimation[] Animations { get; }
    /// <summary>When a view last drew it, in milliseconds of <see cref="Environment.TickCount64"/>.</summary>
    public long LastUsed { get; set; }

    public TileChunkMesh(TileGrid grid, TileCell at, TileImages images, Vector2 cellSize, int seed)
    {
        for (var index = 0; index < 9; index++) _sources[index] = grid.Chunk(Around(at, index));
        var tiles = _sources[4]!.Tiles;
        var instances = new List<SpriteInstance>(_sources[4]!.Count);
        var animated = new Dictionary<TileLook, List<(Vector2 Corner, Vector2 Size)>>();
        var (left, bottom) = (at.X * TileChunk.Size, at.Y * TileChunk.Size);
        for (var index = 0; index < TileChunk.Area; index++)
        {
            if (tiles[index] == 0 || images[tiles[index]] is not { } look) continue;
            var (x, y) = (left + index % TileChunk.Size, bottom + index / TileChunk.Size);
            // The far edge is the next cell's near edge, computed the same way, so no gap opens between them.
            var corner = new Vector2(x, y) * cellSize;
            var size = new Vector2(x + 1, y + 1) * cellSize - corner;
            if (look.Frames.Length > 0)
            {
                if (!animated.TryGetValue(look, out var cells)) animated.Add(look, cells = []);
                cells.Add((corner, size));
                continue;
            }
            var neighbours = 0;
            if (look.HasRule)
            {
                _rules = true;
                for (var bit = 0; bit < 8; bit++)
                    if (look.Connects(Tile(x + TileRules.Neighbours[bit].X, y + TileRules.Neighbours[bit].Y))) neighbours |= 1 << bit;
            }
            instances.Add(Instance(corner, size, look.Pick(neighbours, TileImages.Hash(x, y, seed))));
        }
        StaticCount = instances.Count;
        Animations = new TileAnimation[animated.Count];
        var animation = 0;
        foreach (var (look, cells) in animated)
        {
            Animations[animation++] = new(instances.Count, cells.Count, look.Frames.Length, look.FrameRate);
            foreach (var frame in look.Frames)
                foreach (var (corner, size) in cells) instances.Add(Instance(corner, size, frame));
        }
        Tiles = [.. instances];

        int Tile(int x, int y)
        {
            var (column, row) = ((x >> 5) - at.X + 1, (y >> 5) - at.Y + 1);
            return _sources[row * 3 + column] is { } chunk ? chunk.Tiles[TileGrid.IndexOf(x, y)] : 0;
        }
    }

    private static SpriteInstance Instance(Vector2 corner, Vector2 size, in TileImage image) => new()
    {
        Origin = new(corner, 0, 1),
        AxisX = new(size.X, 0, 0, 1),
        AxisY = new(0, size.Y, 0, 1),
        Uv = image.Uv,
        Clamp = image.Clamp,
        Color = Vector4.One,
    };

    /// <summary>Whether <paramref name="grid"/> still has the tiles this was made from.</summary>
    public bool Matches(TileGrid grid, TileCell at)
    {
        if (!ReferenceEquals(grid.Chunk(at), _sources[4])) return false;
        if (!_rules) return true;
        for (var index = 0; index < 9; index++)
        {
            var chunk = grid.Chunk(Around(at, index));
            if (ReferenceEquals(chunk, _sources[index])) continue;
            if (!SameBorder(chunk, _sources[index], index % 3 - 1, index / 3 - 1)) return false;
            _sources[index] = chunk;
        }
        return true;
    }

    /// <summary>Whether two versions of the neighbour at (<paramref name="dx"/>, <paramref name="dy"/>) have the same tiles where the rules of this chunk look.</summary>
    private static bool SameBorder(TileChunk? a, TileChunk? b, int dx, int dy)
    {
        var (left, right) = Side(dx);
        var (bottom, top) = Side(dy);
        for (var y = bottom; y <= top; y++)
        for (var x = left; x <= right; x++)
        {
            var index = TileGrid.IndexOf(x, y);
            if ((a?.Tiles[index] ?? 0) != (b?.Tiles[index] ?? 0)) return false;
        }
        return true;

        static (int First, int Last) Side(int step) => step switch
        {
            < 0 => (TileChunk.Size - 1, TileChunk.Size - 1),
            > 0 => (0, 0),
            _ => (0, TileChunk.Size - 1),
        };
    }

    private static TileCell Around(TileCell at, int index) => new(at.X + index % 3 - 1, at.Y + index / 3 - 1);
}

/// <summary>The chunks of one layer that views have asked for.</summary>
internal sealed class TileLayerMesh
{
    private readonly Dictionary<TileCell, TileChunkMesh> _chunks = [];
    private TileGrid _grid = TileGrid.Empty;
    private TileImages? _images;
    private Vector2 _cellSize;
    private int _seed;

    /// <summary>Keeps the chunks that still match and drops the others.</summary>
    public void Update(TileGrid grid, TileImages images, Vector2 cellSize, int seed)
    {
        if (!ReferenceEquals(images, _images) || cellSize != _cellSize || seed != _seed) _chunks.Clear();
        else if (!ReferenceEquals(grid, _grid))
            foreach (var (at, mesh) in _chunks)
                if (!mesh.Matches(grid, at)) _chunks.Remove(at);
        (_grid, _images, _cellSize, _seed) = (grid, images, cellSize, seed);
    }

    public IEnumerable<TileCell> Chunks => _grid.Chunks.Keys;

    public BoundingSphere Bounds(TileCell chunk)
    {
        var extent = new Vector2(TileChunk.Size) * _cellSize;
        return new(new((new Vector2(chunk.X, chunk.Y) + new Vector2(0.5f)) * extent, 0), extent.Length() / 2);
    }

    public TileChunkMesh Mesh(TileCell chunk)
    {
        if (!_chunks.TryGetValue(chunk, out var mesh)) _chunks.Add(chunk, mesh = new(_grid, chunk, _images!, _cellSize, _seed));
        return mesh;
    }
}

/// <summary>
/// The GPU copies of the chunks, which a renderer makes when a chunk is first drawn and frees once no view has drawn it for
/// a while: it changed, left the view for good or its map is gone.
/// </summary>
internal sealed class TileChunkBuffers<T>(Func<TileChunkMesh, T> create, Action<T> release)
{
    private const long IdleMilliseconds = 2000;

    private readonly Dictionary<TileChunkMesh, T> _buffers = [];
    private long _sweep;

    public int Count => _buffers.Count;

    public T Get(TileChunkMesh mesh)
    {
        mesh.LastUsed = Environment.TickCount64;
        if (!_buffers.TryGetValue(mesh, out var buffer)) _buffers.Add(mesh, buffer = create(mesh));
        return buffer;
    }

    /// <summary>Call it once a frame.</summary>
    public void Sweep()
    {
        var now = Environment.TickCount64;
        if (now < _sweep) return;
        _sweep = now + IdleMilliseconds / 2;
        foreach (var (mesh, buffer) in _buffers)
            if (now - mesh.LastUsed > IdleMilliseconds)
            {
                _buffers.Remove(mesh);
                release(buffer);
            }
    }

    public void Clear()
    {
        foreach (var buffer in _buffers.Values) release(buffer);
        _buffers.Clear();
    }

    /// <summary>The device is gone, and the buffers with it.</summary>
    public void Forget() => _buffers.Clear();
}
