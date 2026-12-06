using System.Numerics;

namespace Vultured;

public sealed record OcclusionObject(Guid Id, Matrix4x4 Transform, ulong GeometryHash, Aabb Bounds, bool Occluder);
public readonly record struct OcclusionEntry(int Target, int Blocker);
public sealed record OcclusionCell(int Index, OcclusionEntry[] Hidden);
public sealed record OcclusionBake(Vector3 Origin, float CellSize, int Width, int Height, int Depth,
    OcclusionObject[] Objects, OcclusionCell[] Cells)
{
    internal ReadOnlySpan<OcclusionEntry> HiddenFrom(Vector3 camera)
    {
        if (Width == 0) return [];
        var p = (camera - Origin) / CellSize;
        if (!(p.X >= 0 && p.Y >= 0 && p.Z >= 0 && p.X < Width && p.Y < Height && p.Z < Depth)) return [];
        var index = (int)p.X + Width * ((int)p.Y + Height * (int)p.Z);
        var low = 0;
        var high = Cells.Length - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            if (Cells[middle].Index == index) return Cells[middle].Hidden;
            if (Cells[middle].Index < index) low = middle + 1;
            else high = middle - 1;
        }
        return [];
    }

    public bool IsVisible(Guid id, Vector3 camera)
    {
        foreach (var entry in HiddenFrom(camera))
            if (Objects[entry.Target].Id == id) return false;
        return true;
    }
}

#if !VULTURED_BROWSER
public static class OcclusionBaker
{
    /// <summary>Builds a conservative PVS for perspective cameras using authored opaque box volumes.</summary>
    public static OcclusionBake Bake(IEnumerable<BakeMesh> meshes, OcclusionBakeSettings settings,
        CancellationToken token = default, IProgress<float>? progress = null, Vector3? cameraPosition = null)
    {
        var size = settings.CellSize;
        if (!float.IsFinite(size) || size < 0.1f) throw new ArgumentOutOfRangeException(nameof(settings));
        var objects = meshes.Where(mesh => mesh.Vertices.Length > 0).Select(mesh =>
        {
            var bounds = Aabb.Empty;
            foreach (var vertex in mesh.Vertices) bounds = bounds.Encapsulate(Vector3.Transform(vertex.Position, mesh.Transform));
            var inset = bounds.Extents;
            // An authored local box can only be used as a world AABB when its axes remain axis-aligned.
            var world = mesh.Transform;
            var aligned = Axis(world.M11, world.M12, world.M13) && Axis(world.M21, world.M22, world.M23)
                && Axis(world.M31, world.M32, world.M33);
            return new OcclusionObject(mesh.Id, world, mesh.GeometryHash, bounds,
                mesh.Occluder && aligned && inset.X > 0 && inset.Y > 0 && inset.Z > 0);
        }).ToArray();
        var blockers = Enumerable.Range(0, objects.Length).Where(i => objects[i].Occluder).ToArray();
        if (blockers.Length == 0) return new(Vector3.Zero, size, 0, 0, 0, objects, []);
        var all = objects.Select(o => o.Bounds).Aggregate((a, b) => a.Encapsulate(b));
        if (cameraPosition is { } camera) all = all.Encapsulate(camera);
        var margin = new Vector3(2 * size);
        var origin = all.Min - margin;
        var dimensions = (all.Max + margin - origin) / size;
        if (dimensions.X * dimensions.Y * dimensions.Z > 500_000)
            throw new InvalidOperationException("Occlusion grid exceeds 500,000 cells. Increase the cell size.");
        var width = (int)MathF.Ceiling(dimensions.X);
        var height = (int)MathF.Ceiling(dimensions.Y);
        var depth = (int)MathF.Ceiling(dimensions.Z);
        List<OcclusionCell> cells = [];
        for (var z = 0; z < depth; z++)
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            token.ThrowIfCancellationRequested();
            var index = x + width * (y + height * z);
            var min = origin + new Vector3(x, y, z) * size;
            var cell = new Aabb(min, min + new Vector3(size));
            List<OcclusionEntry>? hidden = null;
            for (var target = 0; target < objects.Length; target++)
            {
                foreach (var blocker in blockers)
                {
                    if (target == blocker || !FullyOccluded(cell, objects[target].Bounds, objects[blocker].Bounds)) continue;
                    (hidden ??= []).Add(new(target, blocker));
                    break;
                }
            }
            if (hidden is not null) cells.Add(new(index, [.. hidden]));
            if ((index & 255) == 0) progress?.Report((float)index / (width * height * depth));
        }
        progress?.Report(1);
        return new(origin, size, width, height, depth, objects, [.. cells]);

        static bool Axis(float x, float y, float z) => (x == 0 ? 0 : 1) + (y == 0 ? 0 : 1) + (z == 0 ? 0 : 1) == 1;
    }

    internal static bool FullyOccluded(Aabb camera, Aabb target, Aabb blocker)
    {
        const float epsilon = 1e-4f;
        for (var axis = 0; axis < 3; axis++)
        {
            var plane = blocker.Center[axis];
            var reverse = camera.Min[axis] > plane + epsilon && target.Max[axis] < plane - epsilon;
            if (!reverse && !(camera.Max[axis] < plane - epsilon && target.Min[axis] > plane + epsilon)) continue;
            var from = reverse ? target : camera;
            var to = reverse ? camera : target;
            // At the separating plane, the interpolation fraction is monotonic in both endpoints' axis positions.
            var minT = (plane - from.Max[axis]) / (to.Max[axis] - from.Max[axis]);
            var maxT = (plane - from.Min[axis]) / (to.Min[axis] - from.Min[axis]);
            var covered = true;
            for (var lateral = 0; lateral < 3; lateral++)
            {
                if (lateral == axis) continue;
                var low = MathF.Min(float.Lerp(from.Min[lateral], to.Min[lateral], minT),
                    float.Lerp(from.Min[lateral], to.Min[lateral], maxT));
                var high = MathF.Max(float.Lerp(from.Max[lateral], to.Max[lateral], minT),
                    float.Lerp(from.Max[lateral], to.Max[lateral], maxT));
                if (low >= blocker.Min[lateral] + epsilon && high <= blocker.Max[lateral] - epsilon) continue;
                covered = false;
                break;
            }
            if (covered) return true;
        }
        return false;
    }
}

#endif
