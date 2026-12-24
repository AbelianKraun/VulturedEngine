using System.Numerics;

namespace Vultured;

/// <summary>Rays and spheres against the solid tiles of a map, for the browser, which has no physics engine.</summary>
internal sealed class TilemapQueries(Tilemap map)
{
    /// <summary>A convex piece in the map's space.</summary>
    private readonly record struct Prism(Vector2 Min, Vector2 Max, Vector2[] Outline, bool OneWay, string? Surface);

    private readonly TilemapShapes _shapes = new();
    private readonly Dictionary<TileCell, Prism[]> _prisms = [];
    private Vector2 _cellSize;

    /// <summary>Brings the pieces up to date. False when nothing is solid.</summary>
    public bool Update(Scene scene)
    {
        _shapes.Update(map.Bind(scene));
        var cellSize = map.Settings.CellSize;
        if (cellSize != _cellSize)
        {
            _cellSize = cellSize;
            _prisms.Clear();
            foreach (var chunk in _shapes.Chunks) Take(chunk);
        }
        else foreach (var chunk in _shapes.Changed) Take(chunk);
        return _prisms.Count > 0;

        void Take(TileCell chunk)
        {
            var pieces = _shapes.Pieces(chunk);
            if (pieces.Count == 0) _prisms.Remove(chunk);
            else _prisms[chunk] = [.. pieces.Select(piece => new Prism(piece.Min * cellSize, piece.Max * cellSize, piece.Outline(cellSize), piece.OneWay, piece.Surface))];
        }
    }

    private float HalfDepth => map.Settings.CollisionDepth / 2;

    /// <summary>The first piece a ray in the map's space enters; the distance is in lengths of its direction.</summary>
    /// <param name="feet">The ray looks for the ground under a character, which a one-way platform only gives from above.</param>
    public bool Raycast(Ray ray, float limit, bool feet, out float distance, out Vector3 normal, out string? surface)
    {
        (distance, normal, surface) = (limit, default, null);
        var found = false;
        var end = ray.GetPoint(limit);
        var (from, to) = float.IsFinite(end.X + end.Y) ? (Min(ray.Origin, end), Max(ray.Origin, end)) : (new Vector2(float.NegativeInfinity), new(float.PositiveInfinity));
        foreach (var prism in Near(from, to))
        {
            if (!Enter(ray, prism, out var at, out var face) || at > distance || feet && prism.OneWay && at <= 0) continue;
            (distance, normal, surface, found) = (at, face, prism.Surface, true);
        }
        return found;

        static Vector2 Min(Vector3 a, Vector3 b) => Vector2.Min(new(a.X, a.Y), new(b.X, b.Y));
        static Vector2 Max(Vector3 a, Vector3 b) => Vector2.Max(new(a.X, a.Y), new(b.X, b.Y));
    }

    /// <summary>The point of the solid tiles nearest to <paramref name="point"/> within <paramref name="reach"/>, in the map's space.</summary>
    public Vector3? Closest(Vector3 point, Vector2 reach, bool oneWay)
    {
        var flat = new Vector2(point.X, point.Y);
        Vector3? best = null;
        foreach (var prism in Near(flat - reach, flat + reach))
        {
            if (prism.OneWay && !oneWay) continue;
            var candidate = new Vector3(ClosestIn(prism.Outline, flat), Math.Clamp(point.Z, -HalfDepth, HalfDepth));
            if (best is not { } known || Vector3.DistanceSquared(candidate, point) < Vector3.DistanceSquared(known, point)) best = candidate;
        }
        return best;
    }

    /// <summary>The pieces whose box meets a rectangle.</summary>
    private IEnumerable<Prism> Near(Vector2 min, Vector2 max)
    {
        var extent = _cellSize * TileChunk.Size;
        var (first, last) = (min / extent, max / extent);
        var count = (MathF.Floor(last.X) - MathF.Floor(first.X) + 1) * (MathF.Floor(last.Y) - MathF.Floor(first.Y) + 1);
        if (count <= _prisms.Count)
        {
            for (var y = (int)MathF.Floor(first.Y); y <= (int)MathF.Floor(last.Y); y++)
            for (var x = (int)MathF.Floor(first.X); x <= (int)MathF.Floor(last.X); x++)
                if (_prisms.TryGetValue(new(x, y), out var prisms))
                    foreach (var prism in prisms)
                        if (Meets(prism)) yield return prism;
        }
        else
            foreach (var prisms in _prisms.Values)
            foreach (var prism in prisms)
                if (Meets(prism)) yield return prism;

        bool Meets(in Prism prism) => prism.Min.X <= max.X && prism.Max.X >= min.X && prism.Min.Y <= max.Y && prism.Max.Y >= min.Y;
    }

    /// <summary>Clips the ray by every side of the prism. Starting inside gives distance zero and no normal.</summary>
    private bool Enter(Ray ray, in Prism prism, out float distance, out Vector3 normal)
    {
        (distance, normal) = (0, default);
        var leave = float.PositiveInfinity;
        if (!Clip(Vector3.UnitZ, HalfDepth, ref distance, ref normal) || !Clip(-Vector3.UnitZ, HalfDepth, ref distance, ref normal)) return false;
        var outline = prism.Outline;
        var turn = Winding(outline);
        for (var index = 0; index < outline.Length; index++)
        {
            var (a, b) = (outline[index], outline[(index + 1) % outline.Length]);
            var side = new Vector2(b.Y - a.Y, a.X - b.X) * turn;
            if (side.LengthSquared() < 1e-12f) continue;
            side = Vector2.Normalize(side);
            if (!Clip(new(side, 0), Vector2.Dot(side, a), ref distance, ref normal)) return false;
        }
        return true;

        bool Clip(Vector3 face, float offset, ref float enter, ref Vector3 hit)
        {
            var (speed, height) = (Vector3.Dot(face, ray.Direction), Vector3.Dot(face, ray.Origin) - offset);
            if (MathF.Abs(speed) < 1e-9f) return height <= 0;
            var at = -height / speed;
            if (speed > 0) leave = MathF.Min(leave, at);
            else if (at > enter) (enter, hit) = (at, face);
            return enter <= leave;
        }
    }

    private static float Winding(Vector2[] outline)
    {
        var area = 0f;
        for (var index = 0; index < outline.Length; index++)
        {
            var (a, b) = (outline[index], outline[(index + 1) % outline.Length]);
            area += a.X * b.Y - b.X * a.Y;
        }
        return area < 0 ? -1 : 1;
    }

    private static Vector2 ClosestIn(Vector2[] outline, Vector2 point)
    {
        var (turn, inside) = (Winding(outline), true);
        var (best, distance) = (point, float.PositiveInfinity);
        for (var index = 0; index < outline.Length; index++)
        {
            var (a, b) = (outline[index], outline[(index + 1) % outline.Length]);
            var (edge, to) = (b - a, point - a);
            if ((edge.X * to.Y - edge.Y * to.X) * turn < 0) inside = false;
            var candidate = a + edge * Math.Clamp(Vector2.Dot(to, edge) / MathF.Max(edge.LengthSquared(), 1e-12f), 0, 1);
            if (Vector2.DistanceSquared(candidate, point) is var squared && squared < distance) (best, distance) = (candidate, squared);
        }
        return inside ? point : best;
    }
}
