namespace Vultured;

/// <summary>The transparent meshes one view draws, split by how they blend.</summary>
internal sealed class TransparentDraws
{
    private readonly List<(float DistanceSquared, RenderItem Item)> _byDistance = [];

    /// <summary>Blended one over the other in this order, the farthest first.</summary>
    internal List<RenderItem> Sorted { get; } = [];

    /// <summary>Averaged per pixel after <see cref="Sorted"/>, in any order.</summary>
    internal List<RenderItem> Weighted { get; } = [];

    internal int Count => _byDistance.Count + Weighted.Count;

    internal void Clear()
    {
        _byDistance.Clear();
        Sorted.Clear();
        Weighted.Clear();
    }

    /// <param name="refracts">
    /// Whether the surface shows a copy of the opaque scene. It hides what is behind it, which an average cannot, so it
    /// keeps its place among the sorted ones.
    /// </param>
    internal void Add(in RenderItem item, float distanceSquared, bool weighted, bool refracts)
    {
        if (weighted && !refracts) Weighted.Add(item);
        else _byDistance.Add((distanceSquared, item));
    }

    internal void Sort()
    {
        _byDistance.Sort(static (a, b) => b.DistanceSquared.CompareTo(a.DistanceSquared));
        foreach (var (_, item) in _byDistance) Sorted.Add(item);
    }
}
