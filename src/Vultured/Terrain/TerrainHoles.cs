using System.Numerics;

namespace Vultured;

/// <summary>One stroke that cuts a hole in the landscape or closes it again. Strokes apply in order.</summary>
/// <param name="Center">World X and Z.</param>
/// <param name="Radius">Radius of the circle, or half the side of the square.</param>
/// <param name="Fill">Gives the ground back instead of taking it away.</param>
/// <param name="Square">A square along the world axes instead of a circle.</param>
public sealed record LandscapeHole(Vector2 Center, float Radius, bool Fill = false, bool Square = false);

/// <summary>
/// The cells of a <see cref="Heightfield"/> that have no ground: a cave mouth, a tunnel, a cellar. A hole is made of whole
/// cells, so what is drawn, what casts a shadow and what a body stands on end at the same edge. The heights under a hole
/// stay and come back when it is filled.
/// </summary>
public sealed class TerrainHoles
{
    private bool[] _cut = [];

    internal TerrainHoles(int cellsPerSide, float cellSize, Vector2 origin)
    {
        CellsPerSide = cellsPerSide;
        CellSize = cellSize;
        Origin = origin;
    }

    /// <summary>Cells along each side: one less than the heightfield's samples.</summary>
    public int CellsPerSide { get; }
    public float CellSize { get; }
    /// <summary>World X and Z of the minimum corner.</summary>
    public Vector2 Origin { get; }

    /// <summary>Cells without ground.</summary>
    public int Count { get; private set; }

    /// <summary>Grows with every change.</summary>
    public int Version { get; private set; }

    /// <summary>Raised with the rectangle of cells a stroke changed.</summary>
    internal event Action<TexelRect>? Changed;

    /// <summary>Whether a cell has no ground. False outside the field.</summary>
    public bool this[int x, int z] =>
        Count > 0 && (uint)x < (uint)CellsPerSide && (uint)z < (uint)CellsPerSide && _cut[z * CellsPerSide + x];

    /// <summary>Whether the ground is missing at a world position. False outside the field.</summary>
    public bool Contains(float x, float z)
    {
        if (Count == 0) return false;
        var cell = (new Vector2(x, z) - Origin) / CellSize;
        // The far edge belongs to the last cell.
        if (cell.X < 0 || cell.Y < 0 || cell.X > CellsPerSide || cell.Y > CellsPerSide) return false;
        return this[Math.Min((int)cell.X, CellsPerSide - 1), Math.Min((int)cell.Y, CellsPerSide - 1)];
    }

    /// <summary>Takes the ground of every cell whose centre a circle or square covers, and at least of the cell under its centre.</summary>
    /// <returns>How many cells changed.</returns>
    public int Cut(Vector2 center, float radius, bool square = false) => Apply(new(center, radius, Fill: false, square));

    /// <summary>Gives the ground back. See <see cref="Cut"/>.</summary>
    public int Fill(Vector2 center, float radius, bool square = false) => Apply(new(center, radius, Fill: true, square));

    /// <summary>Fills every hole.</summary>
    public void Clear() => Replace([]);

    internal int Apply(LandscapeHole stroke)
    {
        if (!(stroke.Radius > 0) || !float.IsFinite(stroke.Radius) || !float.IsFinite(stroke.Center.X) || !float.IsFinite(stroke.Center.Y)) return 0;
        var local = (stroke.Center - Origin) / CellSize;
        var reach = stroke.Radius / CellSize;
        var (x0, x1) = (First(local.X - reach), Last(local.X + reach));
        var (z0, z1) = (First(local.Y - reach), Last(local.Y + reach));
        int left = CellsPerSide, top = CellsPerSide, right = -1, bottom = -1, changed = 0;
        for (var z = z0; z <= z1; z++)
        for (var x = x0; x <= x1; x++)
        {
            var offset = Vector2.Abs(new Vector2(x + 0.5f, z + 0.5f) - local);
            var under = offset is { X: <= 0.5f, Y: <= 0.5f };
            if (!under && (stroke.Square ? MathF.Max(offset.X, offset.Y) > reach : offset.LengthSquared() > reach * reach)) continue;
            if (this[x, z] != stroke.Fill) continue;
            if (_cut.Length == 0) _cut = new bool[CellsPerSide * CellsPerSide];
            _cut[z * CellsPerSide + x] = !stroke.Fill;
            Count += stroke.Fill ? -1 : 1;
            changed++;
            (left, right) = (Math.Min(left, x), Math.Max(right, x));
            (top, bottom) = (Math.Min(top, z), Math.Max(bottom, z));
        }
        if (changed > 0) Raise(new(left, top, right - left + 1, bottom - top + 1));
        return changed;

        int First(float edge) => (int)Math.Clamp(MathF.Floor(edge), 0, CellsPerSide);
        int Last(float edge) => (int)Math.Clamp(MathF.Floor(edge), -1, CellsPerSide - 1);
    }

    /// <summary>Starts over from a list of strokes, with one <see cref="Changed"/> for all of them.</summary>
    internal void Replace(IEnumerable<LandscapeHole> strokes)
    {
        var before = Count > 0;
        var changed = Changed;
        Changed = null;
        try
        {
            if (before) Array.Clear(_cut);
            Count = 0;
            foreach (var stroke in strokes) Apply(stroke);
        }
        finally { Changed = changed; }
        if (before || Count > 0) Raise(new(0, 0, CellsPerSide, CellsPerSide));
    }

    /// <summary>Whether any cell of a rectangle, clipped to the field, has no ground.</summary>
    internal bool AnyIn(TexelRect cells)
    {
        if (Count == 0) return false;
        var rect = cells.Clamp(CellsPerSide, CellsPerSide);
        for (var z = rect.Y; z < rect.Y + rect.Height; z++)
            if (_cut.AsSpan(z * CellsPerSide + rect.X, rect.Width).Contains(true)) return true;
        return false;
    }

    internal void CopyFrom(TerrainHoles other)
    {
        if (other.CellsPerSide != CellsPerSide) throw new ArgumentException("The holes belong to a field of another size.", nameof(other));
        if (other.Count == 0 && Count == 0) return;
        _cut = [.. other._cut];
        Count = other.Count;
        Raise(new(0, 0, CellsPerSide, CellsPerSide));
    }

    private void Raise(TexelRect cells)
    {
        Version++;
        Changed?.Invoke(cells);
    }
}
