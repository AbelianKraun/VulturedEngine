using Silk.NET.Vulkan;

namespace Vultured;

public unsafe partial class Texture
{
    /// <summary>The largest side of <see cref="ReadAlpha"/>; a larger image is read from a smaller copy.</summary>
    private const int MaxAlphaSize = 1024;

    /// <summary>The opacity of the image, or null while it has no pixels to read. Waits for the GPU: <see cref="SpriteOutlines"/> reads it once and keeps it.</summary>
    internal AlphaMask? ReadAlpha()
    {
        if (this is DynamicTexture painted) return AlphaMask.FromRgba(Width, Height, painted.Rgba);
        if (IsDisposed || !HasImage) return null;
        using var decoded = CreateBlitSource(MaxAlphaSize);
        var source = decoded ?? this;
        var shrink = Math.Max(1f, Math.Max(source.Width, source.Height) / (float)MaxAlphaSize);
        var (width, height) = (Math.Max(1, (int)(source.Width / shrink)), Math.Max(1, (int)(source.Height / shrink)));
        return AlphaMask.FromRgba(width, height, source.ReadBack(width, height, Format.R8G8B8A8Unorm));
    }

    /// <summary>The RGBA pixels of the image, with colors in sRGB. Waits for the GPU.</summary>
    /// <exception cref="InvalidOperationException">The texture is disposed, or nothing drew it yet.</exception>
    internal byte[] ReadPixels()
    {
        if (this is DynamicTexture painted) return painted.Rgba.ToArray();
        if (IsDisposed || !HasImage) throw new InvalidOperationException("the texture has no pixels to read.");
        using var decoded = CreateBlitSource(Math.Max(Width, Height), reconstructNormal: true);
        var source = decoded ?? this;
        // A blit converts between color spaces, so the copy keeps the one of the image.
        var srgb = source.PixelFormat is Format.R8G8B8A8Srgb or Format.BC1RgbSrgbBlock or Format.BC1RgbaSrgbBlock or Format.BC3SrgbBlock or Format.BC7SrgbBlock;
        var pixels = source.ReadBack(Width, Height, RgbaFormat(srgb));
        if (!IsBc5 || decoded is not null) return pixels;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var (x, y) = (pixels[i] / 127.5f - 1, pixels[i + 1] / 127.5f - 1);
            pixels[i + 2] = (byte)MathF.Round((MathF.Sqrt(MathF.Max(0, 1 - x * x - y * y)) + 1) * 127.5f);
            pixels[i + 3] = 255;
        }
        return pixels;
    }

    private byte[] ReadBack(int width, int height, Format format)
    {
        var source = this;
        var shrink = Math.Max(source.Width, source.Height) > Math.Max(width, height);
        using var copy = new Texture(_gd, width, height, format, UploadUsage, ClampedLevel, "Readback");
        // The CPU reads every pixel back, which is very slow from memory it does not cache.
        const MemoryPropertyFlags Visible = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
        using var pixels = new GpuBuffer(_gd, (ulong)(width * height * 4), BufferUsageFlags.TransferDstBit,
            _gd.HasMemoryType(Visible | MemoryPropertyFlags.HostCachedBit) ? Visible | MemoryPropertyFlags.HostCachedBit : Visible, "Readback");
        _gd.SubmitAndWait(cmd =>
        {
            var vk = _gd.Vk;
            var level = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
            var layer = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1);
            var shaders = PipelineStageFlags2.AllGraphicsBit | PipelineStageFlags2.ComputeShaderBit;
            ImageCommands.Transition(vk, cmd, source.Image, level, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal,
                shaders | PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit);
            ImageCommands.Transition(vk, cmd, copy.Image, level, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                PipelineStageFlags2.None, AccessFlags2.None, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
            var blit = new ImageBlit { SrcSubresource = layer, DstSubresource = layer };
            blit.SrcOffsets[1] = new Offset3D(source.Width, source.Height, 1);
            blit.DstOffsets[1] = new Offset3D(width, height, 1);
            vk.CmdBlitImage(cmd, source.Image, ImageLayout.TransferSrcOptimal, copy.Image, ImageLayout.TransferDstOptimal, 1, in blit,
                shrink ? Filter.Linear : Filter.Nearest);
            ImageCommands.Transition(vk, cmd, source.Image, level, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit, shaders, AccessFlags2.ShaderSampledReadBit);
            ImageCommands.Transition(vk, cmd, copy.Image, level, ImageLayout.TransferDstOptimal, ImageLayout.TransferSrcOptimal,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit);
            var region = new BufferImageCopy { ImageSubresource = layer, ImageExtent = new Extent3D((uint)width, (uint)height, 1) };
            vk.CmdCopyImageToBuffer(cmd, copy.Image, ImageLayout.TransferSrcOptimal, pixels.Handle, 1, in region);
        });
        return new ReadOnlySpan<byte>(pixels.Map(), width * height * 4).ToArray();
    }
}
