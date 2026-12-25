using System.Numerics;

namespace Vultured;

/// <summary>A piece of a sprite in the node's XY plane.</summary>
/// <param name="Min">Lower left corner, before the flips.</param>
/// <param name="Uv">Texture coordinates at the left, bottom, right and top of one repetition.</param>
/// <param name="Clamp">Smallest and largest texture coordinates the piece may sample, so a filter never reaches a neighbouring region.</param>
/// <param name="Repeat">How many times the image repeats across the piece.</param>
internal readonly record struct SpriteQuad(Vector2 Min, Vector2 Size, Vector4 Uv, Vector4 Clamp, Vector2 Repeat);

/// <summary>The runtime half of the Sprite component: the textures it draws, and its settings for scripts.</summary>
public sealed class Sprite
{
    private readonly Node _node;
    private SpriteSettings? _settings;
    private Func<string, bool, Texture?>? _resolver;
    private Texture? _assetTexture, _assetNormal, _assetEmission;
    private SpriteSheet? _sheet;
    private SpriteQuad[] _quads = [];
    private int _quadCount;
    private bool _unreadable;
    private string? _warned;
    private SortingLayers? _layers;
    private int _layersVersion, _layerIndex;
    private string? _layerName;

    internal Sprite(Node node) => _node = node;

    internal Node Node => _node;

    /// <summary>The component's settings. Assigning them is the same as replacing <see cref="NodeComponents.Sprite"/>.</summary>
    public SpriteSettings Settings
    {
        get => _node.Components?.Sprite ?? throw new InvalidOperationException($"Node '{_node.Name}' has no Sprite component.");
        set => _node.Components = (_node.Components ?? new()) with { Sprite = value ?? throw new ArgumentNullException(nameof(value)) };
    }

    /// <summary>A texture the script owns, such as an <c>App.CreateDynamicTexture</c>. It overrides the settings' key while set.</summary>
    public Texture? Texture { get; set; }
    /// <summary>A normal map the script owns. It overrides the settings' key while set.</summary>
    public Texture? NormalMap { get; set; }
    /// <summary>An emission map the script owns. It overrides the settings' key while set.</summary>
    public Texture? EmissionMap { get; set; }

    /// <summary>The name of the region shown. Assign one per frame to play an animation from an atlas.</summary>
    public string? Region
    {
        get => Settings.Region;
        set { if (Settings.Region != value) Settings = Settings with { Region = value }; }
    }

    /// <summary>Width and height in the node's units, before its scale. Zero until the sprite has first been drawn.</summary>
    public Vector2 Size { get; private set; }

    internal Texture? DrawnTexture { get; private set; }
    internal Texture? DrawnNormal { get; private set; }
    /// <summary>What the emission multiplies, or null for a sprite without one.</summary>
    internal Texture? DrawnEmission { get; private set; }
    /// <summary>Lower left corner in the node's plane, flips included.</summary>
    internal Vector2 Min { get; private set; }
    internal ReadOnlySpan<SpriteQuad> Quads => _quads.AsSpan(0, _quadCount);
    /// <summary>The flat box around the sprite in the node's space.</summary>
    internal Aabb LocalBox => new(new(Min, 0), new(Min + Size, 0));

    /// <summary>Brings textures and geometry up to date with the settings. False when there is nothing to draw.</summary>
    internal bool Refresh(Func<string, bool, Texture?>? resolve)
    {
        if (_node.Components?.Sprite is not { Enabled: true } settings) return false;
        var previous = _settings;
        var rebind = !ReferenceEquals(resolve, _resolver);
        if (rebind || settings.Texture != previous?.Texture || _assetTexture is { IsDisposed: true })
            (_assetTexture, _unreadable) = Resolve(resolve, settings.Texture, normal: false);
        if (rebind || settings.NormalMap != previous?.NormalMap || _assetNormal is { IsDisposed: true })
            _assetNormal = Resolve(resolve, settings.NormalMap, normal: true).Texture;
        if (rebind || settings.EmissionMap != previous?.EmissionMap || _assetEmission is { IsDisposed: true })
            _assetEmission = Resolve(resolve, settings.EmissionMap, normal: false).Texture;
        _resolver = resolve;

        var texture = Texture is { IsDisposed: false } assigned ? assigned : _assetTexture;
        DrawnNormal = !settings.Lit ? null : NormalMap is { IsDisposed: false } normal ? normal : _assetNormal;
        DrawnEmission = settings.Emission == Vector3.Zero ? null : EmissionMap is { IsDisposed: false } emission ? emission : _assetEmission ?? texture;
        if (ReferenceEquals(settings, previous) && ReferenceEquals(texture, DrawnTexture) && ReferenceEquals(texture?.Sprites, _sheet))
            return _quadCount > 0;
        (_settings, DrawnTexture, _sheet) = (settings, texture, texture?.Sprites);
        if (texture is null && settings.Texture is { Length: > 0 } missing)
        {
            _quadCount = 0;
            if (!_unreadable) Warn($"The sprite '{_node.Name}' has no image '{missing}'.");
            return false;
        }
        Build(settings, texture);
        return _quadCount > 0;
    }

    private static float PixelsPerUnit(SpriteSettings settings, bool hasTexture) =>
        !hasTexture ? 1 : settings.PixelsPerUnit > 0 ? settings.PixelsPerUnit : SpriteSettings.DefaultPixelsPerUnit;

    /// <summary>
    /// The rectangle of a sprite in its node's plane, flips included: its lower left corner and its size. <paramref name="pixels"/>
    /// is the size of the region, or of the whole image without one.
    /// </summary>
    internal static (Vector2 Min, Vector2 Size) Bounds(SpriteSettings settings, SpriteRegion? region, Vector2 pixels, bool hasTexture)
    {
        var natural = pixels / PixelsPerUnit(settings, hasTexture);
        var size = settings.Mode == SpriteDrawMode.Simple ? natural
            : new(settings.Size.X > 0 ? settings.Size.X : natural.X, settings.Size.Y > 0 ? settings.Size.Y : natural.Y);
        var min = -(settings.Pivot ?? region?.Pivot ?? new(0.5f)) * size;
        return (new(settings.FlipX ? -min.X - size.X : min.X, settings.FlipY ? -min.Y - size.Y : min.Y), size);
    }

    /// <summary>Loads an image once. One that does not import leaves the sprite without it instead of stopping the game.</summary>
    private (Texture? Texture, bool Failed) Resolve(Func<string, bool, Texture?>? resolve, string? key, bool normal)
    {
        if (resolve is null || key is not { Length: > 0 }) return (null, false);
        try { return (resolve(key, normal), false); }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Warn($"The sprite '{_node.Name}' cannot load '{key}': {error.Message}");
            return (null, true);
        }
    }

    internal int LayerIndex(SortingLayers layers)
    {
        var name = _settings!.SortingLayer;
        if (ReferenceEquals(layers, _layers) && layers.Version == _layersVersion && ReferenceEquals(name, _layerName)) return _layerIndex;
        (_layers, _layersVersion, _layerName) = (layers, layers.Version, name);
        return _layerIndex = layers.IndexOf(name);
    }

    private void Build(SpriteSettings settings, Texture? texture)
    {
        _quadCount = 0;
        // Regions are measured in the imported size, which a web export may have reduced.
        var (width, height) = _sheet is { } sheet ? (sheet.Width, sheet.Height) : (texture?.Width ?? 1, texture?.Height ?? 1);
        var region = settings.Region is { Length: > 0 } name ? _sheet?.Find(name) : null;
        if (region is null && settings.Region is { Length: > 0 } unknown)
            Warn($"The sprite '{_node.Name}' shows its whole texture: there is no region '{unknown}' in it.");
        var rect = region is null ? new Vector4(0, 0, width, height) : new(region.X, region.Y, region.Width, region.Height);
        var unit = 1 / PixelsPerUnit(settings, texture is not null);
        (Min, Size) = Bounds(settings, region, new(rect.Z, rect.W), texture is not null);
        var size = Size;
        var min = -(settings.Pivot ?? region?.Pivot ?? new(0.5f)) * size;

        var texel = new Vector2(1f / width, 1f / height);
        // Half a stored texel: the image may be smaller than the units of its regions.
        var half = new Vector2(0.5f / (texture?.Width ?? 1), 0.5f / (texture?.Height ?? 1));
        var regionClamp = Inset(rect.X * texel.X, rect.Y * texel.Y, (rect.X + rect.Z) * texel.X, (rect.Y + rect.W) * texel.Y);
        var borders = settings.Mode == SpriteDrawMode.Simple ? default : settings.Borders ?? region?.Borders ?? default;
        var tiled = settings.Mode == SpriteDrawMode.Tiled;
        if (borders == default)
        {
            Add(min, size, 0, 0, rect.Z, rect.W, tiled);
            return;
        }

        // Borders larger than the image or than the sprite shrink together, so the corners still meet.
        var source = borders * MathF.Min(1, MathF.Min(Fit(borders.X + borders.Z, rect.Z), Fit(borders.Y + borders.W, rect.W)));
        var world = source * unit;
        var (shrinkX, shrinkY) = (Fit(world.X + world.Z, size.X), Fit(world.Y + world.W, size.Y));
        ReadOnlySpan<float> xs = [0, world.X * shrinkX, size.X - world.Z * shrinkX, size.X];
        ReadOnlySpan<float> ys = [0, world.W * shrinkY, size.Y - world.Y * shrinkY, size.Y];
        ReadOnlySpan<float> us = [0, source.X, rect.Z - source.Z, rect.Z];
        ReadOnlySpan<float> vs = [rect.W, rect.W - source.W, source.Y, 0];
        for (var row = 0; row < 3; row++)
        for (var column = 0; column < 3; column++)
            Add(min + new Vector2(xs[column], ys[row]), new(xs[column + 1] - xs[column], ys[row + 1] - ys[row]),
                us[column], vs[row + 1], us[column + 1] - us[column], vs[row] - vs[row + 1], tiled && (row == 1 || column == 1),
                column == 1, row == 1);

        static float Fit(float border, float available) => border > available && border > 0 ? available / border : 1;

        // Left, top, width and height of the piece in pixels of the region.
        void Add(Vector2 at, Vector2 extent, float left, float top, float w, float h, bool repeat, bool repeatX = true, bool repeatY = true)
        {
            if (extent.X <= 1e-6f || extent.Y <= 1e-6f || w <= 0 || h <= 0) return;
            if (_quadCount == _quads.Length) Array.Resize(ref _quads, _quads.Length == 0 ? 1 : 9);
            var (u0, v0, u1, v1) = ((rect.X + left) * texel.X, (rect.Y + top) * texel.Y, (rect.X + left + w) * texel.X, (rect.Y + top + h) * texel.Y);
            var tiles = new Vector2(repeat && repeatX ? extent.X / (w * unit) : 1, repeat && repeatY ? extent.Y / (h * unit) : 1);
            _quads[_quadCount++] = new(at, extent, new(u0, v1, u1, v0), tiles == Vector2.One ? regionClamp : Inset(u0, v0, u1, v1), tiles);
        }

        // A piece narrower than one texel samples its middle.
        Vector4 Inset(float u0, float v0, float u1, float v1)
        {
            var (x, y) = (MathF.Min(half.X, (u1 - u0) / 2), MathF.Min(half.Y, (v1 - v0) / 2));
            return new(u0 + x, v0 + y, u1 - x, v1 - y);
        }
    }

    private void Warn(string message)
    {
        if (_warned == message) return;
        _warned = message;
        Log.Write(LogLevel.Warning, message, new(LogTopic.Game, _node));
    }
}

/// <summary>A visible sprite of the frame, as <see cref="Scene"/> collects it for every view.</summary>
internal readonly record struct SpriteItem(Sprite? Sprite, SpriteSettings Settings, Matrix4x4 World, uint LayerMask, int Layer, SpriteRig? Rig = null);
