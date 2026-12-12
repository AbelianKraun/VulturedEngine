namespace Vultured;

/// <summary>
/// Up to <see cref="MaxRects"/> changed rectangles of an image awaiting upload. A rectangle that touches or overlaps a
/// pending one merges with it; past the limit the two whose union wastes the fewest texels merge, so stamps far apart
/// upload as small separate rectangles instead of one that spans the image.
/// </summary>
internal sealed class DirtyRegion
{
    internal const int MaxRects = 4;
    private readonly List<TexelRect> _rects = [];

    public IReadOnlyList<TexelRect> Rects => _rects;
    public bool IsEmpty => _rects.Count == 0;

    public void Add(TexelRect rect)
    {
        if (rect.IsEmpty) return;
        for (var i = 0; i < _rects.Count; i++)
        {
            if (!Touches(_rects[i], rect)) continue;
            rect = rect.Union(_rects[i]);
            _rects.RemoveAt(i);
            i = -1; // The grown rectangle may now touch another.
        }
        _rects.Add(rect);
        while (_rects.Count > MaxRects)
        {
            var (best, a, b) = (long.MaxValue, 0, 1);
            for (var i = 0; i < _rects.Count; i++)
            for (var j = i + 1; j < _rects.Count; j++)
            {
                var waste = Area(_rects[i].Union(_rects[j])) - Area(_rects[i]) - Area(_rects[j]);
                if (waste < best) (best, a, b) = (waste, i, j);
            }
            var merged = _rects[a].Union(_rects[b]);
            _rects.RemoveAt(b);
            _rects[a] = merged;
        }
    }

    public void Clear() => _rects.Clear();

    private static long Area(TexelRect r) => (long)r.Width * r.Height;

    private static bool Touches(TexelRect a, TexelRect b) =>
        a.X <= b.X + b.Width && b.X <= a.X + a.Width && a.Y <= b.Y + b.Height && b.Y <= a.Y + a.Height;
}
