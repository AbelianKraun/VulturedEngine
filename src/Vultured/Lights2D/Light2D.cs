using System.Numerics;

namespace Vultured;

/// <summary>Some of the sorting layers, by their position in the list.</summary>
internal readonly record struct SortingLayerSet(UInt128 Low, UInt128 High)
{
    public static readonly SortingLayerSet All = new(UInt128.MaxValue, UInt128.MaxValue);

    public bool Contains(int layer) => (layer < 128 ? Low >> layer & 1 : High >> (layer - 128) & 1) != 0;

    /// <summary>The layers of the list that <paramref name="names"/> holds; null is every layer. Unknown names are left out.</summary>
    public static SortingLayerSet Of(string[]? names, SortingLayers layers)
    {
        if (names is null) return All;
        var (low, high) = (UInt128.Zero, UInt128.Zero);
        foreach (var name in names)
        {
            if (name is null || !layers.Contains(name)) continue;
            var index = layers.IndexOf(name);
            if (index < 128) low |= UInt128.One << index;
            else high |= UInt128.One << (index - 128);
        }
        return new(low, high);
    }
}

/// <summary>Resolves a component's sorting layers again only when the names or the list change.</summary>
internal struct SortingLayerCache
{
    private SortingLayers? _layers;
    private int _version;
    private string[]? _names;
    private SortingLayerSet _set;

    public SortingLayerSet Get(string[]? names, SortingLayers layers)
    {
        if (names is null) return SortingLayerSet.All;
        if (ReferenceEquals(layers, _layers) && layers.Version == _version && ReferenceEquals(names, _names)) return _set;
        (_layers, _version, _names) = (layers, layers.Version, names);
        return _set = SortingLayerSet.Of(names, layers);
    }
}

/// <summary>The runtime half of the Light 2D component: its settings for scripts, and the image of a sprite light.</summary>
public sealed class Light2D
{
    private readonly Node _node;
    private Func<string, bool, Texture?>? _resolver;
    private string? _key;
    private Texture? _asset;
    private SortingLayerCache _layers;
    private string? _warned;

    internal Light2D(Node node) => _node = node;

    /// <summary>The component's settings. Assigning them is the same as replacing <see cref="NodeComponents.Light2D"/>.</summary>
    public Light2DSettings Settings
    {
        get => _node.Components?.Light2D ?? throw new InvalidOperationException($"Node '{_node.Name}' has no Light 2D component.");
        set => _node.Components = (_node.Components ?? new()) with { Light2D = value ?? throw new ArgumentNullException(nameof(value)) };
    }

    /// <summary>A texture the script owns, for a sprite light. It overrides the settings' key while set.</summary>
    public Texture? Cookie { get; set; }

    internal SortingLayerSet Layers(SortingLayers layers) => _layers.Get(Settings.SortingLayers, layers);

    /// <summary>The image of a sprite light, or null while it has none.</summary>
    internal Texture? Image(Func<string, bool, Texture?>? resolve)
    {
        if (Cookie is { IsDisposed: false } assigned) return assigned;
        var key = Settings.Cookie;
        if (!ReferenceEquals(resolve, _resolver) || key != _key || _asset is { IsDisposed: true })
        {
            (_resolver, _key, _asset) = (resolve, key, null);
            if (resolve is not null && key is { Length: > 0 })
                try { _asset = resolve(key, false); }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    Warn($"The 2D light '{_node.Name}' cannot load '{key}': {error.Message}");
                }
        }
        return _asset;
    }

    /// <summary>The lower left corner and the size of a sprite light in the node's space, and its part of the image as left, top, right and bottom.</summary>
    internal (Vector2 Min, Vector2 Size, Vector4 Uv) Frame(Texture image)
    {
        var settings = Settings;
        var sheet = image.Sprites;
        var (width, height) = sheet is null ? (image.Width, image.Height) : (sheet.Width, sheet.Height);
        var region = settings.Region is { Length: > 0 } name ? sheet?.Find(name) : null;
        if (region is null && settings.Region is { Length: > 0 } unknown)
            Warn($"The 2D light '{_node.Name}' uses its whole image: there is no region '{unknown}' in it.");
        region ??= new("", 0, 0, width, height);
        var size = new Vector2(region.Width, region.Height) / (settings.PixelsPerUnit > 0 ? settings.PixelsPerUnit : SpriteSettings.DefaultPixelsPerUnit);
        return (-region.Pivot * size, size, new((float)region.X / width, (float)region.Y / height,
            (float)(region.X + region.Width) / width, (float)(region.Y + region.Height) / height));
    }

    private void Warn(string message)
    {
        if (_warned == message) return;
        _warned = message;
        Log.Write(LogLevel.Warning, message, new(LogTopic.Game, _node));
    }
}

/// <summary>A piece of what a caster casts: edges in the world's XY plane that a light reaches or misses together.</summary>
internal sealed record ShadowCasterPiece(SolidEdge[] Edges, Vector2 Min, Vector2 Max);

/// <summary>
/// The runtime half of the Shadow caster 2D component: its settings for scripts, and the outline it casts. The outline of a
/// sprite follows its region, flips and pivot, and that of a tilemap its tiles.
/// </summary>
public sealed class ShadowCaster2D
{
    private readonly Node _node;
    private readonly TileShadowOutline _tiles = new();
    private Vector2[][] _outline = [];
    private ShadowCasterPiece[] _pieces = [];
    private Matrix4x4 _world;
    private (object? Shape, SpriteSettings? Sprite, Texture? Texture, SpriteSheet? Sheet, float Threshold, float Tolerance) _source;
    private (int Version, Vector2 CellSize) _tileSource;
    private (SpriteRig? Rig, int Version, float Threshold, float Tolerance) _rigSource;
    private SortingLayerCache _layers;
    private bool _stale = true;

    internal ShadowCaster2D(Node node) => _node = node;

    /// <summary>The component's settings. Assigning them is the same as replacing <see cref="NodeComponents.ShadowCaster2D"/>.</summary>
    public ShadowCaster2DSettings Settings
    {
        get => _node.Components?.ShadowCaster2D ?? throw new InvalidOperationException($"Node '{_node.Name}' has no Shadow caster 2D component.");
        set => _node.Components = (_node.Components ?? new()) with { ShadowCaster2D = value ?? throw new ArgumentNullException(nameof(value)) };
    }

    /// <summary>
    /// The closed outlines in the node's space, counterclockwise around what is solid and clockwise around holes. Empty for a
    /// tilemap and until the caster has first been drawn.
    /// </summary>
    public IReadOnlyList<Vector2[]> Outline => _outline;

    /// <summary>Reads the sprite's pixels again, after a script has drawn on its texture.</summary>
    public void Refresh()
    {
        if (_source.Texture is { } texture) SpriteOutlines.Forget(texture);
        _source = default;
        _stale = true;
    }

    internal SortingLayerSet Layers(SortingLayers layers) => _layers.Get(Settings.SortingLayers, layers);

    /// <summary>The edges in the world, made again only when the shape or the node's place changes.</summary>
    internal ShadowCasterPiece[] Pieces(Scene scene)
    {
        var settings = Settings;
        var world = _node.WorldMatrix;
        if (settings.Shape == ShadowCaster2DShape.Tilemap)
        {
            var map = _node.Runtime.Tilemap?.Bind(scene);
            _tiles.Update(_node.Components!.Tilemap, map?.Tileset);
            var source = (_tiles.Version, map?.Settings.CellSize ?? Vector2.One);
            if (!_stale && source == _tileSource && world == _world) return _pieces;
            (_tileSource, _world, _stale, _outline, _source) = (source, world, false, [], default);
            HasGaps = false;
            return _pieces = [.. _tiles.Chunks.Select(edges => Piece(edges, Matrix3x2.CreateScale(source.Item2) * Flat(world)))];
        }

        _tileSource.Version = -1;
        if (settings.Shape == ShadowCaster2DShape.Sprite && _node.Runtime is { Sprite: null, SpriteRig: { } rig })
        {
            var shown = rig.Refresh(scene);
            var state = (rig, shown ? rig.Version : -1, settings.AlphaThreshold, settings.Tolerance);
            if (!_stale && state == _rigSource && world == _world) return _pieces;
            (_rigSource, _world, _stale, _source) = (state, world, false, default);
            // Parts overlap and bend, so there is always somewhere for light to come out and go in again.
            HasGaps = true;
            _outline = shown ? rig.Outline(settings.AlphaThreshold, settings.Tolerance) : [];
            return _pieces = _outline.Length == 0 ? [] : [Piece([.. _outline.SelectMany(Edges)], Flat(world))];
        }
        if (_rigSource.Rig is not null) (_rigSource, _stale) = (default, true);
        var sprite = settings.Shape == ShadowCaster2DShape.Sprite ? _node.Runtime.Sprite : null;
        var spriteSettings = sprite is null ? null : _node.Components!.Sprite;
        // The texture of a sprite that is off is not up to date, and it casts nothing.
        if (sprite is not null && !sprite.Refresh(scene.ResolveSceneTexture)) spriteSettings = null;
        var shape = settings.Shape == ShadowCaster2DShape.Polygon ? settings.Points : (object?)spriteSettings;
        var next = (shape, spriteSettings, spriteSettings is null ? null : sprite!.DrawnTexture, sprite?.DrawnTexture?.Sprites, settings.AlphaThreshold, settings.Tolerance);
        if (next != _source || _stale)
        {
            // A sprite that only changes its colour or its order keeps its outline.
            if (_stale || !SameShape(next, _source))
            {
                _outline = settings.Shape == ShadowCaster2DShape.Polygon ? [Counterclockwise(settings.Points)]
                    : spriteSettings is null ? [] : TraceSprite(sprite!, spriteSettings, settings);
                HasGaps = settings.Shape == ShadowCaster2DShape.Sprite && (_outline.Length > 1 || _outline.Length == 1 && !IsConvex(_outline[0]));
                _world = default;
            }
            (_source, _stale) = (next, false);
        }
        if (world == _world) return _pieces;
        _world = world;
        return _pieces = _outline.Length == 0 ? [] : [Piece([.. _outline.SelectMany(Edges)], Flat(world))];
    }

    /// <summary>Whether light that enters the caster can leave it and meet it again: a sprite with gaps, holes or arms.</summary>
    internal bool HasGaps { get; private set; }

    /// <summary>Whether a point of the world is inside the outline or in a solid tile.</summary>
    internal bool Contains(Vector2 point)
    {
        if (!Matrix3x2.Invert(Flat(_world), out var inverse)) return false;
        var local = Vector2.Transform(point, inverse);
        if (_outline.Length == 0) return Settings.Shape == ShadowCaster2DShape.Tilemap && _tiles.Contains(local / _tileSource.CellSize);
        var inside = false;
        // The parts of a rig lie over each other, and each one has its own holes.
        if (_rigSource.Rig is not null) return Winding(local) != 0;
        foreach (var loop in _outline) inside ^= Contains(loop, local);
        return inside;
    }

    /// <summary>How many times the outlines go round a point: more than once where parts overlap, and not at all in a hole.</summary>
    private int Winding(Vector2 point)
    {
        var turns = 0;
        foreach (var loop in _outline)
            for (var index = 0; index < loop.Length; index++)
            {
                var (a, b) = (loop[index], loop[(index + 1) % loop.Length]);
                if (a.Y > point.Y == b.Y > point.Y) continue;
                if (point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X) turns += b.Y > a.Y ? 1 : -1;
            }
        return turns;
    }

    internal static bool Contains(ReadOnlySpan<Vector2> loop, Vector2 point)
    {
        var inside = false;
        for (var index = 0; index < loop.Length; index++)
        {
            var (a, b) = (loop[index], loop[(index + 1) % loop.Length]);
            if (a.Y > point.Y != b.Y > point.Y && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    private static bool SameShape(in (object? Shape, SpriteSettings? Sprite, Texture? Texture, SpriteSheet? Sheet, float Threshold, float Tolerance) a,
        in (object? Shape, SpriteSettings? Sprite, Texture? Texture, SpriteSheet? Sheet, float Threshold, float Tolerance) b) =>
        a.Sprite is { } now && b.Sprite is { } before && ReferenceEquals(a.Texture, b.Texture) && ReferenceEquals(a.Sheet, b.Sheet)
        && a.Threshold == b.Threshold && a.Tolerance == b.Tolerance
        && (now.Region, now.FlipX, now.FlipY, now.Pivot, now.PixelsPerUnit, now.Mode, now.Size)
            == (before.Region, before.FlipX, before.FlipY, before.Pivot, before.PixelsPerUnit, before.Mode, before.Size);

    /// <summary>The opaque pixels of a simple sprite; the whole rectangle of a sliced or tiled one, and of one without readable pixels.</summary>
    private static Vector2[][] TraceSprite(Sprite sprite, SpriteSettings settings, ShadowCaster2DSettings caster)
    {
        var (min, size) = (sprite.Min, sprite.Size);
        if (settings.Mode != SpriteDrawMode.Simple || sprite.DrawnTexture is not { } texture || SpriteOutlines.Of(texture) is not { } outlines)
            return [[min, new(min.X + size.X, min.Y), min + size, new(min.X, min.Y + size.Y)]];
        // Regions are measured in the imported size, which a web export may have reduced.
        var (sheet, mask) = (texture.Sprites, outlines.Mask);
        var scale = sheet is null ? Vector2.One : new((float)mask.Width / sheet.Width, (float)mask.Height / sheet.Height);
        var region = settings.Region is { Length: > 0 } name ? sheet?.Find(name) : null;
        var (left, top, width, height) = region is null ? (0, 0, mask.Width, mask.Height)
            : ((int)MathF.Round(region.X * scale.X), (int)MathF.Round(region.Y * scale.Y),
                Math.Max(1, (int)MathF.Round(region.Width * scale.X)), Math.Max(1, (int)MathF.Round(region.Height * scale.Y)));
        var loops = outlines.Trace(left, top, width, height, caster.AlphaThreshold, caster.Tolerance);
        var mirrored = settings.FlipX != settings.FlipY;
        return [.. loops.Select(loop =>
        {
            Vector2[] placed = [.. loop.Select(corner =>
            {
                var at = corner / new Vector2(width, height);
                return min + size * new Vector2(settings.FlipX ? 1 - at.X : at.X, settings.FlipY ? 1 - at.Y : at.Y);
            })];
            if (mirrored) Array.Reverse(placed);
            return placed;
        })];
    }

    private static bool IsConvex(Vector2[] loop)
    {
        for (var index = 0; index < loop.Length; index++)
        {
            var (a, b, c) = (loop[index], loop[(index + 1) % loop.Length], loop[(index + 2) % loop.Length]);
            if ((b.X - a.X) * (c.Y - b.Y) - (b.Y - a.Y) * (c.X - b.X) < 0) return false;
        }
        return true;
    }

    private static Vector2[] Counterclockwise(Vector2[] points) => SpriteOutline.Area(points) < 0 ? [.. points.AsEnumerable().Reverse()] : [.. points];

    private static IEnumerable<SolidEdge> Edges(Vector2[] loop) => loop.Select((corner, index) => new SolidEdge(corner, loop[(index + 1) % loop.Length]));

    private static Matrix3x2 Flat(in Matrix4x4 world) => new(world.M11, world.M12, world.M21, world.M22, world.M41, world.M42);

    private static ShadowCasterPiece Piece(SolidEdge[] edges, in Matrix3x2 world)
    {
        var placed = new SolidEdge[edges.Length];
        var (min, max) = (new Vector2(float.PositiveInfinity), new Vector2(float.NegativeInfinity));
        // A mirrored node turns the edges round, so what is solid stays on their left.
        var mirrored = world.GetDeterminant() < 0;
        for (var index = 0; index < edges.Length; index++)
        {
            var (a, b) = (Vector2.Transform(edges[index].A, world), Vector2.Transform(edges[index].B, world));
            placed[index] = mirrored ? new(b, a) : new(a, b);
            (min, max) = (Vector2.Min(min, Vector2.Min(a, b)), Vector2.Max(max, Vector2.Max(a, b)));
        }
        return new(placed, min, max);
    }
}

/// <summary>The 2D lights and shadow casters of the frame, as <see cref="Scene"/> collects them for every view.</summary>
internal sealed class Lights2DFrame
{
    public List<(Light2D Light, Light2DSettings Settings, Matrix4x4 World, uint LayerMask, SortingLayerSet Layers, Texture? Image)> Lights { get; } = [];
    public List<(ShadowCaster2D Caster, bool SelfShadow, ShadowCasterPiece[] Pieces, uint LayerMask, SortingLayerSet Layers)> Casters { get; } = [];
    /// <summary>The list every sorting layer number refers to.</summary>
    public int LayerCount { get; set; } = 1;

    public void Clear()
    {
        Lights.Clear();
        Casters.Clear();
        LayerCount = 1;
    }
}

public sealed partial class Scene
{
    /// <summary>Adds a node with a Light 2D under <see cref="Root"/>. Remove the node, or the component, to remove the light.</summary>
    public Node CreateLight2D(string name, Vector3 position, Light2DSettings settings) =>
        Root.Add(Placed(name, position, Quaternion.Identity, new() { Light2D = settings }));

    /// <summary>Appends the visible 2D lights and shadow casters.</summary>
    internal void CollectLights2D(Lights2DFrame destination)
    {
        destination.LayerCount = Math.Max(destination.LayerCount, SortingLayers.Names.Count);
        CollectLights2D(Root, destination);
    }

    private void CollectLights2D(Node node, Lights2DFrame destination)
    {
        if (!node.Visible) return;
        if (node.Components is { } components)
        {
            if (components.Light2D is { Enabled: true, Intensity: > 0 } settings && node.Runtime.Light2D is { } light)
            {
                var image = settings.Type == Light2DType.Sprite ? light.Image(ResolveSceneTexture) : null;
                if (settings.Type != Light2DType.Sprite || image is not null)
                    destination.Lights.Add((light, settings, node.WorldMatrix, node.LayerMask, light.Layers(SortingLayers), image));
            }
            if (components.ShadowCaster2D is { Enabled: true } casting && node.Runtime.ShadowCaster2D is { } caster
                && caster.Pieces(this) is { Length: > 0 } pieces)
                destination.Casters.Add((caster, casting.SelfShadow, pieces, node.LayerMask, caster.Layers(SortingLayers)));
        }
        foreach (var child in node.Children) CollectLights2D(child, destination);
    }
}

public sealed partial class AppServices
{
    /// <summary>The 2D light of <paramref name="node"/>, or null when it has no Light 2D component. Add one with <see cref="Scene.CreateLight2D"/>.</summary>
    public Light2D? GetLight2D(Node node) => node.Runtime.Light2D;
    /// <summary>The 2D shadow caster of <paramref name="node"/>, or null when it has no Shadow caster 2D component.</summary>
    public ShadowCaster2D? GetShadowCaster2D(Node node) => node.Runtime.ShadowCaster2D;
}
