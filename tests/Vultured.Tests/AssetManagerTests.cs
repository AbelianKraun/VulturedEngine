namespace Vultured.Tests;

public class AssetManagerTests
{
    private sealed class FakeAsset(string key) : IDisposable
    {
        public string Key { get; } = key;
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    private sealed class Loads
    {
        public List<string> Keys { get; } = [];
    }

    private static RefCountedCache<string, FakeAsset> NewCache(Loads loads) =>
        new(key => { loads.Keys.Add(key); return new FakeAsset(key); }, asset => asset.Dispose());

    [Fact]
    public void Same_key_loads_once_and_shares_the_asset()
    {
        var loads = new Loads();
        var cache = NewCache(loads);

        using var a = cache.Acquire("x");
        using var b = cache.Acquire("x");

        Assert.Same(a.Asset, b.Asset);
        Assert.Equal(["x"], loads.Keys);
        Assert.Equal(2, cache.ReferenceCount("x"));
    }

    [Fact]
    public void Asset_is_freed_only_when_the_last_handle_is_released()
    {
        var cache = NewCache(new Loads());
        var a = cache.Acquire("x");
        var b = cache.Acquire("x");
        var asset = a.Asset;

        a.Dispose();
        Assert.False(asset.Disposed);
        Assert.Equal(1, cache.ReferenceCount("x"));

        b.Dispose();
        Assert.True(asset.Disposed);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void Disposing_a_handle_twice_releases_once()
    {
        var cache = NewCache(new Loads());
        var a = cache.Acquire("x");
        using var b = cache.Acquire("x");

        a.Dispose();
        a.Dispose();

        Assert.False(b.Asset.Disposed);
        Assert.Equal(1, cache.ReferenceCount("x"));
    }

    [Fact]
    public void Acquiring_after_the_count_hit_zero_loads_again()
    {
        var loads = new Loads();
        var cache = NewCache(loads);
        var first = cache.Acquire("x");
        var firstAsset = first.Asset;
        first.Dispose();

        using var second = cache.Acquire("x");

        Assert.NotSame(firstAsset, second.Asset);
        Assert.False(second.Asset.Disposed);
        Assert.Equal(["x", "x"], loads.Keys);
    }

    [Fact]
    public void Failed_load_caches_nothing()
    {
        var attempts = 0;
        var cache = new RefCountedCache<string, FakeAsset>(
            key => ++attempts == 1 ? throw new FileNotFoundException(key) : new FakeAsset(key), a => a.Dispose());

        Assert.Throws<FileNotFoundException>(() => cache.Acquire("x"));
        Assert.Equal(0, cache.Count);

        using var handle = cache.Acquire("x");
        Assert.Equal(1, cache.ReferenceCount("x"));
    }

    [Fact]
    public void Clear_frees_everything_and_later_handle_disposal_is_harmless()
    {
        var cache = NewCache(new Loads());
        var handle = cache.Acquire("x");
        var other = cache.Acquire("y");

        cache.Clear();

        Assert.True(handle.Asset.Disposed);
        Assert.True(other.Asset.Disposed);
        handle.Dispose();
        Assert.Equal(0, cache.Count);
    }

    // The manager itself, with models that hold no GPU content.
    private static (AssetManager Manager, Loads Loads) NewManager()
    {
        var loads = new Loads();
        var manager = new AssetManager(
            path =>
            {
                loads.Keys.Add(path);
                return path.Contains("missing") ? throw new FileNotFoundException(path) : Model.Empty(Path.GetFileName(path));
            },
            _ => throw new NotSupportedException("no GPU in tests"));
        return (manager, loads);
    }

    [Fact]
    public void Path_spellings_share_one_model()
    {
        var (manager, loads) = NewManager();
        var dir = Path.GetTempPath();
        var plain = Path.Combine(dir, "a", "model.gltf");
        var detour = Path.Combine(dir, "a", "..", "a", "model.gltf");

        using var first = manager.AcquireModel(plain);
        using var second = manager.AcquireModel(detour);

        Assert.Same(first.Asset, second.Asset);
        Assert.Single(loads.Keys);
        Assert.Equal(2, manager.ModelReferences(plain));
        Assert.Equal(1, manager.LoadedModels);
    }

    [Fact]
    public void Releasing_all_handles_unloads_the_model()
    {
        var (manager, _) = NewManager();
        var path = Path.Combine(Path.GetTempPath(), "model.gltf");
        var a = manager.AcquireModel(path);
        var b = manager.AcquireModel(path);

        a.Dispose();
        Assert.Equal(1, manager.LoadedModels);
        b.Dispose();
        Assert.Equal(0, manager.LoadedModels);
    }

    [Fact]
    public void Resolver_loads_the_model_once_and_keeps_it_until_disposed()
    {
        var (manager, loads) = NewManager();
        var path = Path.Combine(Path.GetTempPath(), "model.gltf");

        // Empty models have no meshes or materials, so lookups give null but still load the file.
        Assert.Null(manager.ResolveMesh(path));
        Assert.Null(manager.ResolveMaterial(path + "#Tip"));
        Assert.Null(manager.ResolveMesh(path + "#Tip"));

        Assert.Single(loads.Keys);
        Assert.Equal(1, manager.LoadedModels);
        Assert.Equal(1, manager.ModelReferences(path));

        manager.Dispose();
        Assert.Equal(0, manager.LoadedModels);
    }

    [Fact]
    public void Resolver_returns_null_for_a_missing_file()
    {
        var (manager, _) = NewManager();

        Assert.Null(manager.ResolveMesh(Path.Combine(Path.GetTempPath(), "missing.gltf#Tip")));
        Assert.Equal(0, manager.LoadedModels);
    }

    [Fact]
    public void Resolver_plugs_into_the_scene_serializer()
    {
        var (manager, loads) = NewManager();
        var path = Path.Combine(Path.GetTempPath(), "model.gltf");
        var scene = new Scene();
        scene.Root.Add(new Node("Prop") { Components = new() { MeshRenderer = new() { Mesh = path + "#Body", Material = path } } });
        var json = SceneSerializer.Save(scene);

        var loaded = SceneSerializer.Load(json, manager.ResolveMesh, manager.ResolveMaterial);

        Assert.Equal(path + "#Body", loaded.Root.Children[0].Components!.MeshRenderer!.Mesh);
        Assert.Single(loads.Keys);
    }
}
