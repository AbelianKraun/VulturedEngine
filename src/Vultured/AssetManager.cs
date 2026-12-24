namespace Vultured;

/// <summary>
/// One reference to a cached asset. Dispose it to release the reference; the asset is freed when
/// the last handle goes. Disposing twice is harmless.
/// </summary>
public sealed class AssetHandle<T> : IDisposable where T : class
{
    private Action? _release;

    public T Asset { get; }

    internal AssetHandle(T asset, Action release)
    {
        Asset = asset;
        _release = release;
    }

    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}

/// <summary>Loads each key once, counts references, and frees the asset when the count reaches zero.</summary>
internal sealed class RefCountedCache<TKey, T>(Func<TKey, T> load, Action<T> free)
    where TKey : notnull where T : class
{
    private readonly Dictionary<TKey, (T Asset, int Count)> _entries = [];
    private readonly Lock _lock = new();

    public int Count { get { lock (_lock) return _entries.Count; } }

    public int ReferenceCount(TKey key)
    {
        lock (_lock) return _entries.TryGetValue(key, out var entry) ? entry.Count : 0;
    }

    /// <summary>A failed load leaves nothing cached and the exception reaches the caller.</summary>
    public AssetHandle<T> Acquire(TKey key)
    {
        lock (_lock)
        {
            var entry = _entries.TryGetValue(key, out var existing) ? existing : (load(key), 0);
            _entries[key] = (entry.Item1, entry.Item2 + 1);
            return new AssetHandle<T>(entry.Item1, () => Release(key));
        }
    }

    private void Release(TKey key)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(key, out var entry)) return; // Already cleared.
            if (entry.Count > 1)
            {
                _entries[key] = (entry.Asset, entry.Count - 1);
                return;
            }
            _entries.Remove(key);
            free(entry.Asset);
        }
    }

    /// <summary>Frees everything regardless of outstanding handles, which then become no-ops.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            foreach (var (asset, _) in _entries.Values) free(asset);
            _entries.Clear();
        }
    }
}

/// <summary>
/// Shares models and textures by file path. Each <c>Acquire</c> returns a handle; the asset is
/// freed when its last handle is disposed, so dispose handles only after the renderer has stopped
/// using the asset (for example after <see cref="Renderer"/> finished its frames).
/// Also serves as the <see cref="SceneSerializer"/> resolver: <c>SceneSerializer.Load(json,
/// assets.ResolveMesh, assets.ResolveMaterial)</c>, with keys <c>path</c> (first mesh or material
/// in the model) or <c>path#NodeName</c> (that node's mesh or material).
/// </summary>
public sealed class AssetManager : IDisposable
{
#if !VULTURED_BROWSER
    private readonly RefCountedCache<string, Model> _models;
    private readonly RefCountedCache<(string Path, bool Srgb), Texture> _textures;
    private readonly Dictionary<string, AssetHandle<Model>> _resolved = [];
#endif
    private Func<string, NativeAsset> _loadImported = LoadNativeFile;
    private Func<Guid, NativeAsset>? _loadImportedByGuid;
#if !VULTURED_BROWSER
    private RefCountedCache<string, Model>? _importedModels;

    public AssetManager(GraphicsDevice gd, Renderer renderer)
        : this(path => Model.Load(gd, renderer, path),
               key => Texture.FromFile(gd, key.Path, key.Srgb))
    {
    }

    internal AssetManager(Func<string, Model> loadModel, Func<(string Path, bool Srgb), Texture> loadTexture)
    {
        _models = new(loadModel, model => model.Dispose());
        _textures = new(loadTexture, texture => texture.Dispose());
    }

    internal void BindImportedAssets(GraphicsDevice device, Renderer renderer, SceneRuntimeResources resources)
    {
        BindImportedAssets(resources.LoadImported ?? LoadNativeFile, resources.LoadImportedByGuid);
        _importedModels = new(key => Model.Create(device, renderer,
            (key.StartsWith("guid:", StringComparison.Ordinal)
                ? LoadImported(Guid.Parse(key[5..])) : LoadImported(key)) is ModelAsset asset
                ? asset.Model : throw new InvalidDataException($"'{key}' is not a model."), resources.ResolveMaterialAsset), model => model.Dispose());
    }

#endif
    internal void BindImportedAssets(Func<string, NativeAsset> load, Func<Guid, NativeAsset>? loadByGuid)
    {
        _loadImported = load;
        _loadImportedByGuid = loadByGuid;
    }

    /// <summary>Loads CPU asset data from the project or a standalone Vultured asset file.</summary>
    public NativeAsset LoadImported(string path) => _loadImported(path);

    /// <summary>Loads CPU asset data by the GUID stored in its project metadata.</summary>
    public NativeAsset LoadImported(Guid guid) => (_loadImportedByGuid
        ?? throw new InvalidOperationException("No project asset catalog is attached."))(guid);

#if !VULTURED_BROWSER
    /// <summary>Creates or shares a GPU model. Keep the handle alive while any node uses the model's meshes.</summary>
    public AssetHandle<Model> AcquireImportedModel(string path) => ImportedModels.Acquire(path.Replace((char)92, '/'));

    public AssetHandle<Model> AcquireImportedModel(Guid guid) => ImportedModels.Acquire($"guid:{guid:D}");

    private RefCountedCache<string, Model> ImportedModels => _importedModels
        ?? throw new InvalidOperationException("No scene graphics device is attached.");

#endif
    private static NativeAsset LoadNativeFile(string path)
    {
        using var input = File.OpenRead(path);
        return NativeAssetFile.Read(input);
    }

#if !VULTURED_BROWSER
    /// <summary>Number of distinct models currently loaded.</summary>
    public int LoadedModels => _models.Count;

    /// <summary>Number of distinct textures (per colour space) currently loaded.</summary>
    public int LoadedTextures => _textures.Count;

    public AssetHandle<Model> AcquireModel(string path) => _models.Acquire(Normalize(path));

    public AssetHandle<Texture> AcquireTexture(string path, bool srgb = true) => _textures.Acquire((Normalize(path), srgb));

    public int ModelReferences(string path) => _models.ReferenceCount(Normalize(path));

#endif
    /// <summary>Full path with forward slashes; case-insensitive on Windows, so spelling variants share one entry.</summary>
    public static string Normalize(string path)
    {
        var full = Path.GetFullPath(path).Replace('\\', '/');
        return OperatingSystem.IsWindows() ? full.ToLowerInvariant() : full;
    }

#if !VULTURED_BROWSER
    /// <summary>Resolver for <see cref="SceneSerializer.Load"/>. Returns null when the file or node is missing.</summary>
    public Mesh? ResolveMesh(string key) => ResolveNode(key, static n => n.MeshRenderer?.Mesh is not null)?.MeshRenderer!.Mesh;

    /// <summary>Resolver for <see cref="SceneSerializer.Load"/>. Returns null when the file or node is missing.</summary>
    public Material? ResolveMaterial(string key) => ResolveNode(key, static n => n.MeshRenderer?.Material is not null)?.MeshRenderer!.Material;

    private Node? ResolveNode(string key, Func<Node, bool> hasAsset)
    {
        var hash = key.IndexOf('#');
        var path = hash < 0 ? key : key[..hash];
        var model = ResolveModel(path);
        if (model is null) return null;
        if (hash >= 0)
            return model.FindNode(key[(hash + 1)..]) is { } named && hasAsset(named) ? named : null;
        return FirstWith(model.Root, hasAsset);
    }

    // Resolved assets stay alive until the manager is disposed, like the scene that asked for them.
    private Model? ResolveModel(string path)
    {
        var normalized = Normalize(path);
        if (_resolved.TryGetValue(normalized, out var handle)) return handle.Asset;
        try
        {
            handle = _models.Acquire(normalized);
        }
        catch (IOException e)
        {
            Log.Warning($"Cannot resolve '{path}': {e.Message}");
            return null;
        }
        _resolved[normalized] = handle;
        return handle.Asset;
    }

    private static Node? FirstWith(Node node, Func<Node, bool> predicate)
    {
        if (predicate(node)) return node;
        foreach (var child in node.Children)
            if (FirstWith(child, predicate) is { } found) return found;
        return null;
    }

#endif
    /// <summary>Frees every asset, including those with outstanding handles.</summary>
    public void Dispose()
    {
#if !VULTURED_BROWSER
        _resolved.Clear();
        _models.Clear();
        _textures.Clear();
        _importedModels?.Clear();
#endif
    }
}
