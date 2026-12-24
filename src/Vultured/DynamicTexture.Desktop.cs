using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class DynamicTexture : Texture
{
    private readonly string _name;
    private readonly GpuBuffer?[] _staging = new GpuBuffer?[Renderer.FramesInFlight];
    private TexelRect _dirty;
    private bool _uploaded;

    /// <summary>Creates a texture with transparent black pixels, or copies a complete RGBA8 image.</summary>
    public DynamicTexture(GraphicsDevice gd, int width, int height, ReadOnlySpan<byte> rgba = default,
        bool srgb = true, string? name = null)
        : this(gd, width, height, CopyPixels(width, height, rgba), srgb, name ?? $"Dynamic texture {width}x{height}")
    {
    }

    /// <summary>
    /// Creates a texture without a device, as in the browser player: it lives on the CPU until a renderer first uses
    /// it (as a material map or a Dynamic layers layer), which creates its GPU copy with the pixels it has by then.
    /// </summary>
    public DynamicTexture(int width, int height, ReadOnlySpan<byte> rgba = default, bool srgb = true, string? name = null)
        : this(null, width, height, CopyPixels(width, height, rgba), srgb, name ?? $"Dynamic texture {width}x{height}")
    {
    }

    private DynamicTexture(GraphicsDevice? gd, int width, int height, byte[] rgba, bool srgb, string name, bool mipmaps = true)
        : base(gd, width, height, RgbaFormat(srgb), UploadUsage, new TextureSampling(Wrap: TextureWrap.Clamp, Mipmaps: mipmaps), name)
    {
        _rgba = rgba;
        _srgb = srgb;
        _name = name;
        _alphaSum = SumAlpha(rgba);
        QueueUpload(new TexelRect(0, 0, width, height));
    }

    /// <summary>A page of glyphs, which draws at the size it was made for and so has one level.</summary>
    internal static DynamicTexture ForGlyphs(int width, int height, string name) =>
        new(null, width, height, new byte[checked(width * height * 4)], srgb: false, name, mipmaps: false);

    private protected override void OnAttached()
    {
        var pending = _dirty;
        _dirty = default;
        QueueUpload(pending.IsEmpty ? new TexelRect(0, 0, Width, Height) : pending);
    }

    /// <summary>
    /// Frees the GPU copy of a texture made without a device, keeping its pixels; the next renderer that uses it creates
    /// the copy again. Nothing for a texture made on a device.
    /// </summary>
    internal void ReleaseGpu()
    {
        if (!HasImage || IsDisposed) return;
        ReleaseImage();
        if (HasImage) return;
        for (var i = 0; i < _staging.Length; i++)
        {
            _staging[i]?.Dispose();
            _staging[i] = null;
        }
        _uploaded = false;
        _dirty = default;
    }

    private void QueueUpload(TexelRect rect)
    {
        if (rect.IsEmpty) return;
        if (_dirty.IsEmpty && HasImage) _gd.QueueTextureUpdate(RecordUpload);
        _dirty = _dirty.Union(rect);
    }

    private void RecordUpload(CommandBuffer cmd, int frameIndex)
    {
        if (IsDisposed || _dirty.IsEmpty) return;
        // The first upload covers the whole image: its other texels are undefined until then.
        var rect = _uploaded ? _dirty : new TexelRect(0, 0, Width, Height);
        int rowBytes = rect.Width * 4;
        int size = rowBytes * rect.Height;
        var staging = _staging[frameIndex];
        if (staging is null || staging.Size < (ulong)size)
        {
            var capacity = Math.Min((ulong)_rgba.Length, Math.Max((ulong)size, (staging?.Size ?? 0) * 2));
            var replacement = new GpuBuffer(_gd, capacity, BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"{_name} staging {frameIndex}");
            staging?.Dispose();
            _staging[frameIndex] = staging = replacement;
        }

        // Renderer has waited for this frame slot, so the GPU is done reading its mapped buffer.
        var packed = new Span<byte>(staging.Map(), size);
        for (var y = 0; y < rect.Height; y++)
            _rgba.AsSpan(RowOffset(rect, y), rowBytes).CopyTo(packed.Slice(y * rowBytes, rowBytes));

        UploadAndGenerateMips(cmd, staging.Handle, rect, firstUpload: !_uploaded);
        _uploaded = true;
        _dirty = default;
    }

    public override void Dispose()
    {
        if (IsDisposed) return;
        foreach (var staging in _staging) staging?.Dispose();
        base.Dispose();
    }
}
