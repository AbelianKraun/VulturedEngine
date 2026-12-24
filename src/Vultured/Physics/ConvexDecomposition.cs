using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Vultured.Physics;

/// <summary>
/// Splits a hollow or branching mesh into convex hulls that follow it, so a body that moves can carry it. It works like
/// V-HACD (Mamou) and CoACD (Wei et al. 2022): the mesh is turned into voxels, the part whose hull encloses the most empty
/// space is cut by the axis-aligned plane that leaves the least, again and again, and the pieces that lose nothing by it are
/// joined back. The hulls come from the mesh itself, clipped to its piece, not from the voxels. The same mesh and settings
/// always give the same hulls. Runs on any thread, in the browser as well.
/// </summary>
public static class ConvexDecomposition
{
    /// <summary>Goes up when the same input gives other hulls, which leaves the cached ones behind.</summary>
    private const int Version = 1;
    private const uint FileMark = 0x4C4C5548; // "HULL"
    private const int Remembered = 64;
    private static readonly ConcurrentDictionary<string, IReadOnlyList<MeshData>> Known = new();

    private readonly record struct Preset(int Resolution, int Cuts, double Tolerance);

    private static Preset For(ConvexDecompositionSettings settings)
    {
        var preset = settings.Quality switch
        {
            DecompositionQuality.Fast => new Preset(32, 8, 0.01),
            DecompositionQuality.Detailed => new Preset(128, 24, 0.001),
            _ => new Preset(64, 12, 0.003),
        };
        return settings.Resolution > 0 ? preset with { Resolution = settings.Resolution } : preset;
    }

    /// <summary>The hulls of <paramref name="mesh"/>, in its own space. Takes from milliseconds to a second or two: see <see cref="Cached"/>.</summary>
    /// <exception cref="ArgumentException">The settings are out of range, or the mesh has no triangle with an area.</exception>
    public static IReadOnlyList<MeshData> Split(MeshData mesh, ConvexDecompositionSettings? settings = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        settings ??= new();
        if (settings.Problem is { } problem) throw new ArgumentException(problem, nameof(settings));
        return [.. new Splitter(mesh, settings, For(settings), cancel).Run().Select(ToMesh)];
    }

    /// <summary>As <see cref="Split"/>, but the same geometry is only split once while the game runs.</summary>
    public static IReadOnlyList<MeshData> Cached(MeshData mesh, ConvexDecompositionSettings? settings = null) =>
        Cached(mesh, settings, _ => Split(mesh, settings));

    /// <param name="make">Makes the hulls under a key that no one asked for yet.</param>
    internal static IReadOnlyList<MeshData> Cached(MeshData mesh, ConvexDecompositionSettings? settings, Func<string, IReadOnlyList<MeshData>> make)
    {
        var key = Key(mesh, settings);
        if (Known.TryGetValue(key, out var hulls)) return hulls;
        hulls = make(key);
        if (Known.Count >= Remembered) Known.Clear();
        return Known[key] = hulls;
    }

    /// <summary>Names the hulls of a geometry with some settings, whatever file or node it comes from.</summary>
    internal static string Key(MeshData mesh, ConvexDecompositionSettings? settings)
    {
        settings ??= new();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        ReadOnlySpan<int> recipe = [Version, (int)settings.Quality, settings.MaxHulls, settings.MaxVertices, For(settings).Resolution, mesh.Vertices.Count];
        hash.AppendData(MemoryMarshal.AsBytes(recipe));
        var positions = new Vector3[mesh.Vertices.Count];
        for (var i = 0; i < positions.Length; i++) positions[i] = mesh.Vertices[i].Position;
        hash.AppendData(MemoryMarshal.AsBytes<Vector3>(positions));
        hash.AppendData(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(mesh.Indices)));
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>The space a closed mesh encloses, in cubic metres.</summary>
    public static float Volume(MeshData mesh)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        return (float)Math.Abs(SignedVolume(mesh));
    }

    private static double SignedVolume(MeshData mesh)
    {
        var volume = 0.0;
        if (mesh.Vertices.Count == 0) return 0;
        var origin = new Point3(mesh.Vertices[0].Position);
        for (var i = 0; i + 2 < mesh.Indices.Count; i += 3)
            volume += Point3.Dot(Corner(i) - origin, Point3.Cross(Corner(i + 1) - origin, Corner(i + 2) - origin));
        return volume / 6;

        Point3 Corner(int index) => new(mesh.Vertices[(int)mesh.Indices[index]].Position);
    }

    internal static void Write(Stream stream, IReadOnlyList<MeshData> hulls)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(FileMark);
        writer.Write(hulls.Count);
        foreach (var hull in hulls)
        {
            writer.Write(hull.Vertices.Count);
            foreach (var vertex in hull.Vertices)
            {
                writer.Write(vertex.Position.X);
                writer.Write(vertex.Position.Y);
                writer.Write(vertex.Position.Z);
            }
            writer.Write(hull.Indices.Count);
            foreach (var index in hull.Indices) writer.Write((byte)index);
        }
    }

    internal static IReadOnlyList<MeshData> Read(Stream stream)
    {
        using var reader = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        if (reader.ReadUInt32() != FileMark) throw new InvalidDataException("This is not a file of convex hulls.");
        var hulls = new MeshData[Count(1024)];
        for (var i = 0; i < hulls.Length; i++)
        {
            var points = new Vector3[Count(255)];
            for (var j = 0; j < points.Length; j++) points[j] = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            var triangles = new int[Count(3 * 512)];
            for (var j = 0; j < triangles.Length; j++)
                if ((triangles[j] = reader.ReadByte()) >= points.Length) throw new InvalidDataException("A convex hull names a corner it does not have.");
            hulls[i] = ToMesh(points, triangles);
        }
        return hulls;

        int Count(int most) => reader.ReadInt32() is var count && count >= 0 && count <= most ? count : throw new InvalidDataException("The file of convex hulls is damaged.");
    }

    private static MeshData ToMesh(ConvexHull hull) => ToMesh([.. hull.Points.Select(point => point.ToVector())], hull.Triangles);

    private static MeshData ToMesh(Vector3[] points, int[] triangles)
    {
        var mesh = new MeshData();
        var center = points.Aggregate(Vector3.Zero, (sum, point) => sum + point) / Math.Max(1, points.Length);
        foreach (var point in points)
            mesh.Vertices.Add(new(point, point == center ? Vector3.UnitY : Vector3.Normalize(point - center), default, default));
        foreach (var index in triangles) mesh.Indices.Add((uint)index);
        return mesh;
    }

    /// <summary>A block of voxels and where it ends in the mesh; the outer sides end nowhere.</summary>
    private sealed record Part(int[] Low, int[] High, double[] Min, double[] Max)
    {
        public double Waste { get; init; }
        /// <summary>Waste no cut could lower.</summary>
        public bool Final { get; init; }
    }

    private sealed class Splitter
    {
        private const byte Empty = 0, Surface = 1, Inside = 2, Outside = 3;

        private readonly ConvexDecompositionSettings _settings;
        private readonly Preset _preset;
        private readonly CancellationToken _cancel;
        private readonly Point3[] _points;
        private readonly int[] _triangles;
        private readonly double _cell;
        private readonly Point3 _origin;
        private readonly int[] _size = new int[3];
        private readonly byte[] _voxels;
        /// <summary>Where flat faces across each axis lie, and the area there: the best places to cut.</summary>
        private readonly (double At, double Area)[][] _walls;

        public Splitter(MeshData mesh, ConvexDecompositionSettings settings, Preset preset, CancellationToken cancel)
        {
            (_settings, _preset, _cancel) = (settings, preset, cancel);
            _points = [.. mesh.Vertices.Select(vertex => new Point3(vertex.Position))];
            var triangles = new List<int>();
            for (var i = 0; i + 2 < mesh.Indices.Count; i += 3)
            {
                var (a, b, c) = ((int)mesh.Indices[i], (int)mesh.Indices[i + 1], (int)mesh.Indices[i + 2]);
                if (Point3.Cross(_points[b] - _points[a], _points[c] - _points[a]).Length is > 0 and < double.PositiveInfinity) triangles.AddRange([a, b, c]);
            }
            if (triangles.Count == 0) throw new ArgumentException("The mesh has no triangle to split.", nameof(mesh));
            _triangles = [.. triangles];
            var (min, max) = (_points[_triangles[0]], _points[_triangles[0]]);
            foreach (var index in _triangles)
            {
                var p = _points[index];
                min = new(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y), Math.Min(min.Z, p.Z));
                max = new(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y), Math.Max(max.Z, p.Z));
            }
            var span = max - min;
            _cell = Math.Max(span.X, Math.Max(span.Y, span.Z)) / preset.Resolution;
            // An empty layer around it, and off the grid so that faces seldom lie between two voxels.
            _origin = min - new Point3(1.37, 1.37, 1.37) * _cell;
            for (var axis = 0; axis < 3; axis++) _size[axis] = (int)Math.Ceiling(span[axis] / _cell + 1.37) + 2;
            _voxels = new byte[_size[0] * _size[1] * _size[2]];
            _walls = Walls();
        }

        public IReadOnlyList<ConvexHull> Run()
        {
            var points = Used();
            var whole = HullOf(points);
            // A closed mesh that fills its hull is one already.
            var volume = 0.0;
            for (var i = 0; i < _triangles.Length; i += 3)
                volume += Point3.Dot(_points[_triangles[i]] - points[0], Point3.Cross(_points[_triangles[i + 1]] - points[0], _points[_triangles[i + 2]] - points[0])) / 6;
            if (_settings.MaxHulls == 1 || whole.Volume - Math.Abs(volume) < _preset.Tolerance * whole.Volume && HasNoEdge()) return [Limit(whole)];

            Voxelize();
            _cancel.ThrowIfCancellationRequested();
            var parts = Cut();
            var closed = IsClosed(volume);
            var clipped = new Piece?[parts.Count];
            ForEach(clipped.Length, i =>
            {
                if (Clip(parts[i]) is { } hull) clipped[i] = new(hull, Math.Min(hull.Volume, closed ? Solid(parts[i]) : Estimate(parts[i])));
            });
            var pieces = clipped.OfType<Piece>().ToList();
            return pieces.Count == 0 ? [Limit(whole)] : [.. Join(pieces, whole.Volume).Select(piece => Limit(piece.Hull))];
        }

        /// <param name="Solid">The volume of the mesh it stands for; the rest of the hull is empty space.</param>
        private sealed record Piece(ConvexHull Hull, double Solid);

        private List<Point3> Used() => [.. _triangles.Distinct().Select(index => _points[index])];

        private ConvexHull Limit(ConvexHull hull) => hull.Points.Length <= _settings.MaxVertices ? hull : ConvexHull.Build(hull.Points, _settings.MaxVertices) ?? hull;

        private void ForEach(int count, Action<int> body)
        {
            _cancel.ThrowIfCancellationRequested();
            if (OperatingSystem.IsBrowser() || count < 2)
                for (var i = 0; i < count; i++) body(i);
            else Parallel.For(0, count, body);
        }

        private int At(int x, int y, int z) => x + _size[0] * (y + _size[1] * z);

        // ---- Voxels ------------------------------------------------------------------------------------------------

        private void Voxelize()
        {
            for (var i = 0; i < _triangles.Length; i += 3)
                Mark((_points[_triangles[i]] - _origin) * (1 / _cell), (_points[_triangles[i + 1]] - _origin) * (1 / _cell), (_points[_triangles[i + 2]] - _origin) * (1 / _cell));
            // What the outside cannot reach is inside.
            var pending = new Stack<int>();
            Reach(0);
            var (row, layer) = (_size[0], _size[0] * _size[1]);
            while (pending.TryPop(out var at))
            {
                var (x, y, z) = (at % row, at / row % _size[1], at / layer);
                if (x > 0) Reach(at - 1);
                if (x < _size[0] - 1) Reach(at + 1);
                if (y > 0) Reach(at - row);
                if (y < _size[1] - 1) Reach(at + row);
                if (z > 0) Reach(at - layer);
                if (z < _size[2] - 1) Reach(at + layer);
            }
            for (var i = 0; i < _voxels.Length; i++)
                _voxels[i] = _voxels[i] switch { Outside => Empty, Empty => Inside, var surface => surface };

            void Reach(int at)
            {
                if (_voxels[at] != Empty) return;
                _voxels[at] = Outside;
                pending.Push(at);
            }
        }

        /// <summary>Marks the voxels a triangle passes through, in units of one voxel.</summary>
        private void Mark(Point3 a, Point3 b, Point3 c)
        {
            var normal = Point3.Cross(b - a, c - a);
            var (nx, ny, nz) = (Math.Abs(normal.X), Math.Abs(normal.Y), Math.Abs(normal.Z));
            // Along the axis it faces most, the triangle crosses only a few voxels of each column.
            var w = nx >= ny && nx >= nz ? 0 : ny >= nz ? 1 : 2;
            var (u, v) = ((w + 1) % 3, (w + 2) % 3);
            var offset = Point3.Dot(normal, a);
            var reach = (Math.Abs(normal[u]) + Math.Abs(normal[v])) / Math.Abs(normal[w]) / 2;
            var (u0, u1) = Range(u);
            var (v0, v1) = Range(v);
            var (w0, w1) = Range(w);
            Span<int> cell = stackalloc int[3];
            for (cell[u] = u0; cell[u] <= u1; cell[u]++)
            for (cell[v] = v0; cell[v] <= v1; cell[v]++)
            {
                var middle = (offset - normal[u] * (cell[u] + 0.5) - normal[v] * (cell[v] + 0.5)) / normal[w];
                var last = Math.Min(w1, (int)Math.Floor(middle + reach + 1e-9));
                for (cell[w] = Math.Max(w0, (int)Math.Floor(middle - reach - 1e-9)); cell[w] <= last; cell[w]++)
                {
                    ref var voxel = ref _voxels[At(cell[0], cell[1], cell[2])];
                    if (voxel == Empty && Overlaps(new(cell[0] + 0.5, cell[1] + 0.5, cell[2] + 0.5))) voxel = Surface;
                }
            }

            (int, int) Range(int axis) => (Math.Max(0, (int)Math.Floor(Math.Min(a[axis], Math.Min(b[axis], c[axis])) - 1e-9)),
                Math.Min(_size[axis] - 1, (int)Math.Floor(Math.Max(a[axis], Math.Max(b[axis], c[axis])) + 1e-9)));

            // The separating axes left: the box's own and the triangle's plane are met already.
            bool Overlaps(Point3 center)
            {
                const double half = 0.5 + 1e-9;
                var (p, q, r) = (a - center, b - center, c - center);
                return Edge(q - p, p, r) && Edge(r - q, q, p) && Edge(p - r, r, q);

                static bool Edge(Point3 edge, Point3 on, Point3 far) =>
                    Between(edge.Z * on.Y - edge.Y * on.Z, edge.Z * far.Y - edge.Y * far.Z, Math.Abs(edge.Z) + Math.Abs(edge.Y))
                    && Between(edge.X * on.Z - edge.Z * on.X, edge.X * far.Z - edge.Z * far.X, Math.Abs(edge.X) + Math.Abs(edge.Z))
                    && Between(edge.Y * on.X - edge.X * on.Y, edge.Y * far.X - edge.X * far.Y, Math.Abs(edge.Y) + Math.Abs(edge.X));

                static bool Between(double first, double second, double radius) =>
                    Math.Min(first, second) <= radius * half && Math.Max(first, second) >= -radius * half;
            }
        }

        private (double, double)[][] Walls()
        {
            var areas = new SortedDictionary<double, double>[] { [], [], [] };
            var total = 0.0;
            for (var i = 0; i < _triangles.Length; i += 3)
            {
                var a = _points[_triangles[i]];
                var normal = Point3.Cross(_points[_triangles[i + 1]] - a, _points[_triangles[i + 2]] - a);
                var area = normal.Length;
                total += area;
                for (var axis = 0; axis < 3; axis++)
                    if (Math.Abs(normal[axis]) > 0.99999 * area) areas[axis][a[axis]] = areas[axis].GetValueOrDefault(a[axis]) + area;
            }
            return [.. areas.Select(axis => axis.Where(wall => wall.Value > 0.002 * total).Select(wall => (wall.Key, wall.Value)).ToArray())];
        }

        // ---- Cutting -----------------------------------------------------------------------------------------------

        private List<Part> Cut()
        {
            var most = Math.Min(2 * _settings.MaxHulls, _settings.MaxHulls + 48);
            var parts = new List<Part> { new([0, 0, 0], [.. _size], [double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity],
                [double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity]) { Waste = double.PositiveInfinity } };
            var whole = Wrap([], Slices(parts[0], 0), 0, _size[0])?.Volume ?? 0;
            while (parts.Count < most)
            {
                var worst = -1;
                for (var i = 0; i < parts.Count; i++)
                    if (!parts[i].Final && parts[i].Waste > _preset.Tolerance * whole && (worst < 0 || parts[i].Waste > parts[worst].Waste)) worst = i;
                if (worst < 0) break;
                if (Best(parts[worst]) is not var (left, right))
                {
                    parts[worst] = parts[worst] with { Final = true };
                    continue;
                }
                parts[worst] = left;
                parts.Add(right);
            }
            return parts;
        }

        private readonly record struct Slice(Point3[] Corners, int Count);

        /// <summary>The outline of the voxels of each layer across an axis: all that a hull of some layers needs.</summary>
        private Slice[] Slices(Part part, int axis)
        {
            var (u, v) = ((axis + 1) % 3, (axis + 2) % 3);
            var slices = new Slice[part.High[axis] - part.Low[axis]];
            ForEach(slices.Length, n =>
            {
                Span<int> cell = stackalloc int[3];
                cell[axis] = part.Low[axis] + n;
                var count = 0;
                var outline = new List<(int U, int V)>();
                for (cell[u] = part.Low[u]; cell[u] < part.High[u]; cell[u]++)
                {
                    var (first, last) = (-1, -1);
                    for (cell[v] = part.Low[v]; cell[v] < part.High[v]; cell[v]++)
                    {
                        if (_voxels[At(cell[0], cell[1], cell[2])] == Empty) continue;
                        count++;
                        if (first < 0) first = cell[v];
                        last = cell[v] + 1;
                    }
                    if (first < 0) continue;
                    outline.Add((cell[u], first));
                    outline.Add((cell[u], last));
                    outline.Add((cell[u] + 1, first));
                    outline.Add((cell[u] + 1, last));
                }
                var hull = Outline(outline);
                var corners = new Point3[2 * hull.Count];
                for (var i = 0; i < hull.Count; i++)
                    for (var side = 0; side < 2; side++)
                        corners[2 * i + side] = default(Point3).With(axis, part.Low[axis] + n + side).With(u, hull[i].U).With(v, hull[i].V);
                slices[n] = new(corners, count);
            });
            return slices;
        }

        // Andrew's monotone chain.
        private static List<(int U, int V)> Outline(List<(int U, int V)> points)
        {
            points.Sort();
            var hull = new List<(int U, int V)>();
            for (var pass = 0; pass < 2; pass++)
            {
                var floor = hull.Count;
                foreach (var point in points)
                {
                    while (hull.Count >= floor + 2 && Turn(hull[^2], hull[^1], point) <= 0) hull.RemoveAt(hull.Count - 1);
                    hull.Add(point);
                }
                if (hull.Count > 0) hull.RemoveAt(hull.Count - 1);
                points.Reverse();
            }
            return hull;

            static long Turn((int U, int V) a, (int U, int V) b, (int U, int V) c) => (long)(b.U - a.U) * (c.V - a.V) - (long)(b.V - a.V) * (c.U - a.U);
        }

        /// <summary>The hull of some layers and of what <paramref name="known"/> wraps already.</summary>
        private static ConvexHull? Wrap(Point3[] known, Slice[] slices, int from, int to)
        {
            var points = new List<Point3>(known);
            for (var i = from; i < to; i++) points.AddRange(slices[i].Corners);
            return ConvexHull.Build(points);
        }

        /// <summary>The hulls on both sides of cuts across one axis. Each grows out of the one before it, and later cuts start from the nearest.</summary>
        private sealed class Sweep
        {
            private readonly Slice[] _slices;
            private readonly int[] _solid;
            private readonly SortedList<int, ConvexHull?> _left = [], _right = [];

            public Sweep(Slice[] slices)
            {
                _slices = slices;
                _solid = new int[slices.Length + 1];
                for (var i = 0; i < slices.Length; i++) _solid[i + 1] = _solid[i] + slices[i].Count;
                Low = Array.FindIndex(slices, slice => slice.Count > 0);
                High = Array.FindLastIndex(slices, slice => slice.Count > 0) + 1;
            }

            /// <summary>The layers with something in them.</summary>
            public int Low { get; }
            public int High { get; }

            /// <param name="cuts">In ascending order.</param>
            public void Grow(int[] cuts, bool left)
            {
                var hulls = left ? _left : _right;
                for (var i = 0; i < cuts.Length; i++)
                {
                    var at = left ? cuts[i] : cuts[^(i + 1)];
                    var hull = Hull(at, left);
                    lock (hulls) hulls[at] = hull;
                }
            }

            private ConvexHull? Hull(int at, bool left)
            {
                var hulls = left ? _left : _right;
                ConvexHull? known;
                lock (hulls)
                    if (hulls.TryGetValue(at, out known)) return known;
                var from = left ? Low : High;
                lock (hulls)
                    foreach (var (cut, hull) in hulls)
                        if (left ? cut <= at && cut > from : cut >= at && cut < from) (from, known) = (cut, hull);
                return left ? Wrap(known?.Points ?? [], _slices, from, at) : Wrap(known?.Points ?? [], _slices, at, from);
            }

            public (double Left, double Right) Waste(int at)
            {
                var (left, right) = (_solid[at], _solid[^1] - _solid[at]);
                return ((Hull(at, true)?.Volume ?? 0) - left, (Hull(at, false)?.Volume ?? 0) - right);
            }
        }

        /// <summary>The two halves of a part at the cut that encloses the least empty space, or null when it cannot be cut.</summary>
        private (Part, Part)? Best(Part part)
        {
            var sweeps = new Sweep[3];
            for (var axis = 0; axis < 3; axis++) sweeps[axis] = new(Slices(part, axis));
            if (sweeps[0].Low < 0) return null;
            var cuts = new int[3][];
            var steps = new int[3];
            for (var axis = 0; axis < 3; axis++)
            {
                var (low, high) = (sweeps[axis].Low, sweeps[axis].High);
                steps[axis] = Math.Max(1, (high - low) / _preset.Cuts);
                var chosen = new SortedSet<int>();
                for (var at = low + steps[axis]; at < high; at += steps[axis]) chosen.Add(at);
                foreach (var (wall, _) in _walls[axis])
                {
                    var at = (int)Math.Floor((wall - _origin[axis]) / _cell) - part.Low[axis];
                    for (var side = at; side <= at + 1; side++)
                        if (side > low && side < high) chosen.Add(side);
                }
                cuts[axis] = [.. chosen];
            }
            ForEach(6, i => sweeps[i / 2].Grow(cuts[i / 2], i % 2 == 0));
            var (best, cost) = (default(Trial), double.PositiveInfinity);
            for (var axis = 0; axis < 3; axis++)
                foreach (var at in cuts[axis]) Try(axis, at);
            if (double.IsPositiveInfinity(cost)) return null;
            // Then closer and closer to the best.
            for (var step = steps[best.Axis] / 2; step > 0; step /= 2)
            {
                var (axis, middle) = (best.Axis, best.At);
                int[] near = [.. new[] { middle - step, middle + step }.Where(at => at > sweeps[axis].Low && at < sweeps[axis].High)];
                ForEach(2 * near.Length, i => sweeps[axis].Grow([near[i / 2]], i % 2 == 0));
                foreach (var at in near) Try(axis, at);
            }

            var place = _origin[best.Axis] + (part.Low[best.Axis] + best.At) * _cell;
            var strongest = 0.0;
            var cut = place;
            foreach (var (wall, area) in _walls[best.Axis])
                if (Math.Abs(wall - place) < _cell && area > strongest && wall > part.Min[best.Axis] && wall < part.Max[best.Axis]) (cut, strongest) = (wall, area);
            return (part with { High = With(part.High, part.Low[best.Axis] + best.At), Max = With(part.Max, cut), Waste = best.Left },
                part with { Low = With(part.Low, part.Low[best.Axis] + best.At), Min = With(part.Min, cut), Waste = best.Right });

            T[] With<T>(T[] values, T value)
            {
                T[] copy = [.. values];
                copy[best.Axis] = value;
                return copy;
            }

            void Try(int axis, int at)
            {
                var (left, right) = sweeps[axis].Waste(at);
                // Halving a bowl gains nothing by itself, but its halves can be cut well; shaving bits off its rim leads nowhere.
                if (left + right + Math.Max(left, right) is var total && total < cost) (best, cost) = (new(axis, at, left, right), total);
            }
        }

        private readonly record struct Trial(int Axis, int At, double Left, double Right);

        // ---- Hulls -------------------------------------------------------------------------------------------------

        /// <summary>The hull of the solid inside a part: of the surface in it and of its corners that lie deep inside.</summary>
        private ConvexHull? Clip(Part part)
        {
            var points = new List<Point3>();
            var tolerance = 1e-5 * _cell;
            var polygon = new Polygon();
            for (var i = 0; i < _triangles.Length; i += 3)
            {
                var (a, b, c) = (_points[_triangles[i]], _points[_triangles[i + 1]], _points[_triangles[i + 2]]);
                if (Misses(part, a, b, c, tolerance)) continue;
                polygon.Set(a, b, c);
                for (var axis = 0; axis < 3; axis++)
                    foreach (var (limit, side) in new[] { (part.Min[axis], 1), (part.Max[axis], -1) })
                    {
                        var deepest = polygon.Trim(axis, limit, side);
                        // What only touches the cut belongs to the other half, unless it closes this one.
                        if (deepest <= tolerance && side * Point3.Cross(b - a, c - a)[axis] >= 0) polygon.Points.Clear();
                    }
                points.AddRange(polygon.Points);
            }
            for (var corner = 0; corner < 8; corner++)
            {
                var point = new Point3(Bound(0), Bound(1), Bound(2));
                if (!double.IsFinite(point.X + point.Y + point.Z)) continue;
                var cell = new int[3];
                for (var axis = 0; axis < 3; axis++) cell[axis] = (corner >> axis & 1) == 0 ? part.Low[axis] : part.High[axis] - 1;
                if (_voxels[At(cell[0], cell[1], cell[2])] == Inside) points.Add(point);

                double Bound(int axis) => (corner >> axis & 1) == 0 ? part.Min[axis] : part.Max[axis];
            }
            return points.Count < 3 ? null : HullOf(points);
        }

        private static bool Misses(Part part, Point3 a, Point3 b, Point3 c, double tolerance)
        {
            for (var axis = 0; axis < 3; axis++)
                if (Math.Max(a[axis], Math.Max(b[axis], c[axis])) < part.Min[axis] - tolerance || Math.Min(a[axis], Math.Min(b[axis], c[axis])) > part.Max[axis] + tolerance) return true;
            return false;
        }

        /// <summary>A triangle on its way through the sides of a box.</summary>
        private sealed class Polygon
        {
            private List<Point3> _next = [];
            public List<Point3> Points { get; private set; } = [];

            public void Set(Point3 a, Point3 b, Point3 c)
            {
                Points.Clear();
                Points.AddRange([a, b, c]);
            }

            /// <summary>Keeps what lies past the limit on one side of it.</summary>
            /// <returns>How far past it the polygon reached.</returns>
            public double Trim(int axis, double limit, int side)
            {
                if (double.IsInfinity(limit) || Points.Count == 0) return double.PositiveInfinity;
                _next.Clear();
                var deepest = double.NegativeInfinity;
                for (var n = 0; n < Points.Count; n++)
                {
                    var (from, to) = (Points[n], Points[(n + 1) % Points.Count]);
                    var (depth, beyond) = (side * (from[axis] - limit), side * (to[axis] - limit));
                    deepest = Math.Max(deepest, depth);
                    if (depth >= 0) _next.Add(from);
                    if (depth > 0 && beyond < 0 || depth < 0 && beyond > 0) _next.Add((from + (to - from) * (depth / (depth - beyond))).With(axis, limit));
                }
                (Points, _next) = (_next, Points);
                return deepest;
            }

            /// <summary>The integral of <paramref name="height"/>(x) over the polygon as seen along X, positive where it faces +X.</summary>
            public double Integrate(Func<double, double> height)
            {
                var sum = 0.0;
                for (var n = 1; n + 1 < Points.Count; n++)
                {
                    var (a, b, c) = (Points[0], Points[n], Points[n + 1]);
                    sum += Point3.Cross(b - a, c - a).X / 2 * (height(a.X) + height(b.X) + height(c.X)) / 3;
                }
                return sum;
            }
        }

        /// <summary>
        /// The volume of the solid inside a part. The flux of a field that grows along X only between the part's two ends
        /// needs no surface where the part was cut.
        /// </summary>
        private double Solid(Part part)
        {
            var low = double.IsInfinity(part.Min[0]) ? _origin.X : part.Min[0];
            var volume = 0.0;
            var polygon = new Polygon();
            var column = part with { Max = [double.PositiveInfinity, part.Max[1], part.Max[2]] };
            for (var i = 0; i < _triangles.Length; i += 3)
            {
                var (a, b, c) = (_points[_triangles[i]], _points[_triangles[i + 1]], _points[_triangles[i + 2]]);
                if (Misses(column, a, b, c, 0)) continue;
                Add(a, b, c, beyond: false);
                if (!double.IsInfinity(part.Max[0])) Add(a, b, c, beyond: true);
            }
            return Math.Abs(volume);

            void Add(Point3 a, Point3 b, Point3 c, bool beyond)
            {
                polygon.Set(a, b, c);
                for (var axis = 1; axis < 3; axis++)
                {
                    polygon.Trim(axis, part.Min[axis], 1);
                    polygon.Trim(axis, part.Max[axis], -1);
                }
                if (beyond)
                {
                    // A face on the end itself counts once, as part of the solid.
                    if (polygon.Trim(0, part.Max[0], 1) > 0) volume += polygon.Integrate(_ => part.Max[0] - low);
                    return;
                }
                polygon.Trim(0, low, 1);
                polygon.Trim(0, part.Max[0], -1);
                volume += polygon.Integrate(x => x - low);
            }
        }

        /// <summary>Half of the voxels on the surface and all of those inside.</summary>
        private double Estimate(Part part)
        {
            var halves = 0L;
            for (var z = part.Low[2]; z < part.High[2]; z++)
            for (var y = part.Low[1]; y < part.High[1]; y++)
            for (var x = part.Low[0]; x < part.High[0]; x++)
                halves += _voxels[At(x, y, z)];
            return halves * _cell * _cell * _cell / 2;
        }

        /// <summary>Whether the surface encloses about what the voxels do, so its volume can be trusted.</summary>
        private bool IsClosed(double volume)
        {
            var (surface, inside) = (0, 0);
            foreach (var voxel in _voxels)
                if (voxel == Surface) surface++;
                else if (voxel == Inside) inside++;
            var voxels = Math.Abs(volume) / (_cell * _cell * _cell);
            return voxels > inside + 0.02 * surface && voxels < inside + surface;
        }

        /// <summary>Whether every triangle has a neighbour on each side: a cup without thickness encloses as much as one with a lid.</summary>
        private bool HasNoEdge()
        {
            var open = new Dictionary<(Point3, Point3), int>();
            for (var i = 0; i < _triangles.Length; i++)
            {
                var (from, to) = (_points[_triangles[i]], _points[_triangles[i % 3 == 2 ? i - 2 : i + 1]]);
                if (from == to) continue;
                if (open.TryGetValue((to, from), out var count))
                {
                    if (count == 1) open.Remove((to, from));
                    else open[(to, from)] = count - 1;
                }
                else open[(from, to)] = open.GetValueOrDefault((from, to)) + 1;
            }
            return open.Count == 0;
        }

        private ConvexHull HullOf(List<Point3> points) => ConvexHull.Build(points) ?? Thicken(points);

        /// <summary>A sheet has no inside, so it gets a quarter of a voxel to each side.</summary>
        private ConvexHull Thicken(List<Point3> points)
        {
            var (far, reach) = (points[0], 0.0);
            foreach (var point in points)
                if ((point - points[0]).Length is var away && away > reach) (far, reach) = (point, away);
            var normal = default(Point3);
            foreach (var point in points)
                if (Point3.Cross(far - points[0], point - points[0]) is var across && across.Length > normal.Length) normal = across;
            var half = 0.25 * _cell;
            // Along a line the cross products are rounding, which would leave the points flat again.
            var offsets = normal.Length > 1e-5 * reach * Math.Max(reach, _cell) ? new[] { normal * (half / normal.Length) } : [new(half, 0, 0), new(0, half, 0), new(0, 0, half)];
            return ConvexHull.Build([.. points.SelectMany(point => offsets.SelectMany(offset => new[] { point + offset, point - offset }))])
                ?? throw new ArgumentException("A part of the mesh is too thin for a hull.");
        }

        // ---- Joining -----------------------------------------------------------------------------------------------

        /// <summary>Joins the pieces whose common hull encloses the least empty space, while it is next to nothing or there are too many.</summary>
        private List<Piece> Join(List<Piece> pieces, double whole)
        {
            var pairs = new Dictionary<(Piece, Piece), Piece>();
            Add([.. pieces.SelectMany((a, i) => pieces.Skip(i + 1).Select(b => (a, b)))]);
            while (pieces.Count > 1)
            {
                var (first, second, cost) = (0, 1, double.PositiveInfinity);
                for (var i = 0; i < pieces.Count; i++)
                    for (var j = i + 1; j < pieces.Count; j++)
                        if (pairs[(pieces[i], pieces[j])] is var pair && pair.Hull.Volume - pair.Solid is var price && price < cost) (first, second, cost) = (i, j, price);
                if (cost > _preset.Tolerance * whole && pieces.Count <= _settings.MaxHulls) break;
                var joined = pairs[(pieces[first], pieces[second])];
                foreach (var gone in new[] { pieces[first], pieces[second] })
                    foreach (var piece in pieces) _ = pairs.Remove((gone, piece)) | pairs.Remove((piece, gone));
                pieces.RemoveAt(second);
                pieces.RemoveAt(first);
                Add([.. pieces.Select(piece => (piece, joined))]);
                pieces.Add(joined);
            }
            return pieces;

            void Add((Piece A, Piece B)[] todo)
            {
                var made = new Piece[todo.Length];
                ForEach(todo.Length, i => made[i] = new(HullOf([.. todo[i].A.Hull.Points, .. todo[i].B.Hull.Points]), todo[i].A.Solid + todo[i].B.Solid));
                for (var i = 0; i < todo.Length; i++) pairs.Add(todo[i], made[i]);
            }
        }
    }
}
