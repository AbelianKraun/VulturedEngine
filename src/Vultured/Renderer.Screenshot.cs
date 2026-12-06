using Silk.NET.Vulkan;

namespace Vultured;

// Reads the finished frame back from the swapchain image, so screenshots hold exactly what the renderer drew
// (no window border, no other windows, no desktop scaling).
public sealed unsafe partial class Renderer
{
    private string? _pendingScreenshot;

    /// <summary>Saves the next presented frame, with overlays, to <paramref name="path"/> as a PNG.</summary>
    public void RequestScreenshot(string path) => _pendingScreenshot = path;

    private GpuBuffer BeginCapture()
    {
        var extent = _swapchain.Extent;
        return new GpuBuffer(_gd, (ulong)extent.Width * extent.Height * 4, BufferUsageFlags.TransferDstBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "Screenshot readback");
    }

    /// <summary>Copies the swapchain image into <paramref name="buffer"/> and moves it on to the present layout.</summary>
    private void RecordCapture(CommandBuffer cmd, Image image, GpuBuffer buffer)
    {
        var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
        ImageCommands.Transition(_vk, cmd, image, range,
            ImageLayout.ColorAttachmentOptimal, ImageLayout.TransferSrcOptimal,
            PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit,
            PipelineStageFlags2.CopyBit, AccessFlags2.TransferReadBit);
        var region = new BufferImageCopy
        {
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageExtent = new Extent3D(_swapchain.Extent.Width, _swapchain.Extent.Height, 1),
        };
        _vk.CmdCopyImageToBuffer(cmd, image, ImageLayout.TransferSrcOptimal, buffer.Handle, 1, in region);
        ImageCommands.Transition(_vk, cmd, image, range,
            ImageLayout.TransferSrcOptimal, ImageLayout.PresentSrcKhr,
            PipelineStageFlags2.CopyBit, AccessFlags2.TransferReadBit,
            PipelineStageFlags2.None, AccessFlags2.None);
    }

    /// <summary>Waits for the submitted frame, then writes the PNG. Runs once per screenshot, so the stall is fine.</summary>
    private void FinishCapture(GpuBuffer buffer, in Frame frame)
    {
        var path = _pendingScreenshot!;
        _pendingScreenshot = null;
        _vk.WaitForFences(_gd.Device, 1, in frame.InFlight, true, ulong.MaxValue);

        var extent = _swapchain.Extent;
        var swapRedBlue = _swapchain.Format switch
        {
            Format.B8G8R8A8Srgb or Format.B8G8R8A8Unorm => true,
            Format.R8G8B8A8Srgb or Format.R8G8B8A8Unorm => false,
            var other => throw new NotSupportedException($"Screenshots do not support the swapchain format {other}."),
        };
        var pixels = new byte[buffer.Size];
        new ReadOnlySpan<byte>(buffer.Map(), pixels.Length).CopyTo(pixels);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (swapRedBlue) (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
            pixels[i + 3] = 255; // The window is opaque; whatever the surface left in alpha is not content.
        }
        PngEncoder.Save(path, (int)extent.Width, (int)extent.Height, pixels);
        buffer.Dispose();
        Log.Info($"Screenshot: {path} ({extent.Width}x{extent.Height})");
    }
}
