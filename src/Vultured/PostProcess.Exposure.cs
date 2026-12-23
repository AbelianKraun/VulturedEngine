using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>What a view meters its picture with this frame.</summary>
/// <param name="Meter">Null for a picture that is not exposed, such as a debug view of the renderer's data.</param>
/// <param name="Slot">The frame in flight, whose previous picture the GPU has finished.</param>
/// <param name="Seconds">Time the eye adapts over.</param>
internal readonly record struct Metering(ExposureMeter? Meter, int Slot, float Seconds, ulong Frame);

/// <summary>
/// Automatic exposure: each metered frame copies the smallest bloom level, the picture at a 32nd of its size, to a buffer
/// that the CPU measures when the frame's slot comes round again.
/// </summary>
internal sealed unsafe partial class PostProcess
{
    private sealed record Reading(GpuBuffer Buffer)
    {
        /// <summary>The meter the copied picture belongs to and its generation then; null once measured.</summary>
        public ExposureMeter? Meter { get; set; }
        public int Generation { get; set; }
    }

    private readonly Reading?[] _readings = new Reading?[Renderer.FramesInFlight];

    /// <summary>Measures the picture this slot copied last time and adapts to it. Returns the exposure multiplier.</summary>
    private float Meter(in Metering metering, PostProcessSettings settings)
    {
        if (_readings[metering.Slot] is { Meter: { } meter } reading)
        {
            reading.Meter = null;
            var source = _bloom[^1].Extent;
            if (reading.Generation == meter.Generation)
                meter.Measured(ExposureMeter.Measure(new ReadOnlySpan<Half>(reading.Buffer.Map(), (int)(source.Width * source.Height * 4)),
                    (int)source.Width, (int)source.Height, settings.Metering));
        }
        return metering.Meter?.Advance(settings, metering.Seconds, metering.Frame) ?? 1;
    }

    private void CopyForMeter(CommandBuffer cmd, in Metering metering)
    {
        var source = _bloom[^1];
        var reading = _readings[metering.Slot] ??= new(new GpuBuffer(_gd, (ulong)source.Extent.Width * source.Extent.Height * 8,
            BufferUsageFlags.TransferDstBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "Exposure metering"));
        var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
        ImageCommands.Transition(_vk, cmd, source.Image, range, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal,
            PipelineStageFlags2.ColorAttachmentOutputBit | PipelineStageFlags2.FragmentShaderBit, AccessFlags2.ColorAttachmentWriteBit,
            PipelineStageFlags2.CopyBit, AccessFlags2.TransferReadBit);
        var region = new BufferImageCopy
        {
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageExtent = new Extent3D(source.Extent.Width, source.Extent.Height, 1),
        };
        _vk.CmdCopyImageToBuffer(cmd, source.Image, ImageLayout.TransferSrcOptimal, reading.Buffer.Handle, 1, in region);
        ImageCommands.Transition(_vk, cmd, source.Image, range, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.CopyBit, AccessFlags2.None, PipelineStageFlags2.FragmentShaderBit, AccessFlags2.ShaderReadBit);
        var written = new MemoryBarrier2
        {
            SType = StructureType.MemoryBarrier2,
            SrcStageMask = PipelineStageFlags2.CopyBit, SrcAccessMask = AccessFlags2.TransferWriteBit,
            DstStageMask = PipelineStageFlags2.HostBit, DstAccessMask = AccessFlags2.HostReadBit,
        };
        var dependency = new DependencyInfo { SType = StructureType.DependencyInfo, MemoryBarrierCount = 1, PMemoryBarriers = &written };
        _vk.CmdPipelineBarrier2(cmd, in dependency);
        (reading.Meter, reading.Generation) = (metering.Meter, metering.Meter!.Generation);
    }

    private void ReleaseReadings()
    {
        foreach (var reading in _readings) reading?.Buffer.Dispose();
        Array.Clear(_readings);
    }
}
