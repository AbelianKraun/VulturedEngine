namespace Vultured;

/// <summary>A square of texels in one layer of the shadow atlas.</summary>
internal readonly record struct ShadowTile(int Layer, int X, int Y, int Size);

/// <summary>
/// Packs power-of-two squares into the layers of the shadow atlas by splitting a free square into quarters and joining
/// the quarters again when all four are free. It fills the first layers first, so the image grows only when it must.
/// </summary>
internal sealed class ShadowAtlas
{
    public const int LayerSize = 2048;
    public const int Layers = 4;
    public const int MinTile = 64;
    public const long Capacity = (long)LayerSize * LayerSize * Layers;

    private readonly SortedSet<(int Layer, int Y, int X)>[] _free;

    public ShadowAtlas()
    {
        _free = new SortedSet<(int, int, int)>[Level(MinTile) + 1];
        for (var level = 0; level < _free.Length; level++) _free[level] = [];
        Clear();
    }

    public void Clear()
    {
        foreach (var level in _free) level.Clear();
        for (var layer = 0; layer < Layers; layer++) _free[0].Add((layer, 0, 0));
    }

    /// <summary>Null when no free square of this size is left. Squares requested from largest to smallest in an empty atlas always fit up to <see cref="Capacity"/>.</summary>
    public ShadowTile? Allocate(int size)
    {
        var wanted = Level(size);
        // The smallest free square that holds the tile leaves the large ones whole.
        var level = wanted;
        while (level >= 0 && _free[level].Count == 0) level--;
        if (level < 0) return null;
        var (layer, y, x) = _free[level].Min;
        _free[level].Remove((layer, y, x));
        while (level < wanted)
        {
            var half = LayerSize >> ++level;
            _free[level].Add((layer, y, x + half));
            _free[level].Add((layer, y + half, x));
            _free[level].Add((layer, y + half, x + half));
        }
        return new ShadowTile(layer, x, y, size);
    }

    public void Free(ShadowTile tile)
    {
        var (layer, x, y, size) = tile;
        for (var level = Level(size); ; level--, size *= 2)
        {
            if (level > 0)
            {
                int parentX = x & ~(2 * size - 1), parentY = y & ~(2 * size - 1);
                (int, int, int)[] siblings = [.. new[] { (layer, parentY, parentX), (layer, parentY, parentX + size),
                    (layer, parentY + size, parentX), (layer, parentY + size, parentX + size) }.Where(s => s != (layer, y, x))];
                if (siblings.All(_free[level].Contains))
                {
                    foreach (var sibling in siblings) _free[level].Remove(sibling);
                    (x, y) = (parentX, parentY);
                    continue;
                }
            }
            _free[level].Add((layer, y, x));
            return;
        }
    }

    private static int Level(int size) => System.Numerics.BitOperations.Log2((uint)(LayerSize / size));
}
