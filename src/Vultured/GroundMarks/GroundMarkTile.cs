namespace Vultured;

/// <summary>A square of ground with marks: depth, age and kind of ground for each sample.</summary>
internal sealed class GroundMarkTile(int x, int z)
{
    /// <summary>Samples along a side, and the sizes of the mip chain down to one sample.</summary>
    public const int Size = 64, Samples = Size * Size, Levels = 7, ChainSamples = (4 * Samples - 1) / 3;

    public int X { get; } = x;
    public int Z { get; } = z;
    /// <summary>Metres pressed in; negative on a rim.</summary>
    public float[] Depth { get; } = new float[Samples];
    /// <summary>When the sample was last pressed, on the clock of the marks.</summary>
    public float[] Time { get; } = new float[Samples];
    /// <summary>Position of the ground in the list of kinds.</summary>
    public byte[] Kind { get; } = new byte[Samples];
    /// <summary>Height of the ground of the last mark, for the weather there.</summary>
    public float Height { get; set; }
    /// <summary>Until when the marks have filled in.</summary>
    public double Filled { get; set; }
    /// <summary>A number no other state of any tile has.</summary>
    public int Revision { get; set; }
}

/// <summary>What a mark is in.</summary>
/// <param name="Weather">The snow of the weather, which takes its marks along when it melts. A surface can be as soft as snow and stay.</param>
internal readonly record struct GroundKind(SurfaceMarks Marks, bool Weather);

/// <summary>
/// The marks around the camera as the shaders read them: a square of tiles that repeats over the world, so that a tile keeps
/// its place while the camera moves and only those that come into range or change are written again. Red is the height in
/// metres the marks add to the ground, green how much they darken it.
/// </summary>
internal sealed class GroundMarkMap
{
    /// <summary>Tiles written in one frame at most, nearest the camera first.</summary>
    internal const int MaxWrites = 96;
    internal const int TileBytes = GroundMarkTile.ChainSamples * 4;

    private readonly (int X, int Z, int Revision, bool Filled)[] _slots;
    private readonly List<(int Slot, int X, int Z, float Distance)> _pending = [];

    public GroundMarkMap(int tiles)
    {
        Tiles = tiles;
        _slots = new (int, int, int, bool)[tiles * tiles];
        Reset();
    }

    /// <summary>Tiles along a side.</summary>
    public int Tiles { get; }
    /// <summary>Samples along a side.</summary>
    public int Size => Tiles * GroundMarkTile.Size;
    public IReadOnlyList<(int Slot, int X, int Z, float Distance)> Pending => _pending;

    /// <summary>Has every mark written again, into a texture that is smooth ground everywhere.</summary>
    public void Reset() => Array.Fill(_slots, (0, 0, -1, false));

    /// <summary>Finds what the texture has to take over for a camera at a position in tiles.</summary>
    public void Follow(float x, float z, Func<int, int, GroundMarkTile?> find)
    {
        _pending.Clear();
        int firstX = (int)MathF.Floor(x - Tiles / 2f + 0.5f), firstZ = (int)MathF.Floor(z - Tiles / 2f + 0.5f);
        for (var tileZ = firstZ; tileZ < firstZ + Tiles; tileZ++)
        for (var tileX = firstX; tileX < firstX + Tiles; tileX++)
        {
            var slot = Wrap(tileX) + Wrap(tileZ) * Tiles;
            var held = _slots[slot];
            var tile = find(tileX, tileZ);
            // Bare ground looks the same wherever it is.
            if (tile is null ? !held.Filled : held.Filled && held.X == tileX && held.Z == tileZ && held.Revision == tile.Revision) continue;
            float dx = tileX + 0.5f - x, dz = tileZ + 0.5f - z;
            _pending.Add((slot, tileX, tileZ, dx * dx + dz * dz));
        }
        if (_pending.Count <= MaxWrites) return;
        _pending.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        _pending.RemoveRange(MaxWrites, _pending.Count - MaxWrites);
    }

    /// <summary>Fills <paramref name="chain"/> with the mip chain of a pending tile, largest level first, and takes it as written.</summary>
    public void Write(int index, GroundMarkTile? tile, IReadOnlyList<GroundKind> kinds, Span<Half> chain)
    {
        var (slot, x, z, _) = _pending[index];
        _slots[slot] = (x, z, tile?.Revision ?? 0, tile is not null);
        if (tile is null)
        {
            chain.Clear();
            return;
        }
        Span<float> scale = stackalloc float[256];
        for (var kind = 0; kind < kinds.Count; kind++) scale[kind] = kinds[kind].Marks.Darkening / MathF.Max(kinds[kind].Marks.Depth, 1e-4f);
        var values = _values;
        for (var i = 0; i < GroundMarkTile.Samples; i++)
        {
            var depth = tile.Depth[i];
            values[2 * i] = -depth;
            // Never 0 on a mark: the shaders look for marks where this is.
            values[2 * i + 1] = depth == 0 ? 0 : MathF.Max(0.002f, MathF.Min(depth * scale[tile.Kind[i]], 1));
        }
        var from = 0;
        for (var size = GroundMarkTile.Size; size > 1; size /= 2)
        {
            var to = from + size * size;
            for (var row = 0; row < size / 2; row++)
            for (var column = 0; column < size / 2; column++)
            for (var channel = 0; channel < 2; channel++)
            {
                var at = 2 * (from + 2 * row * size + 2 * column) + channel;
                values[2 * (to + row * size / 2 + column) + channel] = 0.25f * (values[at] + values[at + 2] + values[at + 2 * size] + values[at + 2 * size + 2]);
            }
            from = to;
        }
        for (var i = 0; i < values.Length; i++) chain[i] = (Half)values[i];
    }

    private readonly float[] _values = new float[GroundMarkTile.ChainSamples * 2];

    private int Wrap(int tile) => (tile % Tiles + Tiles) % Tiles;
}
