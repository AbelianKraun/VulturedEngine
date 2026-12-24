namespace Vultured;

/// <summary>
/// Things that are costly to make and to keep, such as render targets of one size: at most <paramref name="most"/> of them, and
/// none that <paramref name="frames"/> frames went by without. Those of the current frame stay, however many there are.
/// </summary>
internal sealed class RecentlyUsed<TKey, T>(int most, int frames, Action<T> release) where TKey : notnull
{
    private readonly Dictionary<TKey, (T Value, long Frame)> _items = [];
    private long _frame;

    public int Count => _items.Count;

    public void BeginFrame()
    {
        _frame++;
        foreach (var (key, item) in _items)
            if (_frame - item.Frame > frames) Drop(key);
    }

    public T Get(TKey key, Func<TKey, T> create)
    {
        if (!_items.TryGetValue(key, out var item))
        {
            while (_items.Count >= most)
            {
                var oldest = _items.MinBy(static pair => pair.Value.Frame);
                if (oldest.Value.Frame == _frame) break;
                Drop(oldest.Key);
            }
            item.Value = create(key);
        }
        _items[key] = (item.Value, _frame);
        return item.Value;
    }

    public void Clear()
    {
        foreach (var key in _items.Keys) Drop(key);
    }

    private void Drop(TKey key)
    {
        if (_items.Remove(key, out var item)) release(item.Value);
    }
}
