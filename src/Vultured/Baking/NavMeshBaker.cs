using System.Numerics;

namespace Vultured;

/// <summary>Rasterizes geometry to a layered heightfield, then builds a contour-aligned quad mesh.</summary>
public static class NavMeshBaker
{
    private static readonly (int X, int Z)[] Directions = [(0, -1), (1, 0), (0, 1), (-1, 0)];
    private readonly record struct Span(float Min, float Max, bool Walkable, BakeTriangle Floor);

    private sealed class Surface(int x, int z, float height, float ceiling, BakeTriangle floor)
    {
        public int X { get; } = x;
        public int Z { get; } = z;
        public float Height { get; } = height;
        public float Ceiling { get; } = ceiling;
        public BakeTriangle Floor { get; } = floor;
        public Surface?[] Neighbors { get; } = new Surface?[4];
        public int Distance { get; set; } = int.MaxValue;
        public int Index { get; set; } = -1;
        public int Region { get; set; } = -1;
    }

    public static NavMesh Bake(IEnumerable<BakeTriangle> geometry, NavigationBakeSettings settings,
        CancellationToken token = default, IProgress<float>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!float.IsFinite(settings.CellSize) || settings.CellSize < 0.02f ||
            !float.IsFinite(settings.AgentHeight) || settings.AgentHeight <= 0 ||
            !float.IsFinite(settings.AgentRadius) || settings.AgentRadius < 0 ||
            !float.IsFinite(settings.MaxStep) || settings.MaxStep < 0 ||
            !float.IsFinite(settings.MaxSlope) || settings.MaxSlope is < 0 or >= 90)
            throw new ArgumentOutOfRangeException(nameof(settings));

        var triangles = geometry.Where(t => t.Normal != Vector3.Zero).ToArray();
        if (triangles.Length == 0) return new([]);
        var bounds = triangles.Select(t => t.Bounds).Aggregate((a, b) => a.Encapsulate(b));
        var origin = new Vector2(bounds.Min.X, bounds.Min.Z);
        var size = settings.CellSize;
        var columnsX = Math.Max(1, Math.Ceiling(((double)bounds.Max.X - origin.X) / size));
        var columnsZ = Math.Max(1, Math.Ceiling(((double)bounds.Max.Z - origin.Y) / size));
        if (!(columnsX * columnsZ <= 2_000_000))
            throw new InvalidOperationException("Navigation grid exceeds two million columns. Increase the cell size.");

        var width = (int)columnsX;
        var depth = (int)columnsZ;
        var raster = new List<Span>?[width * depth];
        var slope = MathF.Cos(settings.MaxSlope * MathF.PI / 180);
        for (var index = 0; index < triangles.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var triangle = triangles[index];
            var box = triangle.Bounds;
            var walkable = triangle.Normal.Y >= slope;
            var x0 = Cell(box.Min.X - origin.X - 1e-5f, width);
            var x1 = Cell(box.Max.X - origin.X, width);
            var z0 = Cell(box.Min.Z - origin.Y - 1e-5f, depth);
            var z1 = Cell(box.Max.Z - origin.Y, depth);
            for (var z = z0; z <= z1; z++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = x0; x <= x1; x++)
                {
                    var corner = origin + new Vector2(x, z) * size;
                    if (Rasterize(triangle, corner, size, out var low, out var high, out var area))
                    {
                        if (walkable && area <= 1e-10f) continue;
                        (raster[x + z * width] ??= []).Add(new(low, high, walkable, triangle));
                    }
                }
            }
            if ((index & 15) == 0) progress?.Report(0.6f * index / triangles.Length);
        }

        var columns = new List<Surface>?[raster.Length];
        List<Surface> surfaces = [];
        for (var i = 0; i < raster.Length; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            if (raster[i] is not { } spans) continue;
            spans.Sort((a, b) => a.Min.CompareTo(b.Min));
            var count = MergeSpans(spans);
            for (var j = 0; j < count; j++)
            {
                var span = spans[j];
                var ceiling = j + 1 == count ? float.PositiveInfinity : spans[j + 1].Min;
                if (!span.Walkable || ceiling - span.Max < settings.AgentHeight) continue;
                var surface = new Surface(i % width, i / width, span.Max, ceiling, span.Floor);
                (columns[i] ??= []).Add(surface);
                surfaces.Add(surface);
            }
        }
        progress?.Report(0.7f);

        foreach (var surface in surfaces)
        {
            token.ThrowIfCancellationRequested();
            for (var side = 0; side < Directions.Length; side++)
            {
                var (dx, dz) = Directions[side];
                var x = surface.X + dx;
                var z = surface.Z + dz;
                if ((uint)x >= width || (uint)z >= depth || columns[x + z * width] is not { } adjacent) continue;
                var bestStep = float.PositiveInfinity;
                foreach (var other in adjacent)
                {
                    var step = MathF.Abs(other.Height - surface.Height);
                    var clearance = MathF.Min(surface.Ceiling, other.Ceiling) - MathF.Max(surface.Height, other.Height);
                    if (step > settings.MaxStep + 1e-4f || step >= bestStep || clearance < settings.AgentHeight) continue;
                    surface.Neighbors[side] = other;
                    bestStep = step;
                }
            }
        }
        foreach (var surface in surfaces)
            for (var side = 0; side < Directions.Length; side++)
                if (surface.Neighbors[side]?.Neighbors[(side + 2) % 4] != surface) surface.Neighbors[side] = null;

        var radius = Math.Ceiling(settings.AgentRadius / size - 1e-6f);
        Erode(surfaces, radius, token);
        var retained = surfaces.Where(s => radius == 0 || s.Distance >= radius).ToArray();
        for (var i = 0; i < retained.Length; i++) retained[i].Index = i;
        var regions = AssignRegions(retained, token);
        progress?.Report(0.9f);
        var polygons = new NavPolygon[retained.Length];
        foreach (var surface in retained)
        {
            token.ThrowIfCancellationRequested();
            var corner = origin + new Vector2(surface.X, surface.Z) * size;
            var floor = surface.Floor;
            var normal = floor.Normal;
            Vector3 Vertex(float x, float z)
            {
                var p = corner + new Vector2(x, z) * size;
                var y = floor.A.Y - (normal.X * (p.X - floor.A.X) + normal.Z * (p.Y - floor.A.Z)) / normal.Y;
                return new(p.X, y, p.Y);
            }
            polygons[surface.Index] = new([Vertex(0, 0), Vertex(1, 0), Vertex(1, 1), Vertex(0, 1)],
                surface.Neighbors.Select(n => n?.Index ?? -1).ToArray(), surface.Region);
        }
        var contours = ExtractContours(polygons, token);
        progress?.Report(1);
        return new(polygons, regions, contours, origin, size);

        int Cell(float offset, int count) => Math.Clamp((int)MathF.Floor(offset / size), 0, count - 1);
    }

    private static Vector3[][] ExtractContours(NavPolygon[] polygons, CancellationToken token)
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

    private static int MergeSpans(List<Span> spans)
    {
        var count = 0;
        for (var i = 0; i < spans.Count; i++)
        {
            var current = spans[i];
            if (count == 0 || current.Min > spans[count - 1].Max + 1e-4f)
            {
                spans[count++] = current;
                continue;
            }
            var prev = spans[count - 1];
            var top = current.Max > prev.Max + 1e-4f || (current.Max >= prev.Max - 1e-4f && current.Walkable && !prev.Walkable)
                ? current : prev;
            spans[count - 1] = top with { Min = prev.Min, Max = MathF.Max(prev.Max, current.Max) };
        }
        return count;
    }

    private static void Erode(List<Surface> surfaces, double radius, CancellationToken token)
    {
        if (radius == 0) return;
        Queue<Surface> border = new();
        foreach (var surface in surfaces)
        {
            for (var i = 0; i < 4; i++)
            {
                var side = surface.Neighbors[i];
                var next = surface.Neighbors[(i + 1) % 4];
                if (side?.Neighbors[(i + 1) % 4] is { } diagonal && diagonal == next?.Neighbors[i]) continue;
                surface.Distance = 0;
                border.Enqueue(surface);
                break;
            }
        }
        while (border.TryDequeue(out var surface))
        {
            token.ThrowIfCancellationRequested();
            var distance = surface.Distance + 1;
            if (distance >= radius) continue;
            for (var side = 0; side < 4; side++)
            {
                var neighbor = surface.Neighbors[side];
                Spread(neighbor);
                Spread(neighbor?.Neighbors[(side + 1) % 4]);
            }
            void Spread(Surface? other)
            {
                if (other is null || other.Distance <= distance) return;
                other.Distance = distance;
                border.Enqueue(other);
            }
        }
    }

    private static int AssignRegions(Surface[] surfaces, CancellationToken token)
    {
        Queue<Surface> pending = new();
        var region = 0;
        foreach (var surface in surfaces)
        {
            if (surface.Region >= 0) continue;
            surface.Region = region;
            pending.Enqueue(surface);
            while (pending.TryDequeue(out var current))
            {
                token.ThrowIfCancellationRequested();
                foreach (var other in current.Neighbors)
                {
                    if (other is null || other.Index < 0 || other.Region >= 0) continue;
                    other.Region = region;
                    pending.Enqueue(other);
                }
            }
            region++;
        }
        return region;
    }

    private static bool Rasterize(BakeTriangle triangle, Vector2 corner, float size,
        out float low, out float high, out float area)
    {
        Span<Vector3> first = stackalloc Vector3[8];
        Span<Vector3> second = stackalloc Vector3[8];
        first[0] = triangle.A;
        first[1] = triangle.B;
        first[2] = triangle.C;
        var count = Clip(first[..3], second, 0, corner.X, true);
        count = Clip(second[..count], first, 0, corner.X + size, false);
        count = Clip(first[..count], second, 2, corner.Y, true);
        count = Clip(second[..count], first, 2, corner.Y + size, false);
        low = float.MaxValue;
        high = float.MinValue;
        area = 0;
        for (var i = 0; i < count; i++)
        {
            low = MathF.Min(low, first[i].Y);
            high = MathF.Max(high, first[i].Y);
            area += NavMesh.Area(first[0], first[i], first[(i + 1) % count]);
        }
        area = MathF.Abs(area);
        return count > 0;
    }

    private static int Clip(ReadOnlySpan<Vector3> source, Span<Vector3> destination, int axis, float plane, bool greater)
    {
        if (source.IsEmpty) return 0;
        var count = 0;
        var last = source[^1];
        var lastDistance = (last[axis] - plane) * (greater ? 1 : -1);
        foreach (var vertex in source)
        {
            var distance = (vertex[axis] - plane) * (greater ? 1 : -1);
            if ((distance > 0 && lastDistance < 0) || (distance < 0 && lastDistance > 0))
                destination[count++] = Vector3.Lerp(last, vertex, lastDistance / (lastDistance - distance));
            if (distance >= 0) destination[count++] = vertex;
            last = vertex;
            lastDistance = distance;
        }
        return count;
    }
}

