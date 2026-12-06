namespace Vultured;

/// <summary>
/// Hands out a fixed number of GPU array layers to keys (textures). A key keeps its layer while lights use it; when all
/// layers are taken, a new key gets the one used longest ago, as long as nothing used it in the current frame.
/// </summary>
internal sealed class LayerCache<TKey>(int capacity) where TKey : class
{
    private readonly Dictionary<TKey, int> _layers = new(ReferenceEqualityComparer.Instance);
    private readonly TKey?[] _owners = new TKey?[capacity];
    private readonly long[] _lastUsed = new long[capacity];
    private long _frame;

    /// <summary>Starts a new frame: layers used only in earlier frames may now be handed to other keys.</summary>
    public void BeginFrame() => _frame++;

    /// <summary>
    /// The key's layer, with <paramref name="assigned"/> true when it was just given out and needs its contents uploaded.
    /// -1 when every layer is in use this frame.
    /// </summary>
    public int Acquire(TKey key, out bool assigned)
    {
        assigned = false;
        if (_layers.TryGetValue(key, out var layer))
        {
            _lastUsed[layer] = _frame;
            return layer;
        }

        layer = Array.IndexOf(_owners, null);
        if (layer < 0)
        {
            for (var i = 0; i < _owners.Length; i++)
                if (_lastUsed[i] < _frame && (layer < 0 || _lastUsed[i] < _lastUsed[layer]))
                    layer = i;
            if (layer < 0) return -1;
            _layers.Remove(_owners[layer]!);
        }

        _owners[layer] = key;
        _layers[key] = layer;
        _lastUsed[layer] = _frame;
        assigned = true;
        return layer;
    }
}
