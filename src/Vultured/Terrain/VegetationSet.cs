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
        public required BoundingSphere Bounds { get; set; }
        public required List<VegetationInstance>[] PerKind { get; set; }
        /// <summary>Every plant of the cell while some of them stand over a hole, where an edit layer clears them or on ground that has become too steep.</summary>
        public List<VegetationInstance>[]? Planted { get; set; }
    }

    public VegetationKind[] Kinds { get; }
    public Mesh[] NearMeshes { get; }
    public Mesh[] FarMeshes { get; }
    public Cell[] Cells { get; }
    public int CellsPerSide { get; }
    public int Count { get; private set; }

    // How much steeper than a plant may be placed the ground can become before the plant goes.
    private const float SlopeMargin = 10;
    private readonly float _tallest;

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

        _tallest = kinds.Count == 0 ? 0f : kinds.Max(k => k.MeshHeight * k.MaxScale);
        Cells = new Cell[perCell.Length];
        for (var i = 0; i < Cells.Length; i++)
        {
            Cells[i] = new Cell
            {
                Bounds = Measure(field, i),
                PerKind = perCell[i] is { } lists
                    ? [.. lists.Select(l => l ?? [])]
                    : [.. kinds.Select(_ => new List<VegetationInstance>())],
            };
        }
    }

    private BoundingSphere Measure(Heightfield field, int index)
    {
        var min = field.Origin + new Vector2(index % CellsPerSide, index / CellsPerSide) * CellSize;
        float low = float.MaxValue, high = float.MinValue;
        for (var a = 0; a <= 4; a++)
        for (var b = 0; b <= 4; b++)
        {
            var h = field.GetHeight(min.X + a * CellSize / 4, min.Y + b * CellSize / 4);
            low = MathF.Min(low, h);
            high = MathF.Max(high, h);
        }
        var lo = new Vector3(min.X, low - 2f, min.Y);
        var hi = new Vector3(min.X + CellSize, high + _tallest + 2f, min.Y + CellSize);
        var center = (lo + hi) / 2;
        return new BoundingSphere(center, Vector3.Distance(center, hi));
    }

    /// <summary>Takes away the plants over holes and brings back those whose ground has returned.</summary>
    public void HideInHoles(Heightfield field)
    {
        foreach (var cell in Cells) Hide(cell, field);
    }

    /// <summary>Puts the plants on changed ground at its new height, and takes away those that would stand on a cliff.</summary>
    public void Follow(Heightfield field, TexelRect samples)
    {
        // The slope at a plant looks two samples away.
        var min = new Vector2(samples.X - 2, samples.Y - 2) * field.CellSize;
        var max = new Vector2(samples.X + samples.Width + 1, samples.Y + samples.Height + 1) * field.CellSize;
        int x0 = Math.Max((int)(min.X / CellSize), 0), x1 = Math.Min((int)(max.X / CellSize), CellsPerSide - 1);
        int z0 = Math.Max((int)(min.Y / CellSize), 0), z1 = Math.Min((int)(max.Y / CellSize), CellsPerSide - 1);
        for (var z = z0; z <= z1; z++)
        for (var x = x0; x <= x1; x++)
        {
            var cell = Cells[z * CellsPerSide + x];
            foreach (var kind in cell.Planted ?? cell.PerKind)
            foreach (ref var plant in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(kind))
                plant.PositionYaw.Y = field.GetHeight(plant.PositionYaw.X, plant.PositionYaw.Z) - 0.05f;
            Hide(cell, field);
            var bounds = Measure(field, z * CellsPerSide + x);
            // Peaks between the probes of Measure still have to be inside.
            foreach (var kind in cell.PerKind)
            foreach (var plant in kind)
                bounds = bounds with { Radius = MathF.Max(bounds.Radius, Vector3.Distance(bounds.Center, plant.PositionYaw.AsVector3()) + _tallest) };
            cell.Bounds = bounds;
        }
    }

    private void Hide(Cell cell, Heightfield field)
    {
        foreach (var kind in cell.PerKind) Count -= kind.Count;
        var planted = cell.Planted ?? cell.PerKind;
        var hidden = false;
        for (var k = 0; k < planted.Length && !hidden; k++) hidden = planted[k].Exists(plant => Gone(plant, Kinds[k]));
        cell.PerKind = hidden ? [.. planted.Select((kind, k) => kind.Where(plant => !Gone(plant, Kinds[k])).ToList())] : planted;
        cell.Planted = hidden ? planted : null;
        foreach (var kind in cell.PerKind) Count += kind.Count;

        bool Gone(VegetationInstance plant, VegetationKind kind)
        {
            var (x, z) = (plant.PositionYaw.X, plant.PositionYaw.Z);
            return field.IsBare(x, z)
                || (field.Sculpt is not null || field.Edits.Length > 0) && field.GetNormal(x, z).Y < MathF.Cos((kind.MaxSlopeDegrees + SlopeMargin) * MathF.PI / 180);
        }
    }

    public void Dispose()
    {
        foreach (var mesh in NearMeshes) mesh.Dispose();
        foreach (var mesh in FarMeshes) mesh.Dispose();
    }
}
