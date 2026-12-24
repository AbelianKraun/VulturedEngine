using System.Numerics;

namespace Vultured;

public sealed partial class NavMesh
{
    private Vector3[][]? _contours;
    /// <summary>For each region the one it was joined to; empty until a change of the ground joins two.</summary>
    private int[] _joined = [];

    /// <summary>Grows when part of the mesh is baked again.</summary>
    public int Version { get; private set; }

    /// <summary>A polygon to put in: on each side its neighbour among the new ones, or the middle of the one it meets among those that stay.</summary>
    internal readonly record struct Patch(Vector3[] Vertices, int[] Neighbors, Vector3?[] Meets);

    internal static Vector3 Center(Vector3[] quad) => (quad[0] + quad[2]) * 0.5f;

    private int Region(int polygon) => Root(Polygons[polygon].Region);

    private int Root(int region)
    {
        while ((uint)region < (uint)_joined.Length && _joined[region] != region) region = _joined[region];
        return region;
    }

    /// <summary>
    /// Replaces the polygons in a rectangle of cells, both ends included. The time goes with the rectangle: the others keep
    /// their places, except as many from the end of the list as the mesh loses. Regions that get a link are joined; one that
    /// falls apart keeps its number, and a path across the gap is searched for and not found.
    /// </summary>
    internal void Replace(int x0, int z0, int x1, int z1, Patch[] patches)
    {
        List<int> free = [];
        for (var z = z0; z <= z1; z++)
        for (var x = x0; x <= x1; x++)
            if (_columns.Remove((x, z), out var column)) free.AddRange(column);
        var gone = free.ToHashSet();
        foreach (var index in free)
            for (var side = 0; side < 4; side++)
                if (Polygons[index].Neighbors[side] is var other && other >= 0 && !gone.Contains(other)) Polygons[other].Neighbors[(side + 2) % 4] = -1;

        var kept = Polygons.Length;
        var slots = new int[patches.Length];
        for (var i = 0; i < patches.Length; i++) slots[i] = i < free.Count ? free[i] : kept + i - free.Count;
        // A large mesh has a million of them: copy the list at most once, and not at all when as many come as go.
        var polygons = Polygons;
        if (patches.Length > free.Count) Array.Resize(ref polygons, kept + patches.Length - free.Count);

        var regions = new int[patches.Length];
        Array.Fill(regions, -1);
        var joined = Enumerable.Range(0, RegionCount).Select(Root).ToList();
        for (var i = 0; i < patches.Length; i++)
        {
            var neighbors = new int[4];
            for (var side = 0; side < 4; side++)
            {
                neighbors[side] = patches[i].Neighbors[side] is var fresh && fresh >= 0 ? slots[fresh] : -1;
                if (patches[i].Meets[side] is not { } middle || Meet(middle) is not (>= 0 and var other)) continue;
                neighbors[side] = other;
                polygons[other].Neighbors[(side + 2) % 4] = slots[i];
            }
            polygons[slots[i]] = new(patches[i].Vertices, neighbors, -1);
            var key = Column(Center(patches[i].Vertices));
            if (!_columns.TryGetValue(key, out var column)) _columns.Add(key, column = []);
            column.Add(slots[i]);
        }

        Dictionary<int, int> patchAt = [];
        for (var i = 0; i < slots.Length; i++) patchAt[slots[i]] = i;
        Queue<int> pending = new();
        for (var start = 0; start < patches.Length; start++)
        {
            if (regions[start] >= 0) continue;
            var region = -1;
            List<int> island = [];
            regions[start] = int.MaxValue;
            pending.Enqueue(start);
            while (pending.TryDequeue(out var current))
            {
                island.Add(current);
                foreach (var other in polygons[slots[current]].Neighbors)
                {
                    if (other < 0) continue;
                    if (patchAt.TryGetValue(other, out var next))
                    {
                        if (regions[next] >= 0) continue;
                        regions[next] = int.MaxValue;
                        pending.Enqueue(next);
                        continue;
                    }
                    var met = Find(polygons[other].Region);
                    if (region < 0) region = met;
                    else if (region != met) joined[Math.Max(region, met)] = region = Math.Min(region, met);
                }
            }
            if (region < 0)
            {
                region = joined.Count;
                joined.Add(region);
            }
            foreach (var i in island) polygons[slots[i]] = polygons[slots[i]] with { Region = regions[i] = region };
        }

        // Fill the places nobody took with polygons from the end.
        var empty = free.Skip(patches.Length).ToHashSet();
        var count = polygons.Length;
        foreach (var slot in empty.Order())
        {
            while (count > 0 && empty.Contains(count - 1)) count--;
            var last = count - 1;
            if (slot >= last) break;
            var moved = polygons[last];
            polygons[slot] = moved;
            for (var side = 0; side < 4; side++)
                if (moved.Neighbors[side] >= 0) polygons[moved.Neighbors[side]].Neighbors[(side + 2) % 4] = slot;
            var column = _columns[Column(moved.Center)];
            column[column.IndexOf(last)] = slot;
            count = last;
        }
        if (count < polygons.Length) Array.Resize(ref polygons, count);

        Polygons = polygons;
        RegionCount = joined.Count;
        _joined = [.. joined];
        _contours = null;
        Version++;

        int Find(int region)
        {
            while (joined[region] != region) region = joined[region];
            return region;
        }

        int Meet(Vector3 middle)
        {
            if (!_columns.TryGetValue(Column(middle), out var column)) return -1;
            var nearest = column.MinBy(index => MathF.Abs(polygons[index].Center.Y - middle.Y));
            return MathF.Abs(polygons[nearest].Center.Y - middle.Y) < 0.05f ? nearest : -1;
        }
    }

    internal static Vector3[][] ExtractContours(NavPolygon[] polygons, CancellationToken token)
    {
        var seen = new bool[polygons.Length * 4];
        List<Vector3[]> contours = [];
        for (var polygon = 0; polygon < polygons.Length; polygon++)
        for (var edge = 0; edge < 4; edge++)
        {
            if (polygons[polygon].Neighbors[edge] >= 0 || seen[4 * polygon + edge]) continue;
            List<Vector3> loop = [];
            var current = polygon;
            var side = edge;
            do
            {
                token.ThrowIfCancellationRequested();
                seen[4 * current + side] = true;
                loop.Add(polygons[current].Vertices[side]);
                side = (side + 1) % 4;
                while (polygons[current].Neighbors[side] is var next && next >= 0)
                {
                    current = next;
                    side = (side + 3) % 4;
                }
            } while (!seen[4 * current + side]);
            contours.Add([.. loop]);
        }
        return [.. contours];
    }
}
