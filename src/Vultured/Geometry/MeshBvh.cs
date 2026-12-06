using System.Numerics;
using System.Runtime.CompilerServices;

namespace Vultured;

/// <summary>
/// Bounding volume hierarchy over a triangle list, for ray queries. Built with the binned surface area heuristic
/// (16 bins per axis, as in Pharr, Jakob and Humphreys, "Physically Based Rendering", the BVH chapter) and walked
/// nearest child first. Triangles are copied out in tree order, so the structure does not follow later edits to
/// the source; <see cref="For"/> rebuilds when the vertex or index count changes and <see cref="Invalidate"/> forces it.
/// </summary>
public sealed class MeshBvh
{
    private const int Bins = 16;
    private const int MaxLeafTriangles = 4;
    private const int MaxDepth = 60;
    private const int StackSize = 128;

    private static readonly ConditionalWeakTable<MeshData, MeshBvh> Cache = new();

    private readonly Node[] _nodes;
    private readonly Triangle[] _triangles;
    private readonly int[] _ids;

    private struct Node
    {
        public Vector3 Min;
        public Vector3 Max;
        /// <summary>Leaf: index of the first triangle. Interior: index of the right child (the left one follows the node).</summary>
        public int Offset;
        /// <summary>Triangles in a leaf; zero for an interior node.</summary>
        public int Count;
    }

    private readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C);

    public MeshBvh(MeshData data) : this(data.Vertices, data.Indices)
    {
    }

    public MeshBvh(IReadOnlyList<Vertex> vertices, IReadOnlyList<uint> indices)
    {
        VertexCount = vertices.Count;
        IndexCount = indices.Count;
        TriangleCount = indices.Count / 3;
        var count = TriangleCount;
        var triangles = new Triangle[count];
        var bounds = new Aabb[count];
        var centroids = new Vector3[count];
        for (var i = 0; i < count; i++)
        {
            var a = vertices[(int)indices[3 * i]].Position;
            var b = vertices[(int)indices[3 * i + 1]].Position;
            var c = vertices[(int)indices[3 * i + 2]].Position;
            triangles[i] = new Triangle(a, b, c);
            bounds[i] = new Aabb(Vector3.Min(a, Vector3.Min(b, c)), Vector3.Max(a, Vector3.Max(b, c)));
            centroids[i] = (a + b + c) / 3f;
        }

        var order = new int[count];
        for (var i = 0; i < count; i++) order[i] = i;
        var nodes = new List<Node>(Math.Max(1, 2 * count / MaxLeafTriangles));
        if (count > 0) Build(nodes, order, 0, count, bounds, centroids, 0);
        _nodes = [.. nodes];

        _ids = order;
        _triangles = new Triangle[count];
        for (var i = 0; i < count; i++) _triangles[i] = triangles[order[i]];
    }

    /// <summary>Vertex count of the source when built; used to notice edits.</summary>
    public int VertexCount { get; }

    public int IndexCount { get; }
    public int TriangleCount { get; }
    public int NodeCount => _nodes.Length;

    /// <summary>Box around the whole mesh.</summary>
    public Aabb Bounds => _nodes.Length == 0 ? Aabb.Empty : new Aabb(_nodes[0].Min, _nodes[0].Max);

    /// <summary>The hierarchy of <paramref name="data"/>, built on first use and kept for as long as the data lives.</summary>
    public static MeshBvh For(MeshData data)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(data, out var bvh) && bvh.VertexCount == data.Vertices.Count && bvh.IndexCount == data.Indices.Count)
                return bvh;
            bvh = new MeshBvh(data);
            Cache.AddOrUpdate(data, bvh);
            return bvh;
        }
    }

    /// <summary>Drops the cached hierarchy after the positions of <paramref name="data"/> changed without changing its counts.</summary>
    public static void Invalidate(MeshData data)
    {
        lock (Cache) Cache.Remove(data);
    }

    /// <summary>Nearest triangle hit within <paramref name="maxT"/>, in the units of the ray's direction.</summary>
    /// <param name="triangle">Index of the triangle in the source index list (the first index is <c>3 * triangle</c>).</param>
    /// <param name="u">Weight of the triangle's second vertex.</param>
    /// <param name="v">Weight of the third vertex.</param>
    public bool Raycast(in Ray ray, float maxT, bool cullBackFaces, out int triangle, out float t, out float u, out float v)
    {
        triangle = -1;
        t = maxT;
        u = v = 0;
        if (_nodes.Length == 0) return false;

        var inverse = new Vector3(Invert(ray.Direction.X), Invert(ray.Direction.Y), Invert(ray.Direction.Z));
        Span<int> stack = stackalloc int[StackSize];
        Span<float> entries = stackalloc float[StackSize];
        var depth = 0;
        var node = 0;
        var best = maxT;
        var bestIndex = -1;
        float bestU = 0, bestV = 0;
        if (!HitBox(in _nodes[0], ray.Origin, inverse, best, out _)) return false;

        while (true)
        {
            ref readonly var n = ref _nodes[node];
            if (n.Count > 0)
            {
                for (var i = n.Offset; i < n.Offset + n.Count; i++)
                {
                    ref readonly var tri = ref _triangles[i];
                    if (ray.Intersects(tri.A, tri.B, tri.C, cullBackFaces, out var hitT, out var hitU, out var hitV) && hitT < best)
                    {
                        best = hitT;
                        bestIndex = i;
                        bestU = hitU;
                        bestV = hitV;
                    }
                }
            }
            else
            {
                var left = node + 1;
                var right = n.Offset;
                var hitLeft = HitBox(in _nodes[left], ray.Origin, inverse, best, out var enterLeft);
                var hitRight = HitBox(in _nodes[right], ray.Origin, inverse, best, out var enterRight);
                if (hitLeft && hitRight)
                {
                    var leftFirst = enterLeft <= enterRight;
                    node = leftFirst ? left : right;
                    stack[depth] = leftFirst ? right : left;
                    entries[depth++] = leftFirst ? enterRight : enterLeft;
                    continue;
                }
                if (hitLeft || hitRight)
                {
                    node = hitLeft ? left : right;
                    continue;
                }
            }

            // Pop the next node that can still beat the best hit.
            node = -1;
            while (depth > 0)
            {
                depth--;
                if (entries[depth] < best)
                {
                    node = stack[depth];
                    break;
                }
            }
            if (node < 0) break;
        }

        if (bestIndex < 0) return false;
        triangle = _ids[bestIndex];
        t = best;
        u = bestU;
        v = bestV;
        return true;
    }

    /// <summary>The same query by testing every triangle; the reference the hierarchy is checked against.</summary>
    public bool RaycastBruteForce(in Ray ray, float maxT, bool cullBackFaces, out int triangle, out float t, out float u, out float v)
    {
        triangle = -1;
        t = maxT;
        u = v = 0;
        var best = maxT;
        for (var i = 0; i < _triangles.Length; i++)
        {
            ref readonly var tri = ref _triangles[i];
            if (!ray.Intersects(tri.A, tri.B, tri.C, cullBackFaces, out var hitT, out var hitU, out var hitV) || hitT >= best) continue;
            best = hitT;
            triangle = _ids[i];
            u = hitU;
            v = hitV;
        }
        t = best;
        return triangle >= 0;
    }

    /// <summary>Whether any triangle lies within <paramref name="maxT"/>; stops at the first one found.</summary>
    public bool RaycastAny(in Ray ray, float maxT, bool cullBackFaces)
    {
        if (_nodes.Length == 0) return false;
        var inverse = new Vector3(Invert(ray.Direction.X), Invert(ray.Direction.Y), Invert(ray.Direction.Z));
        Span<int> stack = stackalloc int[StackSize];
        var depth = 0;
        stack[depth++] = 0;
        while (depth > 0)
        {
            var index = stack[--depth];
            ref readonly var n = ref _nodes[index];
            if (!HitBox(in n, ray.Origin, inverse, maxT, out _)) continue;
            if (n.Count > 0)
            {
                for (var i = n.Offset; i < n.Offset + n.Count; i++)
                {
                    ref readonly var tri = ref _triangles[i];
                    if (ray.Intersects(tri.A, tri.B, tri.C, cullBackFaces, out var hitT, out _, out _) && hitT <= maxT) return true;
                }
            }
            else
            {
                stack[depth++] = n.Offset;
                stack[depth++] = index + 1;
            }
        }
        return false;
    }

    private static float Invert(float d) => 1f / (MathF.Abs(d) < 1e-20f ? (d < 0 ? -1e-20f : 1e-20f) : d);

    private static bool HitBox(in Node node, Vector3 origin, Vector3 inverse, float maxT, out float enter)
    {
        var t0 = (node.Min - origin) * inverse;
        var t1 = (node.Max - origin) * inverse;
        var near = Vector3.Min(t0, t1);
        var far = Vector3.Max(t0, t1);
        enter = MathF.Max(0, MathF.Max(near.X, MathF.Max(near.Y, near.Z)));
        var leave = MathF.Min(maxT, MathF.Min(far.X, MathF.Min(far.Y, far.Z)));
        return enter <= leave;
    }

    private static int Build(List<Node> nodes, int[] order, int start, int end, Aabb[] bounds, Vector3[] centroids, int depth)
    {
        var index = nodes.Count;
        nodes.Add(default);

        var box = Aabb.Empty;
        var centroidBox = Aabb.Empty;
        for (var i = start; i < end; i++)
        {
            box = box.Encapsulate(bounds[order[i]]);
            centroidBox = centroidBox.Encapsulate(centroids[order[i]]);
        }
        var count = end - start;
        var node = new Node { Min = box.Min, Max = box.Max };

        var extent = centroidBox.Size;
        var axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
        if (count <= 2 || depth >= MaxDepth || extent[axis] <= 0)
        {
            nodes[index] = MakeLeaf(node, start, count);
            return index;
        }

        Span<Aabb> binBounds = stackalloc Aabb[Bins];
        Span<int> binCounts = stackalloc int[Bins];
        binBounds.Fill(Aabb.Empty);
        var scale = Bins / extent[axis];
        for (var i = start; i < end; i++)
        {
            var bin = Math.Min(Bins - 1, (int)((centroids[order[i]][axis] - centroidBox.Min[axis]) * scale));
            binCounts[bin]++;
            binBounds[bin] = binBounds[bin].Encapsulate(bounds[order[i]]);
        }

        // Sweep from the right to know the cost of every split plane, then from the left to pick the cheapest.
        Span<float> rightArea = stackalloc float[Bins - 1];
        Span<int> rightCount = stackalloc int[Bins - 1];
        var accumulated = Aabb.Empty;
        var counted = 0;
        for (var i = Bins - 1; i > 0; i--)
        {
            accumulated = accumulated.Encapsulate(binBounds[i]);
            counted += binCounts[i];
            rightArea[i - 1] = accumulated.SurfaceArea;
            rightCount[i - 1] = counted;
        }
        accumulated = Aabb.Empty;
        counted = 0;
        var bestCost = float.PositiveInfinity;
        var bestSplit = -1;
        for (var i = 0; i < Bins - 1; i++)
        {
            accumulated = accumulated.Encapsulate(binBounds[i]);
            counted += binCounts[i];
            if (counted == 0 || rightCount[i] == 0) continue;
            var cost = accumulated.SurfaceArea * counted + rightArea[i] * rightCount[i];
            if (cost < bestCost)
            {
                bestCost = cost;
                bestSplit = i;
            }
        }

        // A traversal step costs about half a triangle test; keep a small group together when splitting does not pay.
        var splitCost = 0.5f + bestCost / MathF.Max(box.SurfaceArea, 1e-20f);
        if (bestSplit < 0 || (count <= MaxLeafTriangles && splitCost >= count))
        {
            nodes[index] = MakeLeaf(node, start, count);
            return index;
        }

        var minAxis = centroidBox.Min[axis];
        var middle = Partition(order, start, end, id => Math.Min(Bins - 1, (int)((centroids[id][axis] - minAxis) * scale)) <= bestSplit);
        if (middle == start || middle == end)
        {
            var a = axis;
            Array.Sort(order, start, count, Comparer<int>.Create((x, y) => centroids[x][a].CompareTo(centroids[y][a])));
            middle = start + count / 2;
        }

        Build(nodes, order, start, middle, bounds, centroids, depth + 1);
        node.Offset = Build(nodes, order, middle, end, bounds, centroids, depth + 1);
        node.Count = 0;
        nodes[index] = node;
        return index;
    }

    private static Node MakeLeaf(Node node, int start, int count)
    {
        node.Offset = start;
        node.Count = count;
        return node;
    }

    private static int Partition(int[] order, int start, int end, Func<int, bool> goesLeft)
    {
        var i = start;
        var j = end - 1;
        while (i <= j)
        {
            if (goesLeft(order[i])) i++;
            else
            {
                (order[i], order[j]) = (order[j], order[i]);
                j--;
            }
        }
        return i;
    }
}
