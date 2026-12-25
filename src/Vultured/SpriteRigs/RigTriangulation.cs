using System.Numerics;

namespace Vultured;

/// <summary>
/// A Delaunay triangulation that keeps the edges of an outline: points go in one by one (Bowyer and Watson), and an edge that
/// is missing at the end is cut in half until its pieces are there. It works on a grid of 1/64 pixel with whole numbers, so
/// points on a line or a circle, which pixel outlines are full of, need no tolerance.
/// </summary>
internal sealed class RigTriangulation
{
    private const float Grid = 64;

    /// <param name="CenterX">With <paramref name="CenterY"/> and <paramref name="Reach"/> the circle through the corners, close enough to rule most points out.</param>
    private readonly record struct Triangle(int A, int B, int C, double CenterX, double CenterY, double Reach);

    private readonly List<(long X, long Y)> _points = [];
    private readonly Dictionary<(long, long), int> _known = [];
    private readonly List<Triangle> _triangles = [];

    private RigTriangulation(Vector2 min, Vector2 max)
    {
        var center = (min + max) / 2;
        var far = (max - min).Length() * 16 + 16;
        foreach (var corner in (ReadOnlySpan<Vector2>)[new(-far, -far), new(far, -far), new(0, far)]) _points.Add(Snap(center + corner));
        _triangles.Add(Around(0, 1, 2));
    }

    /// <param name="loops">Closed outlines, counterclockwise around what is solid and clockwise around holes.</param>
    /// <param name="inner">Points inside, for the mesh to bend at.</param>
    /// <param name="limit">The most vertices.</param>
    /// <exception cref="ArgumentException">There would be more vertices, or the outline covers nothing.</exception>
    public static (Vector2[] Vertices, int[] Triangles) Create(IReadOnlyList<Vector2[]> loops, IEnumerable<Vector2> inner, int limit)
    {
        var all = loops.SelectMany(loop => loop).ToArray();
        if (all.Length < 3) throw new ArgumentException("The outline is empty.");
        var mesh = new RigTriangulation(all.Aggregate(Vector2.Min), all.Aggregate(Vector2.Max));
        var edges = new Stack<(int From, int To)>();
        foreach (var loop in loops)
        {
            var corners = Array.ConvertAll(loop, mesh.Insert);
            for (var index = 0; index < corners.Length; index++)
                if (corners[index] != corners[(index + 1) % corners.Length]) edges.Push((corners[index], corners[(index + 1) % corners.Length]));
        }
        foreach (var point in inner) mesh.Insert(point);

        // Each cut changes the triangles around it, so the edges are asked for again until none is missing.
        var wanted = edges.ToHashSet();
        while (true)
        {
            var there = new HashSet<(int, int)>();
            foreach (var (a, b, c, _, _, _) in mesh._triangles) (_, _, _) = (there.Add(Key(a, b)), there.Add(Key(b, c)), there.Add(Key(c, a)));
            var missing = wanted.Where(edge => !there.Contains(Key(edge.From, edge.To))).ToArray();
            var cut = false;
            foreach (var (from, to) in missing)
            {
                var (a, b) = (mesh._points[from], mesh._points[to]);
                var middle = mesh.Insert(((a.X + b.X) / 2, (a.Y + b.Y) / 2));
                if (middle == from || middle == to) continue;
                wanted.Remove((from, to));
                wanted.Add((from, middle));
                wanted.Add((middle, to));
                cut = true;
            }
            if (mesh._points.Count - 3 > limit) throw new ArgumentException($"The mesh would have more than {limit} vertices. Use a larger spacing.");
            if (!cut) break;
        }

        var numbers = new Dictionary<int, int>();
        var vertices = new List<Vector2>();
        var triangles = new List<int>();
        foreach (var (a, b, c, _, _, _) in mesh._triangles)
        {
            if (a < 3 || b < 3 || c < 3) continue;
            if (!Inside(loops, (mesh.At(a) + mesh.At(b) + mesh.At(c)) / 3)) continue;
            foreach (var corner in (ReadOnlySpan<int>)[a, b, c])
            {
                if (!numbers.TryGetValue(corner, out var number))
                {
                    numbers[corner] = number = vertices.Count;
                    vertices.Add(mesh.At(corner));
                }
                triangles.Add(number);
            }
        }
        return triangles.Count > 0 ? ([.. vertices], [.. triangles]) : throw new ArgumentException("The outline covers nothing.");
    }

    public static bool Inside(IReadOnlyList<Vector2[]> loops, Vector2 point)
    {
        var inside = false;
        foreach (var loop in loops) inside ^= ShadowCaster2D.Contains(loop, point);
        return inside;
    }

    private static (int, int) Key(int a, int b) => a < b ? (a, b) : (b, a);
    private static (long X, long Y) Snap(Vector2 point) => ((long)MathF.Round(point.X * Grid), (long)MathF.Round(point.Y * Grid));
    private Vector2 At(int point) => new(_points[point].X / Grid, _points[point].Y / Grid);
    private int Insert(Vector2 point) => Insert(Snap(point));

    private int Insert((long X, long Y) point)
    {
        if (_known.TryGetValue(point, out var known)) return known;
        var added = _known[point] = _points.Count;
        _points.Add(point);
        // The triangles whose circle holds the point make way for a fan around it.
        var border = new HashSet<(int From, int To)>();
        _triangles.RemoveAll(triangle =>
        {
            if (!InCircle(triangle, point)) return false;
            foreach (var edge in (ReadOnlySpan<(int, int)>)[(triangle.A, triangle.B), (triangle.B, triangle.C), (triangle.C, triangle.A)])
                if (!border.Remove((edge.Item2, edge.Item1))) border.Add(edge);
            return true;
        });
        foreach (var (from, to) in border) _triangles.Add(Around(from, to, added));
        return added;
    }

    private Triangle Around(int a, int b, int c)
    {
        var (x, y) = ((double)_points[a].X, (double)_points[a].Y);
        var (bx, by, cx, cy) = (_points[b].X - x, _points[b].Y - y, _points[c].X - x, _points[c].Y - y);
        var area = 2 * (bx * cy - by * cx);
        var (b2, c2) = (bx * bx + by * by, cx * cx + cy * cy);
        var (ux, uy) = ((cy * b2 - by * c2) / area, (bx * c2 - cx * b2) / area);
        // A little wide: what is near the circle is decided with whole numbers.
        return new(a, b, c, x + ux, y + uy, (ux * ux + uy * uy) * 1.0001 + 1);
    }

    /// <summary>Whether a point is strictly inside the circle through the corners of a counterclockwise triangle.</summary>
    private bool InCircle(in Triangle triangle, (long X, long Y) point)
    {
        var (dx, dy) = (point.X - triangle.CenterX, point.Y - triangle.CenterY);
        if (dx * dx + dy * dy > triangle.Reach) return false;
        var (ax, ay) = (_points[triangle.A].X - point.X, _points[triangle.A].Y - point.Y);
        var (bx, by) = (_points[triangle.B].X - point.X, _points[triangle.B].Y - point.Y);
        var (cx, cy) = (_points[triangle.C].X - point.X, _points[triangle.C].Y - point.Y);
        var (a, b, c) = ((Int128)ax * ax + (Int128)ay * ay, (Int128)bx * bx + (Int128)by * by, (Int128)cx * cx + (Int128)cy * cy);
        return a * ((Int128)bx * cy - (Int128)by * cx) - b * ((Int128)ax * cy - (Int128)ay * cx) + c * ((Int128)ax * by - (Int128)ay * bx) > 0;
    }
}
