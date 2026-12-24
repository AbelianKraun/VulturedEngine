namespace Vultured;

/// <summary>
/// Orders the triangles of an index list so that they reuse recently transformed vertices (Tipsify, Sander et al. 2007).
/// </summary>
internal static class TriangleOrder
{
    /// <summary>The vertex cache the order is made for. GPUs hold more, and an order for a small cache is good for a large one.</summary>
    private const int CacheSize = 16;

    /// <param name="count">The number of vertices the indices refer to.</param>
    public static List<uint> Optimize(IReadOnlyList<uint> indices, int count)
    {
        var live = new int[count];
        foreach (var index in indices) live[index]++;
        var first = new int[count + 1];
        for (var i = 0; i < count; i++) first[i + 1] = first[i] + live[i];
        var faces = new int[indices.Count];
        var filled = new int[count];
        for (var i = 0; i < indices.Count; i++)
        {
            var vertex = indices[i];
            faces[first[vertex] + filled[vertex]++] = i / 3;
        }

        var stamps = new int[count];
        var emitted = new bool[indices.Count / 3];
        var ordered = new List<uint>(indices.Count);
        var recent = new Stack<uint>();
        var candidates = new List<uint>();
        var time = CacheSize + 1;
        var cursor = 0;
        for (var fan = count > 0 ? 0 : -1; fan >= 0; fan = Next())
        {
            candidates.Clear();
            for (var i = first[fan]; i < first[fan + 1]; i++)
            {
                var face = faces[i];
                if (emitted[face]) continue;
                emitted[face] = true;
                for (var corner = 0; corner < 3; corner++)
                {
                    var vertex = indices[face * 3 + corner];
                    ordered.Add(vertex);
                    recent.Push(vertex);
                    candidates.Add(vertex);
                    live[vertex]--;
                    if (time - stamps[vertex] > CacheSize) stamps[vertex] = time++;
                }
            }
        }
        return ordered;

        // The candidate that stays in the cache longest while its fan is drawn, or the last vertex with triangles left.
        int Next()
        {
            var (best, priority) = (-1, -1);
            foreach (var vertex in candidates)
            {
                if (live[vertex] == 0) continue;
                var age = time - stamps[vertex];
                var value = age + 2 * live[vertex] <= CacheSize ? age : 0;
                if (value > priority) (best, priority) = ((int)vertex, value);
            }
            if (best >= 0) return best;
            while (recent.TryPop(out var vertex))
                if (live[vertex] > 0) return (int)vertex;
            for (; cursor < count; cursor++)
                if (live[cursor] > 0) return cursor;
            return -1;
        }
    }
}
