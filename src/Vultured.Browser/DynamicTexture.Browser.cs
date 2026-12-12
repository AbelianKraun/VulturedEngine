namespace Vultured;

/// <summary>The browser half of <see cref="DynamicTexture"/>: the player uploads its changed rectangle with <c>writeTexture</c>.</summary>
public sealed partial class DynamicTexture : IDisposable
{
    private readonly DirtyRegion _dirty = new();

    /// <summary>Creates a texture with transparent black pixels, or copies a complete RGBA8 image.</summary>
    public DynamicTexture(int width, int height, ReadOnlySpan<byte> rgba = default, bool srgb = true, string? name = null)
    {
        _rgba = CopyPixels(width, height, rgba);
        _srgb = srgb;
        Width = width;
        Height = height;
        Name = name ?? $"Dynamic texture {width}x{height}";
        _alphaSum = SumAlpha(_rgba);
        _dirty.Add(new TexelRect(0, 0, width, height));
    }

    public int Width { get; }
    public int Height { get; }
    public string Name { get; }
    /// <summary>Asset key scripts may set for their own bookkeeping, as on desktop.</summary>
    public string? Key { get; set; }
    internal bool IsDisposed { get; private set; }

    /// <summary>The player's WebGPU texture id, 0 before the first upload.</summary>
    internal int GpuId { get; set; }

    private void QueueUpload(TexelRect rect) => _dirty.Add(rect);

    /// <summary>The rectangles changed since the last upload, for the player to send; empty when nothing changed.</summary>
    internal DirtyRegion Dirty => _dirty;

    /// <summary>Marks the whole image for upload, after the device was replaced.</summary>
    internal void Invalidate()
    {
        GpuId = 0;
        _dirty.Clear();
        _dirty.Add(new TexelRect(0, 0, Width, Height));
    }

    /// <summary>Releases the GPU copy at the next frame.</summary>
    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        Disposed?.Invoke(this);
    }

    internal static Action<DynamicTexture>? Disposed { get; set; }
}
