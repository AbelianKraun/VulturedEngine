namespace Vultured.Ecs;

// Queries walk the densely packed owners of the first component's store and filter on the
// others. Enumerating takes a structural lock on the world until the enumerator is disposed
// (foreach does so, even on break or exceptions). Read and write components with World.Get.

public readonly struct Query<T1>(World world)
{
    public Enumerator GetEnumerator() => new(world);

    public struct Enumerator : IDisposable
    {
        private readonly World _world;
        private readonly ComponentStore<T1>? _a;
        private readonly int _count;
        private int _i;

        internal Enumerator(World world)
        {
            _world = world;
            _a = world.FindStore<T1>();
            _i = -1;
            _count = _a?.Count ?? 0;
            world.BeginIteration();
        }

        public readonly Entity Current => _world.EntityAt(_a!.Owners[_i]);
        public bool MoveNext() => ++_i < _count;
        public readonly void Dispose() => _world.EndIteration();
    }
}

public readonly struct Query<T1, T2>(World world)
{
    public Enumerator GetEnumerator() => new(world);

    public struct Enumerator : IDisposable
    {
        private readonly World _world;
        private readonly ComponentStore<T1>? _a;
        private readonly ComponentStore<T2>? _b;
        private readonly int _count;
        private int _i;

        internal Enumerator(World world)
        {
            _world = world;
            _a = world.FindStore<T1>();
            _b = world.FindStore<T2>();
            _i = -1;
            _count = _a is null || _b is null ? 0 : _a.Count;
            world.BeginIteration();
        }

        public readonly Entity Current => _world.EntityAt(_a!.Owners[_i]);

        public bool MoveNext()
        {
            while (++_i < _count)
                if (_b!.Has(_a!.Owners[_i])) return true;
            return false;
        }

        public readonly void Dispose() => _world.EndIteration();
    }
}

public readonly struct Query<T1, T2, T3>(World world)
{
    public Enumerator GetEnumerator() => new(world);

    public struct Enumerator : IDisposable
    {
        private readonly World _world;
        private readonly ComponentStore<T1>? _a;
        private readonly ComponentStore<T2>? _b;
        private readonly ComponentStore<T3>? _c;
        private readonly int _count;
        private int _i;

        internal Enumerator(World world)
        {
            _world = world;
            _a = world.FindStore<T1>();
            _b = world.FindStore<T2>();
            _c = world.FindStore<T3>();
            _i = -1;
            _count = _a is null || _b is null || _c is null ? 0 : _a.Count;
            world.BeginIteration();
        }

        public readonly Entity Current => _world.EntityAt(_a!.Owners[_i]);

        public bool MoveNext()
        {
            while (++_i < _count)
            {
                var owner = _a!.Owners[_i];
                if (_b!.Has(owner) && _c!.Has(owner)) return true;
            }
            return false;
        }

        public readonly void Dispose() => _world.EndIteration();
    }
}
