namespace Vultured.Ecs;

/// <summary>Process-wide small integer per component type, used to index each world's store table.</summary>
internal static class ComponentType<T>
{
    public static readonly int Id = ComponentTypeRegistry.Next();
}

internal static class ComponentTypeRegistry
{
    private static int _count;
    public static int Next() => Interlocked.Increment(ref _count) - 1;
}

internal interface IComponentStore
{
    void Remove(int entityIndex);
}

/// <summary>
/// Sparse set: <c>_sparse[entityIndex]</c> holds the dense slot plus one (0 = absent), and the
/// dense arrays are packed so iteration walks contiguous memory.
/// </summary>
internal sealed class ComponentStore<T> : IComponentStore
{
    private int[] _sparse = new int[16];
    private int[] _owners = new int[8];
    private T[] _values = new T[8];

    public int Count { get; private set; }

    public ReadOnlySpan<int> Owners => _owners.AsSpan(0, Count);

    public bool Has(int entityIndex) => (uint)entityIndex < (uint)_sparse.Length && _sparse[entityIndex] != 0;

    public ref T Get(int entityIndex) => ref _values[_sparse[entityIndex] - 1];

    public ref T Set(int entityIndex, in T value)
    {
        if (Has(entityIndex))
        {
            ref T existing = ref Get(entityIndex);
            existing = value;
            return ref existing;
        }

        if (entityIndex >= _sparse.Length) Array.Resize(ref _sparse, Math.Max(entityIndex + 1, _sparse.Length * 2));
        if (Count == _owners.Length)
        {
            Array.Resize(ref _owners, Count * 2);
            Array.Resize(ref _values, Count * 2);
        }

        _owners[Count] = entityIndex;
        _values[Count] = value;
        _sparse[entityIndex] = ++Count;
        return ref _values[Count - 1];
    }

    public void Remove(int entityIndex)
    {
        if (!Has(entityIndex)) return;
        var slot = _sparse[entityIndex] - 1;
        var last = Count - 1;
        if (slot != last)
        {
            _owners[slot] = _owners[last];
            _values[slot] = _values[last];
            _sparse[_owners[slot]] = slot + 1;
        }

        _values[last] = default!;
        _sparse[entityIndex] = 0;
        Count--;
    }
}
