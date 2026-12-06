namespace Vultured.Ecs;

/// <summary>
/// Entities and their components. Component types may be structs or classes. Structural changes
/// (creating an entity is exempt) throw while a query is being iterated; use a
/// <see cref="CommandBuffer"/> to defer them until the loop has finished.
/// </summary>
public sealed class World
{
    private readonly List<int> _generations = [];
    private readonly Stack<int> _free = new();
    private IComponentStore?[] _stores = new IComponentStore?[8];
    private int _iterating;

    public int EntityCount { get; private set; }

    internal void BeginIteration() => _iterating++;
    internal void EndIteration() => _iterating--;

    public Entity Create()
    {
        EntityCount++;
        if (_free.TryPop(out var index)) return new Entity(index, _generations[index]);
        _generations.Add(1);
        return new Entity(_generations.Count - 1, 1);
    }

    public bool IsAlive(Entity entity) =>
        (uint)entity.Index < (uint)_generations.Count && _generations[entity.Index] == entity.Generation;

    public void Destroy(Entity entity)
    {
        ThrowIfStale(entity);
        ThrowIfIterating(nameof(Destroy));
        foreach (var store in _stores) store?.Remove(entity.Index);
        _generations[entity.Index]++;
        _free.Push(entity.Index);
        EntityCount--;
    }

    /// <summary>Adds the component, or overwrites it when the entity already has one.</summary>
    public ref T Add<T>(Entity entity, in T component)
    {
        ThrowIfStale(entity);
        var store = GetOrCreateStore<T>();
        if (!store.Has(entity.Index)) ThrowIfIterating(nameof(Add));
        return ref store.Set(entity.Index, component);
    }

    public bool Remove<T>(Entity entity)
    {
        ThrowIfStale(entity);
        var store = FindStore<T>();
        if (store is null || !store.Has(entity.Index)) return false;
        ThrowIfIterating(nameof(Remove));
        store.Remove(entity.Index);
        return true;
    }

    public bool Has<T>(Entity entity) =>
        IsAlive(entity) && FindStore<T>() is { } store && store.Has(entity.Index);

    /// <summary>Reference to the stored component. Valid until the next structural change.</summary>
    public ref T Get<T>(Entity entity)
    {
        ThrowIfStale(entity);
        var store = FindStore<T>();
        if (store is null || !store.Has(entity.Index))
            throw new KeyNotFoundException($"{entity} has no {typeof(T).Name} component.");
        return ref store.Get(entity.Index);
    }

    public bool TryGet<T>(Entity entity, out T value)
    {
        if (Has<T>(entity))
        {
            value = FindStore<T>()!.Get(entity.Index);
            return true;
        }

        value = default!;
        return false;
    }

    public Query<T1> Query<T1>() => new(this);
    public Query<T1, T2> Query<T1, T2>() => new(this);
    public Query<T1, T2, T3> Query<T1, T2, T3>() => new(this);

    internal ComponentStore<T>? FindStore<T>()
    {
        var id = ComponentType<T>.Id;
        return id < _stores.Length ? (ComponentStore<T>?)_stores[id] : null;
    }

    internal Entity EntityAt(int index) => new(index, _generations[index]);

    private ComponentStore<T> GetOrCreateStore<T>()
    {
        var id = ComponentType<T>.Id;
        if (id >= _stores.Length) Array.Resize(ref _stores, Math.Max(id + 1, _stores.Length * 2));
        return (ComponentStore<T>)(_stores[id] ??= new ComponentStore<T>());
    }

    private void ThrowIfStale(Entity entity)
    {
        if (!IsAlive(entity)) throw new InvalidOperationException($"{entity} is stale or was never created.");
    }

    private void ThrowIfIterating(string operation)
    {
        if (_iterating > 0)
            throw new InvalidOperationException(
                $"World.{operation} changes entity structure during query iteration; record it in a CommandBuffer instead.");
    }
}
