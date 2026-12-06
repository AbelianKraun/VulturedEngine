using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>An sRGB video frame, sampleable by materials, Canvas2D and GUI images.</summary>
public sealed unsafe class VideoTexture : Texture
{
    private readonly GpuBuffer?[] _staging = new GpuBuffer?[Renderer.FramesInFlight];
    private readonly Action<CommandBuffer, int> _upload;
    private VideoFrame? _pending;
    private bool _uploaded;

    internal VideoTexture(GraphicsDevice gd, int width, int height)
        : base(gd, width, height, RgbaFormat(true), ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
            mipmapped: false, SamplerAddressMode.ClampToEdge, $"Video {width}x{height}")
    {
        _upload = RecordUpload;
    }

    internal void Present(VideoFrame frame)
    {
        if (_pending is null) _gd.QueueTextureUpdate(_upload);
        else _pending.Dispose();
        _pending = frame;
    }

    private void RecordUpload(CommandBuffer cmd, int frameIndex)
    {
        if (IsDisposed || _pending is not { } frame) return;
        // The renderer has already waited for this frame slot; older slots can still be in flight.
        var staging = _staging[frameIndex] ??= new GpuBuffer(_gd, (ulong)frame.ByteCount, BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"Video staging {frameIndex}");
        frame.Pixels.CopyTo(new Span<byte>(staging.Map(), frame.ByteCount));
        UploadAndGenerateMips(cmd, staging.Handle, new TexelRect(0, 0, Width, Height), firstUpload: !_uploaded);
        _uploaded = true;
        frame.Dispose();
        _pending = null;
    }

    public override void Dispose()
    {
        if (IsDisposed) return;
        _pending?.Dispose();
        _pending = null;
        foreach (var staging in _staging) staging?.Dispose();
        base.Dispose();
    }
}
