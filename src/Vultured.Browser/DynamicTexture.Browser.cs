namespace Vultured;

/// <summary>The browser half of <see cref="DynamicTexture"/>: the player uploads its changed rectangles with <c>writeTexture</c>.</summary>
public sealed partial class DynamicTexture : Texture
{
    private readonly DirtyRegion _dirty = new();

    /// <summary>Creates a texture with transparent black pixels, or copies a complete RGBA8 image.</summary>
    public DynamicTexture(int width, int height, ReadOnlySpan<byte> rgba = default, bool srgb = true, string? name = null)
        : base(width, height, 1, srgb)
    {
        _rgba = CopyPixels(width, height, rgba);
        _srgb = srgb;
        Name = name ?? $"Dynamic texture {width}x{height}";
        _alphaSum = SumAlpha(_rgba);
        _dirty.Add(new TexelRect(0, 0, width, height));
    }

    /// <summary>The desktop's device constructor: the browser has one device, so <paramref name="gd"/> is not read.</summary>
    public DynamicTexture(GraphicsDevice gd, int width, int height, ReadOnlySpan<byte> rgba = default, bool srgb = true,
        string? name = null) : this(width, height, rgba, srgb, name) { }

    /// <summary>A page of glyphs.</summary>
    internal static DynamicTexture ForGlyphs(int width, int height, string name) => new(width, height, srgb: false, name: name);

    public string Name { get; }

    private void QueueUpload(TexelRect rect) => _dirty.Add(rect);

    /// <summary>The rectangles changed since the last upload, for the player to send; empty when nothing changed.</summary>
    internal DirtyRegion Dirty => _dirty;
}
