using System.Numerics;

namespace Vultured;

/// <summary>
/// The runtime half of the Tilemap component: reads and changes tiles while the game runs. Every change replaces the
/// component's settings, so undo, save games and copies see it, and only the chunks it touched are built again.
/// </summary>
public sealed class Tilemap
{
    private readonly Node _node;
    private Scene? _scene;
    private Tileset? _assigned, _asset;
    private string? _assetKey;
    private Func<string, Tileset?>? _tilesetResolver;
    private Func<string, bool, Texture?>? _textureResolver;
    private Texture? _assetTexture, _assetNormal;
    private string? _textureKey, _normalKey;
    private Tileset? _imagesOf;
    private SpriteSheet? _sheet;
    private TileImages? _images;
    private TileLayerMesh[] _layers = [];
    private readonly HashSet<string> _warned = [];

    internal Tilemap(Node node) => _node = node;

    internal Node Node => _node;

    /// <summary>The component's settings. Assigning them is the same as replacing <see cref="NodeComponents.Tilemap"/>.</summary>
    public TilemapSettings Settings
    {
        get => _node.Components?.Tilemap ?? throw new InvalidOperationException($"Node '{_node.Name}' has no Tilemap component.");
        set => _node.Components = (_node.Components ?? new()) with { Tilemap = value ?? throw new ArgumentNullException(nameof(value)) };
    }

    /// <summary>
    /// The tileset in use: the one a script assigned, or the asset the settings name. Assign one made in code to use it
    /// instead of the asset, and null to go back to the asset. It is never saved with the scene.
    /// </summary>
    public Tileset? Tileset
    {
        get => _assigned ?? ResolveTileset();
        set
        {
            value?.Validate();
            _assigned = value;
        }
    }

    /// <summary>A texture the script owns, such as an <c>App.CreateDynamicTexture</c>. It overrides the tileset's texture while set.</summary>
    public Texture? Texture { get; set; }
    /// <summary>A normal map the script owns. It overrides the tileset's while set.</summary>
    public Texture? NormalMap { get; set; }

    internal Tileset? AssignedTileset => _assigned;
    internal Texture? DrawnTexture { get; private set; }
    internal Texture? DrawnNormal { get; private set; }
    /// <summary>Game time of the scene, which the animated tiles follow.</summary>
    internal double Seconds => _scene?.TileSeconds ?? 0;
    internal ReadOnlySpan<TileLayerMesh> LayerMeshes => _layers;
    /// <summary>The solid tiles for the browser's CPU queries.</summary>
    internal TilemapQueries Queries => field ??= new(this);

    internal Tilemap Bind(Scene scene)
    {
        _scene = scene;
        return this;
    }

    /// <summary>The index of the first layer with a name, or -1.</summary>
    public int LayerIndex(string name) => Array.FindIndex(Settings.Layers, layer => layer.Name == name);

    /// <summary>The ID of the tile at a cell, or 0.</summary>
    public int GetTile(int layer, TileCell cell) => Layer(layer).Tiles[cell];
    public int GetTile(int layer, int x, int y) => GetTile(layer, new(x, y));

    /// <summary>Puts a tile in a cell; 0 empties it. Use <see cref="SetTiles"/> or <see cref="Fill"/> for many cells.</summary>
    public void SetTile(int layer, TileCell cell, int tile) => SetGrid(layer, Layer(layer).Tiles.With(cell, tile));
    public void SetTile(int layer, int x, int y, int tile) => SetTile(layer, new(x, y), tile);

    /// <summary>Changes many cells at once.</summary>
    public void SetTiles(int layer, IEnumerable<(TileCell Cell, int Tile)> tiles) => SetGrid(layer, Layer(layer).Tiles.With(tiles));

    /// <summary>Fills the rectangle between two cells, both included.</summary>
    public void Fill(int layer, TileCell from, TileCell to, int tile) => SetGrid(layer, Layer(layer).Tiles.WithRectangle(from, to, tile));

    /// <summary>
    /// Changes the cell and every cell joined to it by its sides that holds the same tile. It does not leave the rectangle
    /// around the tiles of all layers, so filling an empty outside stops there.
    /// </summary>
    public void FloodFill(int layer, TileCell cell, int tile)
    {
        if (Bounds is { } bounds) SetGrid(layer, Layer(layer).Tiles.WithFlood(cell, tile, bounds.Min, bounds.Max));
    }

    public void Clear(int layer) => SetGrid(layer, TileGrid.Empty);

    /// <summary>Empties every layer.</summary>
    public void Clear() => Settings = Settings with { Layers = [.. Settings.Layers.Select(layer => layer with { Tiles = TileGrid.Empty })] };

    /// <summary>Changes a layer, for example <c>map.EditLayer(1, layer => layer with { Visible = false })</c>.</summary>
    public void EditLayer(int layer, Func<TilemapLayer, TilemapLayer> edit)
    {
        var current = Layer(layer);
        var edited = edit(current);
        if (edited == current) return;
        var layers = Settings.Layers.ToArray();
        layers[layer] = edited;
        var settings = Settings with { Layers = layers };
        settings.Validate();
        Settings = settings;
    }

    /// <summary>Adds a layer after the others and returns its index.</summary>
    public int AddLayer(TilemapLayer layer)
    {
        var settings = Settings with { Layers = [.. Settings.Layers, layer] };
        settings.Validate();
        Settings = settings;
        return settings.Layers.Length - 1;
    }

    public void RemoveLayer(int layer)
    {
        _ = Layer(layer);
        Settings = Settings with { Layers = [.. Settings.Layers[..layer], .. Settings.Layers[(layer + 1)..]] };
    }

    /// <summary>What the tile at a cell is, or null for an empty cell or an ID the tileset does not have.</summary>
    public TileDefinition? GetDefinition(int layer, TileCell cell) => GetTile(layer, cell) is not 0 and var tile ? Tileset?.Find(tile) : null;

    /// <summary>A custom property of the tile at a cell, or null.</summary>
    public string? GetProperty(int layer, TileCell cell, string name) => GetDefinition(layer, cell)?.Property(name);

    /// <summary>The first and the last cell of the rectangle around the tiles of all layers, or null when the map is empty.</summary>
    public (TileCell Min, TileCell Max)? Bounds => Settings.Bounds();

    /// <summary>The cell a point in the world falls in, once dropped onto the map's plane.</summary>
    public TileCell WorldToCell(Vector3 world) =>
        Matrix4x4.Invert(_node.WorldMatrix, out var inverse) ? LocalToCell(Vector3.Transform(world, inverse), Settings.CellSize) : default;

    /// <summary>The centre of a cell in the world.</summary>
    public Vector3 CellToWorld(TileCell cell) =>
        Vector3.Transform(new Vector3((cell.X + 0.5f) * Settings.CellSize.X, (cell.Y + 0.5f) * Settings.CellSize.Y, 0), _node.WorldMatrix);

    internal static TileCell LocalToCell(Vector3 local, Vector2 cellSize) =>
        new((int)MathF.Floor(local.X / cellSize.X), (int)MathF.Floor(local.Y / cellSize.Y));

    /// <summary>The flat box around the tiles in the node's space, or null when the map is empty.</summary>
    internal Aabb? LocalBox => Bounds is not { } bounds ? null
        : new(new(new Vector2(bounds.Min.X, bounds.Min.Y) * Settings.CellSize, 0), new(new Vector2(bounds.Max.X + 1, bounds.Max.Y + 1) * Settings.CellSize, 0));

    private TilemapLayer Layer(int index) => index >= 0 && index < Settings.Layers.Length ? Settings.Layers[index]
        : throw new ArgumentOutOfRangeException(nameof(index), $"The tilemap '{_node.Name}' has {Settings.Layers.Length} layers, numbered from 0.");

    private void SetGrid(int index, TileGrid tiles)
    {
        if (ReferenceEquals(Layer(index).Tiles, tiles)) return;
        var layers = Settings.Layers.ToArray();
        layers[index] = layers[index] with { Tiles = tiles };
        Settings = Settings with { Layers = layers };
    }

    /// <summary>Brings textures and tile images up to date with the settings. False when there is nothing to draw.</summary>
    internal bool Refresh(Scene scene)
    {
        Bind(scene);
        if (_node.Components?.Tilemap is not { Enabled: true, Layers.Length: > 0 } settings || Tileset is not { } tileset) return false;
        var resolver = scene.ResolveSceneTexture;
        var rebind = !ReferenceEquals(resolver, _textureResolver);
        _textureResolver = resolver;
        if (rebind || tileset.Texture != _textureKey || _assetTexture is { IsDisposed: true })
            _assetTexture = Load(_textureKey = tileset.Texture, key => resolver?.Invoke(key, false));
        if (rebind || tileset.NormalMap != _normalKey || _assetNormal is { IsDisposed: true })
            _assetNormal = Load(_normalKey = tileset.NormalMap, key => resolver?.Invoke(key, true));
        var texture = Texture is { IsDisposed: false } assigned ? assigned : _assetTexture;
        DrawnNormal = NormalMap is { IsDisposed: false } normal ? normal : _assetNormal;
        if (texture is null && tileset.Texture is { Length: > 0 })
        {
            Warn($"The tilemap '{_node.Name}' has no image '{tileset.Texture}'.");
            return false;
        }
        if (_images is null || !ReferenceEquals(tileset, _imagesOf) || !ReferenceEquals(texture, DrawnTexture) || !ReferenceEquals(texture?.Sprites, _sheet))
        {
            (_imagesOf, DrawnTexture, _sheet) = (tileset, texture, texture?.Sprites);
            _images = new(tileset, texture, region => Warn($"A tile of the tilemap '{_node.Name}' shows its whole texture: there is no region '{region}' in it."));
        }
        if (_layers.Length != settings.Layers.Length)
            _layers = [.. settings.Layers.Select((_, index) => index < _layers.Length ? _layers[index] : new TileLayerMesh())];
        for (var index = 0; index < _layers.Length; index++) _layers[index].Update(settings.Layers[index].Tiles, _images, settings.CellSize, settings.Seed);
        return true;
    }

    private Tileset? ResolveTileset()
    {
        var (key, resolver) = (_node.Components?.Tilemap?.Tileset, _scene?.ResolveTileset);
        if (resolver is null || key is not { Length: > 0 })
        {
            (_assetKey, _asset) = (null, null);
            return null;
        }
        if (key == _assetKey && ReferenceEquals(resolver, _tilesetResolver)) return _asset;
        (_assetKey, _tilesetResolver) = (key, resolver);
        _asset = Load(key, resolver);
        if (_asset is null) Warn($"The tilemap '{_node.Name}' has no tileset '{key}'.");
        return _asset;
    }

    /// <summary>Loads an asset once. One that does not load leaves the map without it instead of stopping the game.</summary>
    private T? Load<T>(string? key, Func<string, T?> resolve) where T : class
    {
        if (key is not { Length: > 0 }) return null;
        try { return resolve(key); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Warn($"The tilemap '{_node.Name}' cannot load '{key}': {error.Message}");
            return null;
        }
    }

    private void Warn(string message)
    {
        if (_warned.Add(message)) Log.Write(LogLevel.Warning, message, new(LogTopic.Game, _node));
    }
}

/// <summary>A visible layer of the frame's tilemaps, as <see cref="Scene"/> collects it for every view.</summary>
internal readonly record struct TilemapItem(Tilemap Map, TileLayerMesh Mesh, TilemapLayer Settings, Matrix4x4 World, uint LayerMask, int Layer);
