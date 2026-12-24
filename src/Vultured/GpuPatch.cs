using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace Vultured;

/// <summary>Rewrites parts of a device-local buffer that frames in flight may still read, through a staging buffer per frame slot.</summary>
internal sealed unsafe class GpuPatch(GraphicsDevice gd, string name) : IDisposable
{
    private readonly GpuBuffer?[] _staging = new GpuBuffer?[Renderer.FramesInFlight];
    private readonly List<BufferCopy> _copies = [];
    private GpuBuffer? _current;
    private int _used;

    /// <param name="bytes">What the parts take together.</param>
    // The renderer has already waited on this frame slot's fence.
    public void Begin(int frameIndex, int bytes)
    {
        ref var staging = ref _staging[frameIndex];
        if (staging is null || staging.Size < (ulong)bytes)
        {
            var size = Math.Max((ulong)bytes, (staging?.Size ?? 0) * 2);
            staging?.Dispose();
            staging = null;
            staging = new GpuBuffer(gd, size, BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"{name} staging [{frameIndex}]");
        }
        (_current, _used) = (staging, 0);
        _copies.Clear();
    }

    /// <param name="offset">Where the bytes go in the target.</param>
    public void Add(ReadOnlySpan<byte> data, ulong offset)
    {
        data.CopyTo(new Span<byte>(_current!.Map(), (int)_current.Size)[_used..]);
        _copies.Add(new BufferCopy((ulong)_used, offset, (ulong)data.Length));
        _used += data.Length;
    }

    /// <summary>Copies the parts, between the reads of earlier frames and those of this one.</summary>
    public void Record(CommandBuffer cmd, VkBuffer target, PipelineStageFlags2 readers, AccessFlags2 access)
    {
        if (_copies.Count == 0) return;
        Barrier(readers | PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
        fixed (BufferCopy* copies = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_copies))
            gd.Vk.CmdCopyBuffer(cmd, _current!.Handle, target, (uint)_copies.Count, copies);
        Barrier(PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit, readers, access);

        void Barrier(PipelineStageFlags2 from, AccessFlags2 written, PipelineStageFlags2 to, AccessFlags2 read)
        {
            var barrier = new BufferMemoryBarrier2(StructureType.BufferMemoryBarrier2, srcStageMask: from, srcAccessMask: written,
                dstStageMask: to, dstAccessMask: read, srcQueueFamilyIndex: Vk.QueueFamilyIgnored, dstQueueFamilyIndex: Vk.QueueFamilyIgnored,
                buffer: target, offset: 0, size: Vk.WholeSize);
            var dependency = new DependencyInfo(StructureType.DependencyInfo, bufferMemoryBarrierCount: 1, pBufferMemoryBarriers: &barrier);
            gd.Vk.CmdPipelineBarrier2(cmd, in dependency);
        }
    }

    public void Dispose()
    {
        foreach (var staging in _staging) staging?.Dispose();
    }
}
