namespace Vultured;

/// <summary>
/// The rectangles that changed since somebody last looked. Those that touch become one, and those far from each other stay
/// apart, so that two small edits at the ends of a terrain do not cost what lies between them.
/// </summary>
internal sealed class TexelRegions
{
    private const int Most = 32;
    private readonly List<TexelRect> _regions = [];

    public bool IsEmpty => _regions.Count == 0;

    public void Add(TexelRect rect)
    {
        if (rect.IsEmpty) return;
        for (var index = _regions.FindIndex(Touches); index >= 0; index = _regions.FindIndex(Touches)) Join(index);
        if (_regions.Count == Most)
        {
            var nearest = Enumerable.Range(0, Most).MinBy(index => Area(_regions[index].Union(rect)) - Area(_regions[index]));
            Join(nearest);
            Add(rect);
        }
        else _regions.Add(rect);

        bool Touches(TexelRect other) => other.X <= rect.X + rect.Width && rect.X <= other.X + other.Width && other.Y <= rect.Y + rect.Height && rect.Y <= other.Y + other.Height;

        void Join(int index)
        {
            rect = rect.Union(_regions[index]);
            _regions.RemoveAt(index);
        }

        static long Area(TexelRect of) => (long)of.Width * of.Height;
    }

    public TexelRect[] Take()
    {
        TexelRect[] regions = [.. _regions];
        _regions.Clear();
        return regions;
    }
}
