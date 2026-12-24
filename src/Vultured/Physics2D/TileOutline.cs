using System.Numerics;

namespace Vultured.Physics2D;

/// <summary>
/// Draws one line around the solid tiles, without the borders between the pieces they are joined from: things then slide
/// over a floor of many tiles as over one.
/// </summary>
internal static class TileOutline
{
    private readonly record struct Side(Vector2 A, Vector2 B, string? Surface);

    /// <summary>One edge in cells with the solid on its left, and the points before and after it where the line goes on.</summary>
    public readonly record struct Edge(Vector2 A, Vector2 B, Vector2? Before, Vector2? After, string? Surface = null);

    /// <param name="pieces">The pieces of a chunk. The neighbours are read too, so the line goes on over the borders of chunks.</param>
    public static List<Edge> Build(Func<TileCell, IReadOnlyList<TileCollider>> pieces, TileCell at)
    {
        var own = pieces(at);
        if (!own.Any(piece => !piece.OneWay)) return [];
        var sides = new List<Side>();
        Collect(own, sides);
        var count = sides.Count;
        for (var y = -1; y <= 1; y++)
        for (var x = -1; x <= 1; x++)
            if (x != 0 || y != 0) Collect(pieces(new(at.X + x, at.Y + y)), sides);

        // Two sides cancel where they lie on the same line and run against each other.
        var lines = new Dictionary<(long, long, long), List<int>>();
        for (var index = 0; index < sides.Count; index++)
        {
            var key = Line(sides[index]);
            if (!lines.TryGetValue(key, out var same)) lines.Add(key, same = []);
            same.Add(index);
        }
        var mine = new List<Side>();
        var starts = new Dictionary<(long, long), List<Side>>();
        var ends = new Dictionary<(long, long), List<Side>>();
        for (var index = 0; index < sides.Count; index++)
            foreach (var side in Uncovered(sides[index], lines[Line(sides[index])], sides))
            {
                if (index < count) mine.Add(side);
                Put(starts, side.A, side);
                Put(ends, side.B, side);
            }

        var edges = new List<Edge>();
        var used = new HashSet<Side>();
        foreach (var side in mine)
        {
            if (used.Contains(side)) continue;
            // Join what goes on in a straight line, within the chunk.
            var first = side;
            for (var steps = 0; steps < mine.Count && Straight(ends, first.A, side, before: true) is { } previous && previous != side; steps++) first = previous;
            var (from, to) = (first.A, first.B);
            used.Add(first);
            var last = first;
            while (Straight(starts, last.B, first, before: false) is { } next && used.Add(next)) (last, to) = (next, next.B);
            used.Add(side);
            edges.Add(new(from, to, Turn(ends, from, to - from, before: true)?.A, Turn(starts, to, to - from, before: false)?.B, side.Surface));
        }
        return edges;

        Side? Straight(Dictionary<(long, long), List<Side>> joined, Vector2 corner, Side along, bool before)
        {
            if (Turn(joined, corner, along.B - along.A, before) is not { } next || next.Surface != along.Surface || !mine.Contains(next)) return null;
            var (a, b) = (Vector2.Normalize(along.B - along.A), Vector2.Normalize(next.B - next.A));
            return MathF.Abs(Math2D.Cross(a, b)) < 1e-4f && Math2D.Dot(a, b) > 0 ? next : null;
        }
    }

    private static void Collect(IReadOnlyList<TileCollider> pieces, List<Side> sides)
    {
        foreach (var piece in pieces)
        {
            if (piece.OneWay) continue;
            var corners = piece.Outline(Vector2.One);
            var area = 0f;
            for (var index = 0; index < corners.Length; index++)
                area += Math2D.Cross(corners[index] - corners[0], corners[(index + 1) % corners.Length] - corners[0]);
            if (area < 0) Array.Reverse(corners);
            for (var index = 0; index < corners.Length; index++)
            {
                var (a, b) = (corners[index], corners[(index + 1) % corners.Length]);
                if (Vector2.DistanceSquared(a, b) > 1e-8f) sides.Add(new(a, b, piece.Surface));
            }
        }
    }

    private static long Round(float value) => (long)MathF.Round(value * 2048);
    private static (long, long) Point(Vector2 point) => (Round(point.X), Round(point.Y));

    /// <summary>The line a side lies on, whichever way it runs: its direction and its distance from the middle of the map.</summary>
    private static (long, long, long) Line(Side side)
    {
        var way = Vector2.Normalize(side.B - side.A);
        if (way.X < -1e-4f || MathF.Abs(way.X) <= 1e-4f && way.Y < 0) way = -way;
        // Far from the middle a rounded direction moves the line, so a slope only cancels against a side of its own cells.
        return (Round(way.X), Round(way.Y), MathF.Abs(way.X) < 1e-4f || MathF.Abs(way.Y) < 1e-4f ? Round(Math2D.Cross(way, side.A))
            : HashCode.Combine(Point(Vector2.Min(side.A, side.B)), Point(Vector2.Max(side.A, side.B))));
    }

    private static List<Side> Uncovered(Side side, List<int> line, List<Side> sides)
    {
        var edge = side.B - side.A;
        var length = edge.Length();
        var way = edge / length;
        List<(float From, float To)> open = [(0, length)];
        foreach (var index in line)
        {
            var other = sides[index];
            if (Math2D.Dot(other.B - other.A, way) >= 0) continue;
            var (from, to) = (Math2D.Dot(other.B - side.A, way), Math2D.Dot(other.A - side.A, way));
            for (var i = open.Count - 1; i >= 0; i--)
            {
                var (start, end) = open[i];
                if (to <= start + 1e-3f || from >= end - 1e-3f) continue;
                open.RemoveAt(i);
                if (end - to > 1e-3f) open.Insert(i, (to, end));
                if (from - start > 1e-3f) open.Insert(i, (start, from));
            }
        }
        return [.. open.Select(part => new Side(part.From == 0 ? side.A : side.A + way * part.From, part.To == length ? side.B : side.A + way * part.To, side.Surface))];
    }

    private static void Put(Dictionary<(long, long), List<Side>> joined, Vector2 corner, Side side)
    {
        if (!joined.TryGetValue(Point(corner), out var there)) joined.Add(Point(corner), there = []);
        if (!there.Contains(side)) there.Add(side);
    }

    /// <summary>The side that goes on at a corner. Where two solids touch in a point, it is the one that closes the gap between them.</summary>
    private static Side? Turn(Dictionary<(long, long), List<Side>> joined, Vector2 corner, Vector2 way, bool before)
    {
        if (!joined.TryGetValue(Point(corner), out var there)) return null;
        Side? best = null;
        var least = float.PositiveInfinity;
        foreach (var side in there)
        {
            var next = side.B - side.A;
            var turn = MathF.Atan2(Math2D.Cross(before ? next : way, before ? way : next), Math2D.Dot(way, next));
            // Straight back is the far side of something as thin as a line.
            if (turn >= least || MathF.Abs(turn) > 3.1f) continue;
            (least, best) = (turn, side);
        }
        return best;
    }
}

/// <summary>The colliders of a tilemap in the 2D physics: one static body with an outline to touch and pieces to find.</summary>
internal sealed class TilemapBody2D(Node node)
{
    private readonly record struct Build(Vector2 Scale, Vector2 CellSize, PhysicsMaterial2D Material, int Layer);

    private readonly TilemapShapes _shapes = new();
    private readonly Dictionary<TileCell, List<Collider2D>> _chunks = [];
    private PhysicsBody2D? _body;
    private Build _build;

    public Node Node => node;

    public void Sync(Scene scene, PhysicsWorld2D world)
    {
        if (node.Runtime.Tilemap is not { } map || !Placement2D.TryRead(node, out var place))
        {
            Destroy();
            return;
        }
        _shapes.Update(map.Bind(scene));
        var settings = map.Settings;
        var build = new Build(place.Scale, settings.CellSize, new(MathF.Max(0, settings.Friction), Math.Clamp(settings.Restitution, 0, 1)), settings.CollisionLayer);
        if (_body is null && !_shapes.Solid) return;
        if (_body is null || !Placement2D.Near(build.Scale, _build.Scale) || build with { Scale = _build.Scale } != _build)
        {
            Destroy();
            _build = build;
            _body = world.CreateBody(BodyMotion.Static, place.Pose.P, place.Pose.Q.Angle);
            (_body.Tag, _body.Layer) = (node, build.Layer);
            foreach (var chunk in _shapes.Chunks) Create(chunk);
            return;
        }
        if (_body.Pose != place.Pose) _body.SetPose(place.Pose);
        if (_shapes.Changed.Count == 0) return;
        // A tile at the border of a chunk changes the line around the next one.
        var changed = new HashSet<TileCell>();
        foreach (var chunk in _shapes.Changed)
            for (var y = -1; y <= 1; y++)
            for (var x = -1; x <= 1; x++)
                changed.Add(new(chunk.X + x, chunk.Y + y));
        foreach (var chunk in changed)
        {
            if (_chunks.Remove(chunk, out var old))
                foreach (var collider in old) collider.Destroy();
            Create(chunk);
        }
    }

    private void Create(TileCell chunk)
    {
        var pieces = _shapes.Pieces(chunk);
        if (pieces.Count == 0) return;
        var size = _build.CellSize * _build.Scale;
        var colliders = new List<Collider2D>();
        foreach (var piece in pieces)
        {
            Shape2D shape = piece.Polygon is null ? new Shape2D.Box(Vector2.Abs((piece.Max - piece.Min) * size)) : new Shape2D.Polygon(piece.Outline(size));
            // A shape scaled to nothing has no collider.
            if (shape.Problem is not null) continue;
            colliders.Add(_body!.Add(shape, piece.Polygon is null ? (piece.Min + piece.Max) / 2 * size : default, 0, _build.Material with { Surface = piece.Surface },
                isTrigger: false, piece.OneWay, piece.OneWay ? ColliderUse.Both : ColliderUse.Queries));
        }
        var mirrored = size.X * size.Y < 0;
        foreach (var group in TileOutline.Build(_shapes.Pieces, chunk).GroupBy(edge => edge.Surface))
        {
            var edges = new List<(Hull2D, ChainLink)>();
            foreach (var edge in group) Add(edge, edges);
            if (edges.Count > 0) colliders.Add(_body!.AddOutline(edges, _build.Material with { Surface = group.Key }));
        }
        _chunks.Add(chunk, colliders);

        void Add(TileOutline.Edge edge, List<(Hull2D, ChainLink)> edges)
        {
            var (a, b, before, after) = (edge.A * size, edge.B * size, edge.Before * size, edge.After * size);
            if (mirrored) (a, b, before, after) = (b, a, after, before);
            if (Vector2.DistanceSquared(a, b) > 1e-8f) edges.Add((new([a, b]), new(before, after, twoSided: false)));
        }
    }

    public void Destroy()
    {
        _chunks.Clear();
        _body?.Destroy();
        _body = null;
    }
}

/// <summary>Where a node is in the XY plane: its position, its turn about Z and its scale, negative when it is mirrored.</summary>
internal readonly record struct Placement2D(Pose2 Pose, Vector2 Scale)
{
    /// <summary>False while the node is seen from the side or scaled to nothing.</summary>
    /// <param name="like">The scale it had, which tells a mirrored node that turned from one that stands on its head.</param>
    public static bool TryRead(Node node, out Placement2D place, Vector2? like = null)
    {
        var world = node.WorldMatrix;
        var (x, y) = (new Vector2(world.M11, world.M12), new Vector2(world.M21, world.M22));
        var width = x.Length();
        place = default;
        if (!(width > 1e-4f) || !float.IsFinite(width) || !Math2D.IsFinite(new(world.M41, world.M42))) return false;
        var turn = new Rot2(x.X / width, x.Y / width);
        // A node turned over about its upright axis is a mirrored one, not one on its head.
        if (like is { } last ? last.X < 0 : turn.C < 0 && world.M33 < 0) (turn, width) = (new(-turn.C, -turn.S), -width);
        var height = turn.C * y.Y - turn.S * y.X;
        if (!(MathF.Abs(height) > 1e-4f) || !float.IsFinite(height)) return false;
        place = new(new(new(world.M41, world.M42), turn), new(width, height));
        return true;
    }

    public static bool Near(Vector2 a, Vector2 b) => Vector2.Abs(a - b) is var d && d.X <= 1e-3f * MathF.Abs(a.X) && d.Y <= 1e-3f * MathF.Abs(a.Y);
}
