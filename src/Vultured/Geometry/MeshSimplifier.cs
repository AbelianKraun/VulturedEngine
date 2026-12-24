using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// Makes the levels of detail of a mesh by collapsing edges in the order of the error they add, measured with quadrics
/// (Garland and Heckbert 1997) that also follow the normals, texture coordinates, colours and skin weights (Hoppe 1999).
/// A vertex moves onto a neighbour and nowhere else, so every level uses the vertices of the full mesh. The two sides of a
/// seam move together along it, an open border keeps its line, and vertices the caller locks stay.
/// </summary>
internal sealed class MeshSimplifier
{
    /// <summary>A mesh or a level with fewer triangles is not simplified further.</summary>
    internal const int MinTriangles = 32;
    /// <summary>A level that keeps more than this share of the level before it is not worth a switch.</summary>
    private const float WorthwhileShare = 0.9f;
    /// <summary>Vertices this many times closer than the size of the mesh are at the same place.</summary>
    private const float PlaceSteps = 1 << 18;
    private const int Attributes = 15;
    private const float BorderWeight = 10, SeamWeight = 1;
    // What a difference of 1 counts as, in sizes of the mesh. A wrong skin weight moves the vertex with the wrong bone.
    private const float NormalScale = 0.02f, ColorScale = 0.03f, SkinScale = 0.2f, UvScale = 0.5f, LightmapScale = 0.25f;

    private readonly MeshData _mesh;
    private readonly float _size;
    /// <summary>The vertices that stand for every vertex with the same data, by vertex, and their positions' numbers.</summary>
    private readonly int[] _corners, _place;
    private readonly Vector3[] _positions;
    private readonly bool[] _locked;
    private readonly bool[] _dead;
    private int _triangles;
    // The corners around each position, as linked lists that a collapse joins.
    private readonly int[] _head, _tail, _next;
    private readonly float[] _attributes;
    private readonly Quadric[] _planes, _spread;
    private readonly Vector4D[] _gradients;
    private readonly int[] _stamps, _marks, _shared;
    private int _mark;
    private int _sequence;
    private readonly PriorityQueue<(int From, int To, int FromStamp, int ToStamp), (double Cost, int Sequence)> _queue = new();
    private readonly List<int> _around = [], _others = [];
    private readonly List<(int From, int To)> _moves = [];

    /// <param name="locked">Positions that stay, such as those another part of the model shares. Null for none.</param>
    public static List<MeshLod> Generate(MeshData mesh, MeshLodSettings settings, IReadOnlySet<Vector3>? locked = null)
    {
        settings.Validate();
        var lods = new List<MeshLod>();
        if (settings.Levels == 0 || mesh.Indices.Count / 3 < MinTriangles) return lods;
        var bounds = Aabb.FromVertices(CollectionsMarshal.AsSpan(mesh.Vertices));
        var size = (bounds.Max - bounds.Min).Length();
        if (!(size > 0) || !float.IsFinite(size)) return lods;
        var diameter = 2 * BoundingSphere.FromPoints(CollectionsMarshal.AsSpan(mesh.Vertices)).Radius;
        var simplifier = new MeshSimplifier(mesh, bounds.Min, size, locked);
        double target = simplifier._triangles, worst = 0;
        var previous = mesh.Indices.Count / 3;
        while (lods.Count < settings.Levels && previous >= MinTriangles)
        {
            target *= settings.Reduction;
            var reached = simplifier.Reduce((int)target, settings.MaxDeviation, ref worst);
            if (simplifier._triangles <= previous * WorthwhileShare && simplifier._triangles > 0)
            {
                var error = (float)Math.Sqrt(worst) * size;
                var limit = lods.Count == 0 ? 1 : lods[^1].ScreenSize;
                lods.Add(new([.. TriangleOrder.Optimize(simplifier.Indices(), mesh.Vertices.Count)], error, MathF.Min(limit, MeshLods.ScreenSize(error, diameter))));
                previous = simplifier._triangles;
            }
            if (!reached) break;
        }
        return lods;
    }

    private MeshSimplifier(MeshData mesh, Vector3 origin, float size, IReadOnlySet<Vector3>? locked)
    {
        (_mesh, _size) = (mesh, size);
        var count = mesh.Vertices.Count;
        var (wedges, places) = (new Dictionary<Wedge, int>(count), new Dictionary<Vector3, int>(count));
        var same = new int[count];
        _place = new int[count];
        for (var i = 0; i < count; i++)
        {
            var vertex = mesh.Vertices[i];
            // Exporters and generators leave the two sides of a seam a rounding error apart.
            var spot = vertex.Position / size * PlaceSteps;
            spot = new(MathF.Round(spot.X), MathF.Round(spot.Y), MathF.Round(spot.Z));
            if (!places.TryGetValue(spot, out _place[i])) places.Add(spot, _place[i] = places.Count);
            var key = new Wedge(_place[i], vertex.Normal, vertex.TexCoord, vertex.Tangent.W < 0, vertex.Color,
                i < mesh.SkinWeights.Count ? mesh.SkinWeights[i] : default, mesh.LightmapUvs is { } uvs ? uvs[i] : default);
            same[i] = wedges.TryAdd(key, i) ? i : wedges[key];
        }
        _positions = new Vector3[places.Count];
        _locked = new bool[places.Count];
        for (var i = 0; i < count; i++)
        {
            _positions[_place[i]] = (mesh.Vertices[i].Position - origin) / size;
            _locked[_place[i]] |= locked?.Contains(mesh.Vertices[i].Position) == true;
        }

        _corners = new int[mesh.Indices.Count];
        _dead = new bool[mesh.Indices.Count / 3];
        _next = new int[_corners.Length];
        (_head, _tail) = (new int[_positions.Length], new int[_positions.Length]);
        Array.Fill(_head, -1);
        Array.Fill(_tail, -1);
        for (var triangle = 0; triangle < _dead.Length; triangle++)
        {
            for (var corner = triangle * 3; corner < triangle * 3 + 3; corner++) _corners[corner] = same[(int)mesh.Indices[corner]];
            var (a, b, c) = Places(triangle);
            if (_dead[triangle] = a == b || b == c || a == c) continue;
            _triangles++;
            for (var corner = triangle * 3; corner < triangle * 3 + 3; corner++)
            {
                var place = _place[_corners[corner]];
                _next[corner] = -1;
                if (_head[place] < 0) _head[place] = corner;
                else _next[_tail[place]] = corner;
                _tail[place] = corner;
            }
        }
        _attributes = MeasureAttributes();
        (_planes, _spread, _gradients) = (new Quadric[_positions.Length], new Quadric[count], new Vector4D[count * Attributes]);
        (_stamps, _marks, _shared) = (new int[_positions.Length], new int[_positions.Length], new int[_positions.Length]);
        AddQuadrics();
        for (var place = 0; place < _positions.Length; place++)
        {
            Neighbours(place, _around);
            foreach (var other in _around) Push(place, other);
        }
    }

    /// <summary>What makes two vertices the same to the surface. Tangents that differ only in direction follow from the rest.</summary>
    private readonly record struct Wedge(int Place, Vector3 Normal, Vector2 Uv, bool Mirrored, Vector4 Color, SkinWeights Skin, Vector2 LightmapUv);

    /// <summary>A plane sum: the area-weighted squared distance of a point to the planes in it.</summary>
    private struct Quadric
    {
        public double XX, YY, ZZ, XY, XZ, YZ, X, Y, Z, C, Weight;

        /// <summary>Adds the square of <c>dot(direction, p) + offset</c>.</summary>
        public void Add(Vector3 direction, double offset, double weight)
        {
            double x = direction.X, y = direction.Y, z = direction.Z;
            XX += weight * x * x; YY += weight * y * y; ZZ += weight * z * z;
            XY += weight * x * y; XZ += weight * x * z; YZ += weight * y * z;
            X += weight * x * offset; Y += weight * y * offset; Z += weight * z * offset;
            C += weight * offset * offset;
        }

        public void Add(in Quadric other)
        {
            XX += other.XX; YY += other.YY; ZZ += other.ZZ; XY += other.XY; XZ += other.XZ; YZ += other.YZ;
            X += other.X; Y += other.Y; Z += other.Z; C += other.C; Weight += other.Weight;
        }

        public readonly double At(Vector3 p) => XX * p.X * p.X + YY * p.Y * p.Y + ZZ * p.Z * p.Z
            + 2 * (XY * p.X * p.Y + XZ * p.X * p.Z + YZ * p.Y * p.Z + X * p.X + Y * p.Y + Z * p.Z) + C;
    }

    private record struct Vector4D(double X, double Y, double Z, double W);

    private (int A, int B, int C) Places(int triangle) =>
        (_place[_corners[triangle * 3]], _place[_corners[triangle * 3 + 1]], _place[_corners[triangle * 3 + 2]]);

    /// <summary>
    /// The attributes of every vertex, scaled so that a difference counts as a distance: texture coordinates by how large
    /// they are on the surface, the others by a share of the mesh's size.
    /// </summary>
    private float[] MeasureAttributes()
    {
        double surface = 0, texture = 0, lightmap = 0;
        for (var triangle = 0; triangle < _dead.Length; triangle++)
        {
            if (_dead[triangle]) continue;
            var (a, b, c) = (_corners[triangle * 3], _corners[triangle * 3 + 1], _corners[triangle * 3 + 2]);
            surface += Vector3.Cross(_positions[_place[b]] - _positions[_place[a]], _positions[_place[c]] - _positions[_place[a]]).Length();
            texture += Finite(Area(_mesh.Vertices[a].TexCoord, _mesh.Vertices[b].TexCoord, _mesh.Vertices[c].TexCoord));
            if (_mesh.LightmapUvs is { } uvs) lightmap += Finite(Area(uvs[a], uvs[b], uvs[c]));
        }
        var uvScale = texture > 1e-12 ? UvScale * (float)Math.Sqrt(surface / texture) : 0;
        var lightmapScale = lightmap > 1e-12 ? LightmapScale * (float)Math.Sqrt(surface / lightmap) : 0;
        var values = new float[_mesh.Vertices.Count * Attributes];
        for (var i = 0; i < _mesh.Vertices.Count; i++)
        {
            var vertex = _mesh.Vertices[i];
            var target = values.AsSpan(i * Attributes, Attributes);
            (vertex.Normal * NormalScale).CopyTo(target);
            (vertex.TexCoord * uvScale).CopyTo(target[3..]);
            if (_mesh.LightmapUvs is { } uvs) (uvs[i] * lightmapScale).CopyTo(target[5..]);
            (vertex.Color * ColorScale).CopyTo(target[7..]);
            if (i < _mesh.SkinWeights.Count) (Signature(_mesh.SkinWeights[i]) * SkinScale).CopyTo(target[11..]);
        }
        // Exporters write NaN where a face has no texture coordinates. One of them would spoil every cost it adds to.
        foreach (ref var value in values.AsSpan())
            if (!float.IsFinite(value)) value = 0;
        return values;

        static double Finite(double area) => double.IsFinite(area) ? area : 0;

        static double Area(Vector2 a, Vector2 b, Vector2 c) => Math.Abs((double)(b.X - a.X) * (c.Y - a.Y) - (double)(b.Y - a.Y) * (c.X - a.X));

        // A bone has a direction of its own in four dimensions, so vertices that follow other bones are far apart and a
        // blend between two bones is a line.
        static Vector4 Signature(SkinWeights skin) => skin.Weights.X * Direction(skin.J0) + skin.Weights.Y * Direction(skin.J1)
            + skin.Weights.Z * Direction(skin.J2) + skin.Weights.W * Direction(skin.J3);

        static Vector4 Direction(uint joint)
        {
            Span<float> parts = stackalloc float[4];
            for (var i = 0; i < 4; i++)
            {
                var hash = (joint * 4 + (uint)i + 1) * 2654435761u;
                hash = (hash ^ hash >> 15) * 2246822519u;
                hash = (hash ^ hash >> 13) * 3266489917u;
                parts[i] = ((hash ^ hash >> 16) & 0xFFFF) / 32767.5f - 1;
            }
            var direction = new Vector4(parts);
            return direction.LengthSquared() > 1e-6f ? Vector4.Normalize(direction) : Vector4.UnitX;
        }
    }

    private void AddQuadrics()
    {
        var edges = new Dictionary<(int, int), (int Triangle, int From, int To, bool Paired)>(_triangles * 3 / 2);
        for (var triangle = 0; triangle < _dead.Length; triangle++)
        {
            if (_dead[triangle]) continue;
            var (a, b, c) = Places(triangle);
            var (ab, ac) = (_positions[b] - _positions[a], _positions[c] - _positions[a]);
            var cross = Vector3.Cross(ab, ac);
            var length = cross.Length();
            if (length > 1e-12f)
            {
                var plane = default(Quadric);
                plane.Add(cross / length, -Vector3.Dot(cross / length, _positions[a]), length / 2);
                plane.Weight = length / 2;
                _planes[a].Add(plane);
                _planes[b].Add(plane);
                _planes[c].Add(plane);
                SpreadAttributes(triangle, _positions[a], ab, ac, length / 2);
            }
            for (var i = 0; i < 3; i++)
            {
                var (from, to) = (_corners[triangle * 3 + i], _corners[triangle * 3 + (i + 1) % 3]);
                var (start, end) = (_place[from], _place[to]);
                var key = start < end ? (start, end) : (end, start);
                if (!edges.TryGetValue(key, out var edge))
                {
                    edges.Add(key, (triangle, from, to, false));
                    continue;
                }
                edges[key] = edge with { Paired = true };
                if (edge.From == to && edge.To == from) continue;
                // The two triangles use other vertices here: a seam, whose line should stay where it is.
                HoldEdge(triangle, start, end, SeamWeight);
                HoldEdge(edge.Triangle, start, end, SeamWeight);
            }
        }
        foreach (var ((start, end), edge) in edges)
            if (!edge.Paired) HoldEdge(edge.Triangle, start, end, BorderWeight);
    }

    /// <summary>Adds the plane through an edge that stands upright on a triangle, so that moving off the edge's line costs.</summary>
    private void HoldEdge(int triangle, int start, int end, float weight)
    {
        var (a, b, c) = Places(triangle);
        var normal = Vector3.Cross(_positions[b] - _positions[a], _positions[c] - _positions[a]);
        var edge = _positions[end] - _positions[start];
        var upright = Vector3.Cross(edge, normal);
        if (!(upright.LengthSquared() > 1e-24f)) return;
        upright = Vector3.Normalize(upright);
        var plane = default(Quadric);
        plane.Add(upright, -Vector3.Dot(upright, _positions[start]), edge.LengthSquared() * weight);
        _planes[start].Add(plane);
        _planes[end].Add(plane);
    }

    /// <summary>Adds how the attributes run over a triangle to its three vertices.</summary>
    private void SpreadAttributes(int triangle, Vector3 origin, Vector3 ab, Vector3 ac, float area)
    {
        var (a, b, c) = (_corners[triangle * 3], _corners[triangle * 3 + 1], _corners[triangle * 3 + 2]);
        double d00 = ab.LengthSquared(), d01 = Vector3.Dot(ab, ac), d11 = ac.LengthSquared();
        var determinant = d00 * d11 - d01 * d01;
        if (!(determinant > 1e-24)) return;
        var spread = default(Quadric);
        spread.Weight = area;
        Span<Vector4D> gradients = stackalloc Vector4D[Attributes];
        for (var i = 0; i < Attributes; i++)
        {
            var value = _attributes[a * Attributes + i];
            var (along, across) = (_attributes[b * Attributes + i] - value, _attributes[c * Attributes + i] - value);
            var gradient = ab * (float)((d11 * along - d01 * across) / determinant) + ac * (float)((d00 * across - d01 * along) / determinant);
            var offset = value - Vector3.Dot(gradient, origin);
            spread.Add(gradient, offset, area);
            gradients[i] = new(gradient.X * (double)area, gradient.Y * (double)area, gradient.Z * (double)area, offset * (double)area);
        }
        foreach (var vertex in (ReadOnlySpan<int>)[a, b, c])
        {
            _spread[vertex].Add(spread);
            AddGradients(vertex, gradients);
        }
    }

    private void AddGradients(int vertex, ReadOnlySpan<Vector4D> added)
    {
        var target = _gradients.AsSpan(vertex * Attributes, Attributes);
        for (var i = 0; i < Attributes; i++)
        {
            ref var sum = ref target[i];
            sum = new(sum.X + added[i].X, sum.Y + added[i].Y, sum.Z + added[i].Z, sum.W + added[i].W);
        }
    }

    /// <summary>The squared error of the attributes when the surface around <paramref name="from"/> has those of <paramref name="to"/> at its place.</summary>
    private double AttributeError(int from, int to)
    {
        ref readonly var spread = ref _spread[from];
        if (!(spread.Weight > 0)) return 0;
        var position = _positions[_place[to]];
        var error = spread.At(position);
        var gradients = _gradients.AsSpan(from * Attributes, Attributes);
        for (var i = 0; i < Attributes; i++)
        {
            double value = _attributes[to * Attributes + i];
            ref readonly var gradient = ref gradients[i];
            error += value * (value * spread.Weight - 2 * (gradient.X * position.X + gradient.Y * position.Y + gradient.Z * position.Z + gradient.W));
        }
        return Math.Max(0, error / spread.Weight);
    }

    /// <summary>Collapses edges until <paramref name="target"/> triangles are left. False when no edge within the error limit is left.</summary>
    /// <param name="worst">The largest squared error so far.</param>
    private bool Reduce(int target, double limit, ref double worst)
    {
        while (_triangles > target)
        {
            if (!_queue.TryPeek(out var edge, out var priority) || priority.Cost > limit * limit) return false;
            _queue.Dequeue();
            if (_stamps[edge.From] != edge.FromStamp || _stamps[edge.To] != edge.ToStamp || !FindMoves(edge.From, edge.To) || Folds(edge.From, edge.To)) continue;
            Collapse(edge.From, edge.To);
            worst = Math.Max(worst, priority.Cost);
        }
        return true;
    }

    private void Push(int from, int to)
    {
        if (_locked[from] || !FindMoves(from, to)) return;
        ref readonly var planes = ref _planes[from];
        var cost = planes.Weight > 0 ? Math.Max(0, planes.At(_positions[to]) / planes.Weight) : 0;
        var attributes = 0.0;
        foreach (var (start, end) in _moves) attributes = Math.Max(attributes, AttributeError(start, end));
        _queue.Enqueue((from, to, _stamps[from], _stamps[to]), (cost + attributes, _sequence++));
    }

    /// <summary>
    /// Finds onto which vertex of <paramref name="to"/> each vertex of <paramref name="from"/> goes. False when the edge cannot
    /// collapse: it leaves a border or a seam, or the surface would touch itself.
    /// </summary>
    private bool FindMoves(int from, int to)
    {
        _moves.Clear();
        var token = ++_mark;
        var (open, onEdge) = (0, 0);
        for (var corner = _head[from]; corner >= 0; corner = _next[corner])
        {
            if (_dead[corner / 3]) continue;
            var first = corner - corner % 3;
            var other = -1;
            for (var i = first; i < first + 3; i++)
            {
                var place = _place[_corners[i]];
                if (place == from) continue;
                if (_marks[place] != token) (_marks[place], _shared[place]) = (token, 0);
                switch (++_shared[place])
                {
                    case 1: open++; break;
                    case 2: open--; break;
                    default: return false; // More than two triangles share the edge.
                }
                if (place == to) other = _corners[i];
            }
            if (other < 0) continue;
            onEdge++;
            var known = false;
            foreach (var (start, end) in _moves)
            {
                if (start != _corners[corner]) continue;
                if (end != other) return false; // A seam ends here.
                known = true;
            }
            if (!known) _moves.Add((_corners[corner], other));
        }
        // On a border the edge must be a part of it.
        if (onEdge == 0 || open is not (0 or 2) || open == 2 && onEdge != 1) return false;
        for (var corner = _head[from]; corner >= 0; corner = _next[corner])
        {
            if (_dead[corner / 3]) continue;
            var known = false;
            foreach (var (start, _) in _moves) known |= start == _corners[corner];
            if (!known) return false; // The other side of a seam that the edge does not follow.
        }
        // The two ends may share only the neighbours across the triangles that go.
        var common = 0;
        for (var corner = _head[to]; corner >= 0; corner = _next[corner])
        {
            if (_dead[corner / 3]) continue;
            var first = corner - corner % 3;
            for (var i = first; i < first + 3; i++)
            {
                var place = _place[_corners[i]];
                if (place == to || place == from || _marks[place] != token || _shared[place] < 0) continue;
                _shared[place] = -1;
                common++;
            }
        }
        return common == onEdge;
    }

    /// <summary>Whether a triangle around <paramref name="from"/> would turn over or lose its area.</summary>
    private bool Folds(int from, int to)
    {
        for (var corner = _head[from]; corner >= 0; corner = _next[corner])
        {
            if (_dead[corner / 3]) continue;
            var first = corner - corner % 3;
            var (b, c) = (_place[_corners[first + (corner + 1) % 3]], _place[_corners[first + (corner + 2) % 3]]);
            if (b == to || c == to) continue;
            var across = _positions[c] - _positions[b];
            var before = Vector3.Cross(across, _positions[from] - _positions[b]);
            var after = Vector3.Cross(across, _positions[to] - _positions[b]);
            if (Vector3.Dot(before, after) <= 0.25f * before.Length() * after.Length()) return true;
        }
        return false;
    }

    private void Collapse(int from, int to)
    {
        foreach (var (start, end) in _moves)
        {
            _spread[end].Add(_spread[start]);
            AddGradients(end, _gradients.AsSpan(start * Attributes, Attributes));
        }
        _planes[to].Add(_planes[from]);
        for (var corner = _head[from]; corner >= 0; corner = _next[corner])
        {
            if (_dead[corner / 3]) continue;
            var (a, b, c) = Places(corner / 3);
            if (a == to || b == to || c == to)
            {
                _dead[corner / 3] = true;
                _triangles--;
                continue;
            }
            foreach (var (start, end) in _moves)
                if (_corners[corner] == start)
                {
                    _corners[corner] = end;
                    break;
                }
        }
        _next[_tail[to]] = _head[from];
        _tail[to] = _tail[from];
        _head[from] = -1;
        _stamps[from]++;
        _stamps[to]++;
        Neighbours(to, _others);
        foreach (var other in _others)
        {
            Push(to, other);
            Push(other, to);
        }
    }

    private void Neighbours(int place, List<int> found)
    {
        found.Clear();
        var token = ++_mark;
        for (var corner = _head[place]; corner >= 0; corner = _next[corner])
        {
            if (_dead[corner / 3]) continue;
            var first = corner - corner % 3;
            for (var i = first; i < first + 3; i++)
            {
                var other = _place[_corners[i]];
                if (other == place || _marks[other] == token) continue;
                _marks[other] = token;
                found.Add(other);
            }
        }
    }

    private uint[] Indices()
    {
        var indices = new uint[_triangles * 3];
        var next = 0;
        for (var triangle = 0; triangle < _dead.Length; triangle++)
            for (var corner = triangle * 3; !_dead[triangle] && corner < triangle * 3 + 3; corner++) indices[next++] = (uint)_corners[corner];
        return indices;
    }
}
