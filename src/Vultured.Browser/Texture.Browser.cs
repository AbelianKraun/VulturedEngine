using System.Numerics;
using Vultured.Player;

namespace Vultured;

/// <summary>
/// A texture in the browser player, with the desktop's script-facing shape. It is one of: an image of the game package
/// (<c>App.LoadTexture</c>), whose pixels the player reads from the package when a pass first draws it; pixels a
/// script supplied (the constructor, <see cref="FromMemory"/>, <see cref="FromStream"/>, <see cref="SolidColor"/>),
/// kept on the CPU so a new device can receive them again; or a <see cref="DynamicTexture"/>. The player uploads each
/// texture once, at its first draw, and frees the copy at the frame after <see cref="Dispose"/>.
/// </summary>
public class Texture : IDisposable
{
    /// <summary>An image of the game package; its pixels stay in the package.</summary>
    internal Texture(string assetKey, BuildAssetKind kind, int width, int height, uint mipLevels, TextureSampling sampling)
        : this(width, height, mipLevels, kind == BuildAssetKind.Color, sampling)
    {
        AssetKey = assetKey;
        Kind = kind;
        Key = assetKey;
    }

    /// <summary>Copies a complete RGBA8 image. The player generates its mips when it uploads it.</summary>
    /// <param name="gd">The value of <c>App.Graphics</c>; the browser has one device, so it is not read.</param>
    /// <param name="srgb">True for colour images, false for data such as normal maps.</param>
    /// <param name="name">Debug name; the browser does not use it.</param>
    /// <param name="sampling">Null filters linearly with mipmaps and repeats.</param>
    public Texture(GraphicsDevice gd, int width, int height, ReadOnlySpan<byte> rgba, bool srgb = true, string? name = null,
        TextureSampling? sampling = null)
        : this(width, height, sampling?.Mipmaps == false ? 1 : FullMipLevels(width, height), srgb, sampling ?? TextureSampling.Default)
    {
        if (rgba.Length != width * height * 4)
            throw new ArgumentException($"Expected {width * height * 4} bytes of RGBA8, got {rgba.Length}.", nameof(rgba));
        Pixels = rgba.ToArray();
        Kind = srgb ? BuildAssetKind.Color : BuildAssetKind.Linear;
    }

    private protected Texture(int width, int height, uint mipLevels, bool srgb, TextureSampling? sampling = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        Width = width;
        Height = height;
        MipLevels = mipLevels;
        Srgb = srgb;
        Sampling = sampling ?? new(Wrap: TextureWrap.Clamp, Mipmaps: mipLevels > 1);
    }

    /// <summary>Asset key scripts may set for their own bookkeeping, as on desktop. <c>App.LoadTexture</c> sets the key it loaded.</summary>
    public string? Key { get; set; }
    public int Width { get; }
    public int Height { get; }
    /// <summary>The mip levels the player uploads: the package's for a loaded image, a full chain for pixels, 1 for a <see cref="DynamicTexture"/>.</summary>
    public uint MipLevels { get; }
    /// <summary>Its filter, wrap mode and mip levels, set when the texture was created or loaded.</summary>
    public TextureSampling Sampling { get; }
    /// <summary>
    /// Its named regions, from the import settings or an atlas, as on desktop. A script can slice a texture of its own by
    /// assigning <see cref="SpriteSheet.Grid"/> or a new sheet. Null for a plain image.
    /// </summary>
    public SpriteSheet? Sprites { get; set; }

    /// <summary>The game-package key the player reads the pixels from; null for pixels and dynamic textures.</summary>
    internal string? AssetKey { get; }
    /// <summary>How the image is sampled: <see cref="BuildAssetKind.Color"/> (sRGB), <see cref="BuildAssetKind.Linear"/> or <see cref="BuildAssetKind.Normal"/>.</summary>
    internal BuildAssetKind Kind { get; } = BuildAssetKind.Color;
    internal bool Srgb { get; }
    /// <summary>Opens the package image again, for <see cref="ReadAlpha"/>.</summary>
    internal Func<Stream?>? Open { get; init; }
    /// <summary>The RGBA8 pixels a script supplied; null for package images and dynamic textures.</summary>
    internal byte[]? Pixels { get; }
    internal bool IsDisposed { get; private set; }

    /// <summary>The opacity of the image, or null when its pixels are gone. A package image is decoded for it: <see cref="SpriteOutlines"/> reads it once and keeps it.</summary>
    internal AlphaMask? ReadAlpha()
    {
        if (IsDisposed) return null;
        if (this is DynamicTexture painted) return AlphaMask.FromRgba(Width, Height, painted.Rgba);
        if (Pixels is { } pixels) return AlphaMask.FromRgba(Width, Height, pixels);
        using var stream = Open?.Invoke();
        if (stream is null) return null;
        long position = stream.CanSeek ? stream.Position : 0;
        if (CookedTexture.ReadData(stream, out var prefix) is { } data) return AlphaMask.FromRgba(data.Width, data.Height, data.DecodeLevel(0));
        var image = CookedTexture.ReadRaster(stream, position, prefix);
        return AlphaMask.FromRgba(image.Width, image.Height, image.Data);
    }

    /// <summary>Releases the GPU copy at the next frame. Anything still drawing with the texture falls back to its default.</summary>
    public virtual void Dispose() => IsDisposed = true;

    /// <summary>The browser has no file system: load project images with <c>App.LoadTexture</c> or read them with <c>App.OpenAsset</c> and <see cref="FromStream"/>.</summary>
    public static Texture FromFile(GraphicsDevice gd, string path, bool srgb = true, string? name = null, TextureSampling? sampling = null) =>
        throw new PlatformNotSupportedException("The browser player has no file system. Use App.LoadTexture with the asset key.");

    /// <summary>Decodes a PNG, JPEG or KTX2 image. KTX2 keeps its own colour space, as on desktop.</summary>
    public static Texture FromMemory(GraphicsDevice gd, ReadOnlySpan<byte> encoded, bool srgb = true, string? name = null,
        TextureSampling? sampling = null)
    {
        using var stream = new MemoryStream(encoded.ToArray(), writable: false);
        return FromStream(gd, stream, srgb, name, sampling);
    }

    /// <inheritdoc cref="FromMemory"/>
    public static Texture FromStream(GraphicsDevice gd, Stream stream, bool srgb = true, string? name = null, TextureSampling? sampling = null)
    {
        long position = stream.CanSeek ? stream.Position : 0;
        if (CookedTexture.ReadData(stream, out var prefix) is { } data)
            return new Texture(gd, data.Width, data.Height, data.DecodeLevel(0), data.IsSrgb, name, sampling ?? data.Sampling) { Sprites = data.Sprites };
        var image = CookedTexture.ReadRaster(stream, position, prefix);
        return new Texture(gd, image.Width, image.Height, image.Data, srgb, name, sampling);
    }

    /// <summary>1x1 texture of a single colour, given as linear RGBA in 0..1.</summary>
    public static Texture SolidColor(GraphicsDevice gd, Vector4 color, bool srgb = false, string? name = null)
    {
        var bytes = Vector4.Clamp(color, Vector4.Zero, Vector4.One) * 255f;
        ReadOnlySpan<byte> pixel = [(byte)bytes.X, (byte)bytes.Y, (byte)bytes.Z, (byte)bytes.W];
        return new Texture(gd, 1, 1, pixel, srgb, name);
    }

    /// <summary>
    /// The image <paramref name="key"/> of the game package, read from <paramref name="stream"/> only for its size: a
    /// cooked KTX2 texture or a raw PNG or JPEG copied by <c>build.extraAssets</c>.
    /// </summary>
    internal static Texture FromPackage(string key, BuildAssetKind kind, Stream stream, TextureSampling? sampling = null, Func<Stream?>? open = null)
    {
        long position = stream.CanSeek ? stream.Position : 0;
        if (CookedTexture.ReadData(stream, out var prefix) is { } data)
        {
            if (sampling is not null) data = data.WithSampling(sampling);
            return new Texture(key, kind, data.Width, data.Height, (uint)data.Levels.Length, data.Sampling) { Sprites = data.Sprites, Open = open };
        }
        var image = CookedTexture.ReadRaster(stream, position, prefix);
        sampling ??= TextureSampling.Default;
        return new Texture(key, kind, image.Width, image.Height, sampling.Mipmaps ? FullMipLevels(image.Width, image.Height) : 1, sampling) { Open = open };
    }

    private protected static uint FullMipLevels(int width, int height) => (uint)Math.Floor(Math.Log2(Math.Max(1, Math.Max(width, height)))) + 1;
}

/// <summary>
/// The browser's single WebGPU device as scripts see it: <c>App.Graphics</c> exists so that desktop code such as
/// <c>new Texture(App.Graphics, ...)</c> compiles unchanged. It has no members.
/// </summary>
public sealed class GraphicsDevice
{
    internal static readonly GraphicsDevice Browser = new();

    private GraphicsDevice() { }
}
