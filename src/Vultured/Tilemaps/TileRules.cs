namespace Vultured;

/// <summary>How a rule tile picks its image from the cells around it.</summary>
public enum TileRuleKind
{
    /// <summary>47 images for the eight neighbours, where a diagonal counts only between two connected sides: borders, inner and outer corners.</summary>
    Blob47,
    /// <summary>16 images for the four sides: 1 up, 2 right, 4 down, 8 left. For paths, fences and pipes.</summary>
    Edge16,
    /// <summary>16 images for the four corners: 1 upper right, 2 lower right, 4 lower left, 8 upper left. A corner is on when its three neighbours connect.</summary>
    Corner16,
}

/// <summary>The slots of the rule kinds, in the order <see cref="TileRule.Regions"/> lists them.</summary>
public static class TileRules
{
    // Clockwise from the top, one bit each.
    internal const int N = 1, NE = 2, E = 4, SE = 8, S = 16, SW = 32, W = 64, NW = 128;

    /// <summary>The neighbours, in the order of their bits.</summary>
    internal static readonly TileCell[] Neighbours = [new(0, 1), new(1, 1), new(1, 0), new(1, -1), new(0, -1), new(-1, -1), new(-1, 0), new(-1, 1)];

    private static readonly int[] _blobMasks = [.. Enumerable.Range(0, 256).Where(mask => Blob(mask) == mask)];
    private static readonly byte[] _blobSlots = [.. Enumerable.Range(0, 256).Select(mask => (byte)Array.IndexOf(_blobMasks, Blob(mask)))];

    /// <summary>How many images a rule of this kind has: 47 or 16.</summary>
    public static int SlotCount(TileRuleKind kind) => kind == TileRuleKind.Blob47 ? _blobMasks.Length : 16;

    /// <summary>
    /// The connections slot <paramref name="slot"/> is for. For Blob47 the bits go clockwise: 1 up, 2 upper right, 4 right,
    /// 8 lower right, 16 down, 32 lower left, 64 left, 128 upper left. For the 16-image kinds the slot is the mask itself.
    /// </summary>
    public static int SlotMask(TileRuleKind kind, int slot) => kind == TileRuleKind.Blob47 ? _blobMasks[slot] : slot;

    /// <summary>The slot for a set of connected neighbours, given as the eight Blob47 bits.</summary>
    public static int Slot(TileRuleKind kind, int neighbours)
    {
        return kind switch
        {
            TileRuleKind.Edge16 => On(N, 1) | On(E, 2) | On(S, 4) | On(W, 8),
            TileRuleKind.Corner16 => On(N | NE | E, 1) | On(S | SE | E, 2) | On(S | SW | W, 4) | On(N | NW | W, 8),
            _ => _blobSlots[neighbours & 255],
        };

        int On(int bits, int slot) => (neighbours & bits) == bits ? slot : 0;
    }

    /// <summary>Drops the diagonals that are not between two connected sides.</summary>
    private static int Blob(int mask)
    {
        if ((mask & (N | E)) != (N | E)) mask &= ~NE;
        if ((mask & (S | E)) != (S | E)) mask &= ~SE;
        if ((mask & (S | W)) != (S | W)) mask &= ~SW;
        if ((mask & (N | W)) != (N | W)) mask &= ~NW;
        return mask;
    }
}
