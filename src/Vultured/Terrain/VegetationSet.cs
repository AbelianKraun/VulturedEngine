using System.Numerics;

namespace Vultured;

/// <summary>
/// The plants scattered over a terrain, bucketed into square cells so the renderer can cull whole
/// groups, and the GPU meshes of each kind.
/// </summary>
internal sealed class VegetationSet : IDisposable
{
    public const float CellSize = 32f;

    public sealed class Cell
    {
        public required BoundingSphere Bounds { get; init; }
        public required List<VegetationInstance>[] PerKind { get; set; }
        /// <summary>Every plant of the cell while some of them stand over a hole.</summary>
        public List<VegetationInstance>[]? Planted { get; set; }
    }

    public VegetationKind[] Kinds { get; }
    public Mesh[] NearMeshes { get; }
    public Mesh[] FarMeshes { get; }
    public Cell[] Cells { get; }
    public int CellsPerSide { get; }
    public int Count { get; private set; }

    public VegetationSet(GraphicsDevice gd, Heightfield field, SplatMap splat, IReadOnlyList<VegetationKind> kinds, int seed)
    {
        Kinds = [.. kinds];
        NearMeshes = [.. kinds.Select(k => Mesh.Create(gd, k.Mesh))];
        FarMeshes = [.. kinds.Select(k => Mesh.Create(gd, k.FarMesh))];

        var scattered = VegetationScatter.Scatter(field, splat, kinds, seed);
        CellsPerSide = (int)MathF.Ceiling(field.WorldSize / CellSize);
        var perCell = new List<VegetationInstance>[CellsPerSide * CellsPerSide][];
        foreach (var (k, list) in scattered.Select((list, k) => (k, list)))
        foreach (var instance in list)
        {
            var cx = Math.Clamp((int)((instance.PositionYaw.X - field.Origin.X) / CellSize), 0, CellsPerSide - 1);
            var cz = Math.Clamp((int)((instance.PositionYaw.Z - field.Origin.Y) / CellSize), 0, CellsPerSide - 1);
            var cell = perCell[cz * CellsPerSide + cx] ??= new List<VegetationInstance>[kinds.Count];
            (cell[k] ??= []).Add(instance);
            Count++;
        }

        var tallest = kinds.Count == 0 ? 0f : kinds.Max(k => k.MeshHeight * k.MaxScale);
        Cells = new Cell[perCell.Length];
        for (var i = 0; i < Cells.Length; i++)
        {
            var min = field.Origin + new Vector2(i % CellsPerSide, i / CellsPerSide) * CellSize;
            float low = float.MaxValue, high = float.MinValue;
            for (var a = 0; a <= 4; a++)
            for (var b = 0; b <= 4; b++)
            {
                var h = field.GetHeight(min.X + a * CellSize / 4, min.Y + b * CellSize / 4);
                low = MathF.Min(low, h);
                high = MathF.Max(high, h);
            }
            var lo = new Vector3(min.X, low - 2f, min.Y);
            var hi = new Vector3(min.X + CellSize, high + tallest + 2f, min.Y + CellSize);
            var center = (lo + hi) / 2;
            Cells[i] = new Cell
            {
                Bounds = new BoundingSphere(center, Vector3.Distance(center, hi)),
                PerKind = perCell[i] is { } lists
                    ? [.. lists.Select(l => l ?? [])]
                    : [.. kinds.Select(_ => new List<VegetationInstance>())],
            };
        }
    }

    /// <summary>Takes away the plants over holes and brings back those whose ground has returned.</summary>
    public void HideInHoles(TerrainHoles holes)
    {
        Count = 0;
        foreach (var cell in Cells)
        {
            var planted = cell.Planted ?? cell.PerKind;
            var hidden = holes.Count > 0 && planted.Any(kind => kind.Any(OverHole));
            cell.PerKind = hidden ? [.. planted.Select(kind => kind.Where(plant => !OverHole(plant)).ToList())] : planted;
            cell.Planted = hidden ? planted : null;
            foreach (var kind in cell.PerKind) Count += kind.Count;
        }

        bool OverHole(VegetationInstance plant) => holes.Contains(plant.PositionYaw.X, plant.PositionYaw.Z);
    }

    public void Dispose()
    {
        foreach (var mesh in NearMeshes) mesh.Dispose();
        foreach (var mesh in FarMeshes) mesh.Dispose();
    }
}
