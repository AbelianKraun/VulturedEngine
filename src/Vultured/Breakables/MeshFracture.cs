using System.Numerics;
using Vultured.Physics;

namespace Vultured;

/// <summary>
/// Cuts a mesh into the Voronoi cells of random points inside it. Each cell starts as the whole mesh and is clipped by the
/// planes halfway to the other points, the nearest first, until the rest are too far to matter. After every cut the hole
/// is closed with triangles, so the next cut finds a closed mesh again, also in a hollow or branching one.
/// </summary>
internal sealed class MeshFracture
{
    /// <param name="Cell">The cell beyond the cut that made it, or -1 for the mesh's own surface.</param>
    private readonly record struct Triangle(int A, int B, int C, Vertex VA, Vertex VB, Vertex VC, int Cell);

    private sealed class Solid(List<Point3> points, List<Triangle> triangles)
    {
        public List<Point3> Points { get; } = points;
        public List<Triangle> Triangles { get; } = triangles;
    }

    /// <summary>A face inside of a piece, with the cell beyond it.</summary>
    private readonly record struct Face(Point3 A, Point3 B, Point3 C)
    {
        public Point3 Center => (A + B + C) * (1 / 3.0);
        public double Area => Point3.Cross(B - A, C - A).Length / 2;
    }

    private const int HullCorners = 32;
    // Hulls that touch would push each other apart as soon as the pieces are free.
    private const float HullShrink = 0.985f;

    private readonly FractureSettings _settings;
    private readonly Solid _whole;
    private readonly Point3 _min, _max;
    private readonly double _size;
    private bool _open;

    public MeshFracture(MeshData mesh, FractureSettings settings)
    {
        _settings = settings;
        var points = new List<Point3>();
        var known = new Dictionary<(long X, long Y, long Z), int>();
        // The two sides of a seam, as of a sphere that goes once around, can be a rounding error apart.
        var near = Math.Max(1e-9, 2e-6 * mesh.Vertices.Select(static vertex => vertex.Position.Length()).DefaultIfEmpty().Max());
        var triangles = new List<Triangle>();
        var edges = new Dictionary<(int, int), int>();
        for (var index = 0; index + 2 < mesh.Indices.Count; index += 3)
        {
            var (a, b, c) = (mesh.Vertices[(int)mesh.Indices[index]], mesh.Vertices[(int)mesh.Indices[index + 1]], mesh.Vertices[(int)mesh.Indices[index + 2]]);
            var (i, j, k) = (Weld(a.Position), Weld(b.Position), Weld(c.Position));
            if (i == j || j == k || k == i) continue;
            triangles.Add(new(i, j, k, a, b, c, -1));
            Count(i, j);
            Count(j, k);
            Count(k, i);
        }
        _whole = new(points, triangles);
        _open = edges.Any(edge => edge.Value != edges.GetValueOrDefault((edge.Key.Item2, edge.Key.Item1)));
        if (points.Count > 0) (_min, _max) = (points[0], points[0]);
        foreach (var point in points)
        {
            _min = new(Math.Min(_min.X, point.X), Math.Min(_min.Y, point.Y), Math.Min(_min.Z, point.Z));
            _max = new(Math.Max(_max.X, point.X), Math.Max(_max.Y, point.Y), Math.Max(_max.Z, point.Z));
        }
        _size = (_max - _min).Length;

        int Weld(Vector3 position)
        {
            var point = new Point3(position);
            var (x, y, z) = ((long)Math.Floor(point.X / near), (long)Math.Floor(point.Y / near), (long)Math.Floor(point.Z / near));
            if (known.TryGetValue((x, y, z), out var at)) return at;
            for (var step = 0; step < 27; step++)
                if (known.TryGetValue((x + step % 3 - 1, y + step / 3 % 3 - 1, z + step / 9 - 1), out at) && (points[at] - point).Length < near) return at;
            points.Add(point);
            return known[(x, y, z)] = points.Count - 1;
        }

        void Count(int from, int to) => edges[(from, to)] = edges.GetValueOrDefault((from, to)) + 1;
    }

    public FractureData Run(string? source)
    {
        if (!(Math.Abs(Volume(_whole)) > 1e-9 * _size * _size * _size))
            throw new ArgumentException("The mesh encloses no volume, so there is nothing to break: give it a thickness and close it.");
        var sites = Sites();
        var pieces = new List<(Solid Solid, double Volume)>();
        var cellOf = new List<int>();
        for (var cell = 0; cell < sites.Length; cell++)
            foreach (var part in Parts(Cell(sites, cell)))
            {
                pieces.Add(part);
                cellOf.Add(cell);
            }
        if (pieces.Count == 0) throw new ArgumentException("The mesh could not be cut into pieces.");
        var faces = pieces.Select(piece => Faces(piece.Solid)).ToArray();
        var centers = pieces.Select(piece => Center(piece.Solid)).ToArray();
        var bonds = Bonds(cellOf, faces);
        JoinShells(bonds, pieces, centers);
        var chunks = Chunks(bonds, pieces, centers);
        return new(_settings, source, !_open,
            [.. pieces.Select((piece, index) => new FracturePiece(Mesh(piece.Solid, inside: false), Mesh(piece.Solid, inside: true),
                Hull(piece.Solid, centers[index]), centers[index].ToVector(), (float)piece.Volume, chunks[index]))],
            [.. bonds]);
    }

    /// <summary>Random points inside the mesh; where that is hard to hit, random points of its box fill up the rest.</summary>
    private Point3[] Sites()
    {
        var random = new Random(_settings.Seed);
        var sites = new List<Point3>();
        for (var attempt = 0; attempt < 200 * _settings.Pieces && sites.Count < _settings.Pieces; attempt++)
            if (Random() is var point && Inside(point)) sites.Add(point);
        while (sites.Count < _settings.Pieces) sites.Add(Random());
        return [.. sites];

        Point3 Random() => _min + new Point3(random.NextDouble() * (_max.X - _min.X), random.NextDouble() * (_max.Y - _min.Y), random.NextDouble() * (_max.Z - _min.Z));
    }

    private bool Inside(Point3 point)
    {
        // A slanted direction, which rarely runs along an edge.
        var direction = new Point3(0.4871, 0.6713, 0.5587);
        var crossings = 0;
        foreach (var triangle in _whole.Triangles)
        {
            var a = _whole.Points[triangle.A];
            var (ab, ac) = (_whole.Points[triangle.B] - a, _whole.Points[triangle.C] - a);
            var p = Point3.Cross(direction, ac);
            var determinant = Point3.Dot(ab, p);
            if (Math.Abs(determinant) < 1e-18) continue;
            var from = point - a;
            var u = Point3.Dot(from, p) / determinant;
            if (u is < 0 or > 1) continue;
            var q = Point3.Cross(from, ab);
            var v = Point3.Dot(direction, q) / determinant;
            if (v < 0 || u + v > 1) continue;
            if (Point3.Dot(ac, q) / determinant > 0) crossings += determinant > 0 ? 1 : -1;
        }
        // Counting with signs keeps a point inside where two closed parts overlap.
        return crossings != 0;
    }

    private Solid Cell(Point3[] sites, int cell)
    {
        var site = sites[cell];
        var others = Enumerable.Range(0, sites.Length).Where(other => other != cell)
            .Select(other => (Index: other, Distance: (sites[other] - site).Length)).OrderBy(static other => other.Distance).ToArray();
        var solid = _whole;
        var reach = Reach();
        foreach (var (other, distance) in others)
        {
            if (distance / 2 > reach) break;
            if (distance < 1e-9 * _size) continue;
            var normal = (sites[other] - site) * (1 / distance);
            if (Cut(solid, normal, Point3.Dot(normal, (sites[other] + site) * 0.5), other) is not { } cut) continue;
            solid = cut;
            if (solid.Triangles.Count == 0) break;
            reach = Reach();
        }
        return solid;

        double Reach() => solid.Points.Count == 0 ? 0 : solid.Points.Max(point => (point - site).Length);
    }

    /// <summary>What lies on the near side of a plane, closed; null when all of it does.</summary>
    private Solid? Cut(Solid solid, Point3 normal, double offset, int beyond)
    {
        var heights = new double[solid.Points.Count];
        var any = false;
        for (var index = 0; index < heights.Length; index++) any |= (heights[index] = Point3.Dot(normal, solid.Points[index]) - offset) > 0;
        if (!any) return null;

        var points = new List<Point3>();
        var moved = new int[heights.Length];
        Array.Fill(moved, -1);
        var crossings = new Dictionary<(int, int), int>();
        var triangles = new List<Triangle>();
        // The rim of the hole, each edge as the triangle that closes it sees it.
        var rim = new Dictionary<int, List<int>>();
        foreach (var triangle in solid.Triangles)
        {
            var (a, b, c) = (heights[triangle.A] <= 0, heights[triangle.B] <= 0, heights[triangle.C] <= 0);
            var kept = (a ? 1 : 0) + (b ? 1 : 0) + (c ? 1 : 0);
            if (kept == 0) continue;
            if (kept == 3)
            {
                triangles.Add(triangle with { A = Keep(triangle.A), B = Keep(triangle.B), C = Keep(triangle.C) });
                continue;
            }
            // Turned so that the corner alone on its side comes first.
            var turned = kept == 1
                ? a ? triangle : b ? Turn(triangle) : Turn(Turn(triangle))
                : !a ? triangle : !b ? Turn(triangle) : Turn(Turn(triangle));
            var (first, second) = (Cross(turned.A, turned.B), Cross(turned.A, turned.C));
            var (firstVertex, secondVertex) = (Blend(turned.VA, turned.VB, Share(turned.A, turned.B), points[first]), Blend(turned.VA, turned.VC, Share(turned.A, turned.C), points[second]));
            if (kept == 1)
            {
                triangles.Add(new(Keep(turned.A), first, second, turned.VA, firstVertex, secondVertex, turned.Cell));
                Rim(second, first);
            }
            else
            {
                var (keptB, keptC) = (Keep(turned.B), Keep(turned.C));
                triangles.Add(new(first, keptB, keptC, firstVertex, turned.VB, turned.VC, turned.Cell));
                triangles.Add(new(first, keptC, second, firstVertex, turned.VC, secondVertex, turned.Cell));
                Rim(first, second);
            }
        }
        if (rim.Count > 0) Close(points, triangles, rim, normal, beyond);
        return new(points, triangles);

        int Keep(int point)
        {
            if (moved[point] >= 0) return moved[point];
            points.Add(solid.Points[point]);
            return moved[point] = points.Count - 1;
        }

        double Share(int from, int to) => heights[from] / (heights[from] - heights[to]);

        int Cross(int from, int to)
        {
            // Always from the near side, so that both triangles of an edge get the same point.
            var (near, far) = heights[from] <= 0 ? (from, to) : (to, from);
            if (crossings.TryGetValue((near, far), out var at)) return at;
            points.Add(solid.Points[near] + (solid.Points[far] - solid.Points[near]) * Share(near, far));
            return crossings[(near, far)] = points.Count - 1;
        }

        void Rim(int from, int to)
        {
            if (from == to) return;
            if (!rim.TryGetValue(from, out var next)) rim.Add(from, next = []);
            next.Add(to);
        }
    }

    private static Triangle Turn(in Triangle t) => new(t.B, t.C, t.A, t.VB, t.VC, t.VA, t.Cell);

    private static Vertex Blend(in Vertex a, in Vertex b, double share, Point3 position)
    {
        var t = (float)share;
        var normal = Vector3.Lerp(a.Normal, b.Normal, t);
        var tangent = Vector4.Lerp(a.Tangent, b.Tangent, t);
        return new(position.ToVector(), normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : a.Normal, Vector2.Lerp(a.TexCoord, b.TexCoord, t), tangent with { W = a.Tangent.W })
        {
            Color = Vector4.Lerp(a.Color, b.Color, t),
        };
    }

    // ---- Closing a cut -----------------------------------------------------------------------------------------

    private void Close(List<Point3> points, List<Triangle> triangles, Dictionary<int, List<int>> rim, Point3 normal, int beyond)
    {
        var up = Math.Abs(normal.Y) < 0.9 ? new Point3(0, 1, 0) : new Point3(0, 0, -1);
        var right = Point3.Cross(up, normal);
        right *= 1 / right.Length;
        up = Point3.Cross(normal, right);
        var outer = new List<(List<int> Loop, double Area)>();
        var holes = new List<List<int>>();
        foreach (var loop in Loops(rim))
        {
            if (loop.Count < 3) continue;
            var area = Area(loop);
            // An outline without an area is closed as well: the next cut needs its edges in pairs.
            if (area >= 0) outer.Add((loop, area));
            else holes.Add(loop);
        }
        outer.Sort(static (a, b) => a.Area.CompareTo(b.Area));
        var polygons = outer.Select(item => (Points: item.Loop, Holes: new List<List<int>>())).ToList();
        foreach (var hole in holes)
        {
            var at = outer.FindIndex(item => Contains(item.Loop, Flat(hole[0])));
            if (at >= 0) polygons[at].Holes.Add(hole);
            else polygons.Add((hole, []));
        }
        var (tangent, facing) = (new Vector4(right.ToVector(), 1), normal.ToVector());
        foreach (var (outline, inner) in polygons)
        {
            var ring = Join(outline, inner);
            foreach (var (a, b, c) in Ears(ring)) triangles.Add(new(a, b, c, Corner(a), Corner(b), Corner(c), beyond));
        }

        Vector2 Uv(int point) => new Vector2((float)Point3.Dot(points[point], right), -(float)Point3.Dot(points[point], up)) * _settings.InteriorTiling;
        Vertex Corner(int point) => new(points[point].ToVector(), facing, Uv(point), tangent);
        (double X, double Y) Flat(int point) => (Point3.Dot(points[point], right), Point3.Dot(points[point], up));

        double Area(List<int> loop)
        {
            var area = 0.0;
            var origin = Flat(loop[0]);
            for (var index = 0; index < loop.Count; index++)
            {
                var (a, b) = (Flat(loop[index]), Flat(loop[(index + 1) % loop.Count]));
                area += (a.X - origin.X) * (b.Y - origin.Y) - (b.X - origin.X) * (a.Y - origin.Y);
            }
            return area / 2;
        }

        bool Contains(List<int> loop, (double X, double Y) at)
        {
            var inside = false;
            for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
            {
                var (a, b) = (Flat(loop[i]), Flat(loop[j]));
                if (a.Y > at.Y != b.Y > at.Y && at.X < (b.X - a.X) * (at.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
            }
            return inside;
        }

        // Every hole is tied to the outline by a pair of edges that lie on each other, the one furthest right first.
        List<int> Join(List<int> outline, List<List<int>> inner)
        {
            var ring = outline.ToList();
            foreach (var hole in inner.OrderByDescending(hole => hole.Max(point => Flat(point).X)))
            {
                var start = 0;
                for (var index = 1; index < hole.Count; index++)
                    if (Flat(hole[index]).X > Flat(hole[start]).X) start = index;
                var from = Flat(hole[start]);
                var best = -1;
                var nearest = double.PositiveInfinity;
                for (var index = 0; index < ring.Count; index++)
                {
                    var to = Flat(ring[index]);
                    var distance = (to.X - from.X) * (to.X - from.X) + (to.Y - from.Y) * (to.Y - from.Y);
                    if (distance < nearest && Free(ring, from, to) && Free(hole, from, to)) (best, nearest) = (index, distance);
                }
                if (best < 0) best = 0;
                ring.InsertRange(best + 1, [.. hole[start..], .. hole[..start], hole[start], ring[best]]);
            }
            return ring;
        }

        bool Free(List<int> loop, (double X, double Y) from, (double X, double Y) to)
        {
            for (var index = 0; index < loop.Count; index++)
            {
                var (a, b) = (Flat(loop[index]), Flat(loop[(index + 1) % loop.Count]));
                if (a == from || a == to || b == from || b == to) continue;
                if (Side(from, to, a) > 0 != Side(from, to, b) > 0 && Side(a, b, from) > 0 != Side(a, b, to) > 0) return false;
            }
            return true;
        }

        List<(int, int, int)> Ears(List<int> ring)
        {
            var ears = new List<(int, int, int)>(ring.Count);
            var left = ring.ToList();
            var flat = left.Select(Flat).ToList();
            var at = 0;
            var failed = 0;
            while (left.Count > 3)
            {
                var count = left.Count;
                at %= count;
                var (before, after) = ((at + count - 1) % count, (at + 1) % count);
                if (failed < count && !IsEar(before, at, after))
                {
                    at++;
                    failed++;
                    continue;
                }
                // Rounding can leave a ring without a proper ear: its flattest corner goes, and the mesh stays closed.
                if (failed >= count)
                {
                    var flattest = double.PositiveInfinity;
                    for (var index = 0; index < count; index++)
                        if (Math.Abs(Side(flat[(index + count - 1) % count], flat[index], flat[(index + 1) % count])) is var size && size < flattest) (at, flattest) = (index, size);
                    (before, after) = ((at + count - 1) % count, (at + 1) % count);
                }
                ears.Add((left[before], left[at], left[after]));
                left.RemoveAt(at);
                flat.RemoveAt(at);
                failed = 0;
            }
            ears.Add((left[0], left[1], left[2]));
            return ears;

            bool IsEar(int before, int middle, int after)
            {
                var (a, b, c) = (flat[before], flat[middle], flat[after]);
                if (Side(a, b, c) <= 0) return false;
                for (var index = 0; index < flat.Count; index++)
                {
                    if (index == before || index == middle || index == after) continue;
                    var p = flat[index];
                    if (p == a || p == b || p == c) continue;
                    if (Side(a, b, p) >= 0 && Side(b, c, p) >= 0 && Side(c, a, p) >= 0) return false;
                }
                return true;
            }
        }
    }

    private static double Side((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);

    private IEnumerable<List<int>> Loops(Dictionary<int, List<int>> rim)
    {
        // An open mesh leaves strings of edges: they start where no edge ends.
        var ends = rim.Values.SelectMany(static next => next).GroupBy(static point => point).ToDictionary(static group => group.Key, static group => group.Count());
        foreach (var start in rim.Keys.Where(point => rim[point].Count > ends.GetValueOrDefault(point)).ToArray()) yield return Follow(start);
        foreach (var start in rim.Keys.ToArray())
            while (rim[start].Count > 0) yield return Follow(start);

        List<int> Follow(int start)
        {
            var loop = new List<int>();
            for (var at = start; rim.TryGetValue(at, out var next) && next.Count > 0;)
            {
                loop.Add(at);
                var to = next[^1];
                next.RemoveAt(next.Count - 1);
                if (to == start) return loop;
                if (!rim.TryGetValue(to, out var onwards) || onwards.Count == 0) loop.Add(to);
                at = to;
            }
            _open = true;
            return loop;
        }
    }

    // ---- Pieces ------------------------------------------------------------------------------------------------

    /// <summary>The separate parts of a cell. A cavity, which turns its faces inwards, belongs to the largest part.</summary>
    private IEnumerable<(Solid Solid, double Volume)> Parts(Solid cell)
    {
        if (cell.Triangles.Count == 0) return [];
        var parent = Enumerable.Range(0, cell.Points.Count).ToArray();
        foreach (var triangle in cell.Triangles)
        {
            parent[Root(triangle.A)] = Root(triangle.B);
            parent[Root(triangle.B)] = Root(triangle.C);
        }
        var parts = cell.Triangles.GroupBy(triangle => Root(triangle.A))
            .Select(group => new Solid(cell.Points, [.. group])).Select(solid => (Solid: solid, Volume: Volume(solid))).ToList();
        var least = 1e-9 * _size * _size * _size;
        var solids = parts.Where(part => part.Volume > least).OrderByDescending(static part => part.Volume).ToList();
        if (solids.Count == 0) return [];
        foreach (var (hollow, volume) in parts.Where(part => part.Volume < -least))
        {
            solids[0].Solid.Triangles.AddRange(hollow.Triangles);
            solids[0] = (solids[0].Solid, solids[0].Volume + volume);
        }
        return solids;

        int Root(int point)
        {
            while (parent[point] != point) point = parent[point] = parent[parent[point]];
            return point;
        }
    }

    private static double Volume(Solid solid)
    {
        if (solid.Triangles.Count == 0) return 0;
        var origin = solid.Points[solid.Triangles[0].A];
        var volume = 0.0;
        foreach (var t in solid.Triangles)
            volume += Point3.Dot(solid.Points[t.A] - origin, Point3.Cross(solid.Points[t.B] - origin, solid.Points[t.C] - origin));
        return volume / 6;
    }

    private static Point3 Center(Solid solid)
    {
        var origin = solid.Points[solid.Triangles[0].A];
        var (sum, volume) = (default(Point3), 0.0);
        foreach (var t in solid.Triangles)
        {
            var (a, b, c) = (solid.Points[t.A] - origin, solid.Points[t.B] - origin, solid.Points[t.C] - origin);
            var part = Point3.Dot(a, Point3.Cross(b, c));
            sum += (a + b + c) * (part / 4);
            volume += part;
        }
        return origin + sum * (1 / volume);
    }

    private static MeshData Mesh(Solid solid, bool inside)
    {
        var mesh = new MeshData();
        var known = new Dictionary<Vertex, uint>();
        foreach (var triangle in solid.Triangles)
        {
            if (triangle.Cell >= 0 != inside) continue;
            var (a, b, c) = (triangle.VA.Position, triangle.VB.Position, triangle.VC.Position);
            if (Vector3.Cross(b - a, c - a).LengthSquared() == 0) continue;
            mesh.Indices.Add(Use(triangle.VA));
            mesh.Indices.Add(Use(triangle.VB));
            mesh.Indices.Add(Use(triangle.VC));
        }
        return mesh;

        uint Use(Vertex vertex)
        {
            if (known.TryGetValue(vertex, out var index)) return index;
            mesh.Vertices.Add(vertex);
            return known[vertex] = (uint)mesh.Vertices.Count - 1;
        }
    }

    private MeshData Hull(Solid solid, Point3 center)
    {
        var points = solid.Triangles.SelectMany(static t => new[] { t.A, t.B, t.C }).Distinct().Select(index => solid.Points[index]).ToArray();
        var hull = ConvexHull.Build(points, HullCorners);
        if (hull is null || hull.Volume < 1e-12 * _size * _size * _size)
        {
            // A splinter: its box, with some thickness.
            var least = 0.002 * _size;
            var low = points.Aggregate((a, b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z))) - new Point3(least, least, least);
            var high = points.Aggregate((a, b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z))) + new Point3(least, least, least);
            hull = ConvexHull.Build([.. Enumerable.Range(0, 8).Select(i => new Point3((i & 1) == 0 ? low.X : high.X, (i & 2) == 0 ? low.Y : high.Y, (i & 4) == 0 ? low.Z : high.Z))])!;
        }
        var mesh = new MeshData();
        var middle = center.ToVector();
        foreach (var point in hull.Points)
        {
            var away = point.ToVector() - middle;
            mesh.Vertices.Add(new(middle + away * HullShrink, away.LengthSquared() > 0 ? Vector3.Normalize(away) : Vector3.UnitY, default, default));
        }
        foreach (var index in hull.Triangles) mesh.Indices.Add((uint)index);
        return mesh;
    }

    // ---- Bonds and chunks --------------------------------------------------------------------------------------

    private static Dictionary<int, List<Face>> Faces(Solid solid)
    {
        var faces = new Dictionary<int, List<Face>>();
        foreach (var t in solid.Triangles)
        {
            if (t.Cell < 0) continue;
            var face = new Face(solid.Points[t.A], solid.Points[t.B], solid.Points[t.C]);
            if (!(face.Area > 0)) continue;
            if (!faces.TryGetValue(t.Cell, out var list)) faces.Add(t.Cell, list = []);
            list.Add(face);
        }
        return faces;
    }

    private List<FractureBond> Bonds(List<int> cellOf, Dictionary<int, List<Face>>[] faces)
    {
        var pieces = Enumerable.Range(0, cellOf.Count).ToLookup(piece => cellOf[piece]);
        var bonds = new List<FractureBond>();
        var least = 1e-8 * _size * _size;
        for (var a = 0; a < faces.Length; a++)
            foreach (var (beyond, own) in faces[a])
            {
                if (beyond < cellOf[a]) continue;
                var others = pieces[beyond].Where(b => faces[b].ContainsKey(cellOf[a])).ToArray();
                foreach (var b in others)
                {
                    var (area, center) = (0.0, default(Point3));
                    foreach (var face in own)
                    {
                        // Only a cell in several parts needs to know which one is behind the face.
                        if (others.Length > 1 && !faces[b][cellOf[a]].Exists(other => Covers(other, face.Center))) continue;
                        area += face.Area;
                        center += face.Center * face.Area;
                    }
                    if (area > least) bonds.Add(new(a, b, (center * (1 / area)).ToVector(), (float)area));
                }
            }
        return bonds;
    }

    private static bool Covers(in Face face, Point3 point)
    {
        var normal = Point3.Cross(face.B - face.A, face.C - face.A);
        var slack = -1e-6 * Point3.Dot(normal, normal);
        return Point3.Dot(Point3.Cross(face.B - face.A, point - face.A), normal) >= slack
            && Point3.Dot(Point3.Cross(face.C - face.B, point - face.B), normal) >= slack
            && Point3.Dot(Point3.Cross(face.A - face.C, point - face.C), normal) >= slack;
    }

    /// <summary>Ties parts of the mesh that only touch, such as the legs of a chair made of boxes, where they come nearest.</summary>
    private void JoinShells(List<FractureBond> bonds, List<(Solid Solid, double Volume)> pieces, Point3[] centers)
    {
        var boxes = pieces.Select(piece =>
        {
            var points = piece.Solid.Triangles.SelectMany(static t => new[] { t.A, t.B, t.C }).Select(index => piece.Solid.Points[index].ToVector()).ToArray();
            return (Min: points.Aggregate(Vector3.Min), Max: points.Aggregate(Vector3.Max));
        }).ToArray();
        while (true)
        {
            var island = Islands(pieces.Count, bonds);
            if (island.Max() == 0) return;
            var (best, gap, away) = ((-1, -1), 0.01f * (float)_size, double.PositiveInfinity);
            for (var a = 0; a < pieces.Count; a++)
                for (var b = a + 1; b < pieces.Count; b++)
                {
                    if (island[a] == island[b]) continue;
                    var between = Vector3.Max(Vector3.Zero, Vector3.Max(boxes[a].Min - boxes[b].Max, boxes[b].Min - boxes[a].Max)).Length();
                    if (between > gap) continue;
                    if ((centers[a] - centers[b]).Length is var distance && distance < away) (best, away) = ((a, b), distance);
                }
            if (best.Item1 < 0) return;
            var (first, second) = best;
            var overlap = Vector3.Max(Vector3.Zero, Vector3.Min(boxes[first].Max, boxes[second].Max) - Vector3.Max(boxes[first].Min, boxes[second].Min));
            var area = MathF.Max(overlap.X * overlap.Y, MathF.Max(overlap.Y * overlap.Z, overlap.X * overlap.Z));
            bonds.Add(new(first, second, ((centers[first] + centers[second]) * 0.5).ToVector(), MathF.Max(area, 1e-6f * (float)(_size * _size))));
        }
    }

    /// <summary>The number of the connected group each piece is in, counted from 0.</summary>
    private static int[] Islands(int count, List<FractureBond> bonds)
    {
        var island = Enumerable.Range(0, count).ToArray();
        foreach (var bond in bonds) island[Root(bond.A)] = Root(bond.B);
        var numbers = new Dictionary<int, int>();
        return [.. island.Select((_, piece) => numbers.TryGetValue(Root(piece), out var number) ? number : numbers[Root(piece)] = numbers.Count)];

        int Root(int piece)
        {
            while (island[piece] != piece) piece = island[piece] = island[island[piece]];
            return piece;
        }
    }

    /// <summary>Groups the pieces: from the ones furthest apart, each group takes the nearest piece it has a bond with.</summary>
    private int[] Chunks(List<FractureBond> bonds, List<(Solid Solid, double Volume)> pieces, Point3[] centers)
    {
        var chunk = new int[pieces.Count];
        if (_settings.Chunks < 2) return chunk;
        Array.Fill(chunk, -1);
        var seeds = new List<int> { new Random(_settings.Seed).Next(pieces.Count) };
        while (seeds.Count < Math.Min(_settings.Chunks, pieces.Count))
            seeds.Add(Enumerable.Range(0, pieces.Count).MaxBy(piece => seeds.Min(seed => (centers[piece] - centers[seed]).Length)));
        var neighbours = bonds.SelectMany(static bond => new[] { (bond.A, bond.B), (bond.B, bond.A) }).ToLookup(static pair => pair.Item1, static pair => pair.Item2);
        var queue = new PriorityQueue<(int Piece, int Chunk), double>();
        for (var index = 0; index < seeds.Count; index++) queue.Enqueue((seeds[index], index), 0);
        var next = seeds.Count;
        for (var loose = 0; ; )
        {
            while (queue.TryDequeue(out var item, out _))
            {
                if (chunk[item.Piece] >= 0) continue;
                chunk[item.Piece] = item.Chunk;
                foreach (var neighbour in neighbours[item.Piece])
                    if (chunk[neighbour] < 0) queue.Enqueue((neighbour, item.Chunk), (centers[neighbour] - centers[seeds[item.Chunk]]).Length);
            }
            // A part without a bond to the others is a group of its own.
            while (loose < chunk.Length && chunk[loose] >= 0) loose++;
            if (loose == chunk.Length) return chunk;
            seeds.Add(loose);
            queue.Enqueue((loose, next++), 0);
        }
    }
}
