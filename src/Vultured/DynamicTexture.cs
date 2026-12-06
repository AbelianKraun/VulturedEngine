using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>A paintable RGBA8 texture. Edit it on the renderer thread and sample it after the next frame begins.</summary>
public sealed unsafe class DynamicTexture : Texture
{
    private readonly byte[] _rgba;
    private readonly bool _srgb;
    private readonly string _name;
    private readonly GpuBuffer?[] _staging = new GpuBuffer?[Renderer.FramesInFlight];
    private TexelRect _dirty;
    private bool _uploaded;

    /// <summary>The current CPU pixels in row-major RGBA8, with sRGB RGB channels when requested at creation.</summary>
    public ReadOnlySpan<byte> Rgba => _rgba;
    internal long Version { get; private set; }

    /// <summary>Creates a texture with transparent black pixels, or copies a complete RGBA8 image.</summary>
    public DynamicTexture(GraphicsDevice gd, int width, int height, ReadOnlySpan<byte> rgba = default,
        bool srgb = true, string? name = null)
        : this(gd, width, height, CopyPixels(width, height, rgba), srgb, name ?? $"Dynamic texture {width}x{height}")
    {
    }

    private DynamicTexture(GraphicsDevice gd, int width, int height, byte[] rgba, bool srgb, string name)
        : base(gd, width, height, RgbaFormat(srgb), UploadUsage, mipmapped: true, SamplerAddressMode.ClampToEdge, name)
    {
        _rgba = rgba;
        _srgb = srgb;
        _name = name;
        MarkDirty(new TexelRect(0, 0, width, height));
    }

    private static byte[] CopyPixels(int width, int height, ReadOnlySpan<byte> rgba)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var length = checked(width * height * 4);
        if (!rgba.IsEmpty && rgba.Length != length)
            throw new ArgumentException($"Expected {length} bytes of RGBA data, got {rgba.Length}.", nameof(rgba));
        return rgba.IsEmpty ? new byte[length] : rgba.ToArray();
    }

    /// <summary>Replaces a rectangle with tightly packed RGBA8 rows in the texture's storage color space.</summary>
    public void SetPixels(TexelRect rect, ReadOnlySpan<byte> rgba)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (rect.X < 0 || rect.Y < 0 || rect.Width < 0 || rect.Height < 0
            || rect.X > Width - rect.Width || rect.Y > Height - rect.Height)
            throw new ArgumentOutOfRangeException(nameof(rect));
        if (rgba.Length != rect.Width * rect.Height * 4)
            throw new ArgumentException("Expected tightly packed RGBA data for the rectangle.", nameof(rgba));
        if (rect.IsEmpty) return;
        if (rgba.Overlaps(_rgba)) rgba = rgba.ToArray();

        int rowBytes = rect.Width * 4;
        for (var y = 0; y < rect.Height; y++)
            rgba.Slice(y * rowBytes, rowBytes).CopyTo(_rgba.AsSpan(RowOffset(rect, y), rowBytes));
        MarkDirty(rect);
    }

    /// <summary>Stamps clamped UVs. The optional triangle index is metadata from the caller's mesh hit.</summary>
    public void PaintAt(Vector2 uv, PaintBrush brush, int? triangleIndex = null)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentNullException.ThrowIfNull(brush);
        MarkDirty(TexturePaint.Stamp(_rgba, Width, Height, _srgb, TexturePaint.UvToPixel(uv, Width, Height), brush));
    }

    /// <summary>
    /// Continues a stroke started by <see cref="PaintAt"/>, stamping after uvFrom up to and including uvTo.
    /// The optional triangle indices are caller metadata. Start a new stroke at a discontinuity in UV space.
    /// </summary>
    public void PaintStroke(Vector2 uvFrom, Vector2 uvTo, PaintBrush brush,
        int? fromTriangleIndex = null, int? toTriangleIndex = null)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentNullException.ThrowIfNull(brush);
        var from = TexturePaint.UvToPixel(uvFrom, Width, Height);
        var to = TexturePaint.UvToPixel(uvTo, Width, Height);
        MarkDirty(TexturePaint.Stroke(_rgba, Width, Height, _srgb, from, to, brush));
    }

    private int RowOffset(TexelRect rect, int y) => ((rect.Y + y) * Width + rect.X) * 4;

    private void MarkDirty(TexelRect rect)
    {
        if (rect.IsEmpty) return;
        if (_dirty.IsEmpty) _gd.QueueTextureUpdate(RecordUpload);
        _dirty = _dirty.Union(rect);
        Version++;
    }

    private void RecordUpload(CommandBuffer cmd, int frameIndex)
    {
        if (IsDisposed) return;
        var rect = _dirty;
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
