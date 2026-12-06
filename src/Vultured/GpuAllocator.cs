using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>A sub-range of a device memory block. Bind resources at <see cref="Offset"/>.</summary>
public readonly unsafe struct GpuAllocation
{
    internal GpuAllocation(GpuAllocator.Block block, ulong offset, ulong size)
    {
        Block = block;
        Offset = offset;
        Size = size;
    }

    internal GpuAllocator.Block Block { get; }
    public DeviceMemory Memory => Block.Memory;
    public ulong Offset { get; }
    public ulong Size { get; }

    /// <summary>Persistently mapped address of this range, or null for memory that is not host visible.</summary>
    public void* Mapped => Block.Mapped == null ? null : (byte*)Block.Mapped + Offset;
}

/// <summary>
/// Sub-allocates large device memory blocks so Vultured stays far below maxMemoryAllocationCount.
/// Host-visible blocks are mapped once and stay mapped.
/// </summary>
public sealed unsafe class GpuAllocator : IDisposable
{
    public const ulong BlockSize = 64UL * 1024 * 1024;

    internal sealed class Block
    {
        public required DeviceMemory Memory { get; init; }
        public required void* Mapped { get; init; }
        public required uint MemoryType { get; init; }
        public required bool Linear { get; init; }
        public required bool DeviceAddress { get; init; }
        /// <summary>Null for a dedicated block, which holds exactly one allocation.</summary>
        public FreeListAllocator? Ranges { get; init; }
    }

    private readonly GraphicsDevice _gd;
    private readonly List<Block> _blocks = [];
    private readonly object _lock = new();

    public int BlockCount { get; private set; }
    public int TotalBlocksCreated { get; private set; }
    public long AllocationCount { get; private set; }

    /// <summary>Allocations made and not yet freed. Stays flat over repeated load and unload cycles unless something leaks.</summary>
    public long LiveAllocations { get; private set; }

    internal GpuAllocator(GraphicsDevice gd) => _gd = gd;

    /// <param name="linear">True for buffers, false for optimal-tiling images. The two live in separate
    /// blocks, which satisfies bufferImageGranularity without per-range padding.</param>
    public GpuAllocation Allocate(MemoryRequirements requirements, MemoryPropertyFlags properties, bool linear,
        bool deviceAddress = false)
    {
        var memoryType = _gd.FindMemoryType(requirements.MemoryTypeBits, properties);
        var hostVisible = properties.HasFlag(MemoryPropertyFlags.HostVisibleBit);
        var size = requirements.Size;
        var alignment = Math.Max(requirements.Alignment, 1);

        lock (_lock)
        {
            AllocationCount++;
            LiveAllocations++;
            // A request this large would waste most of a shared block.
            if (size > BlockSize / 2)
            {
                var dedicated = CreateBlock(memoryType, size, linear, hostVisible, deviceAddress, shared: false);
                return new GpuAllocation(dedicated, 0, size);
            }

            foreach (var block in _blocks)
            {
                if (block.MemoryType != memoryType || block.Linear != linear || block.DeviceAddress != deviceAddress
                    || block.Ranges == null) continue;
                if (block.Ranges.TryAllocate(size, alignment, out var offset))
                    return new GpuAllocation(block, offset, size);
            }

            var created = CreateBlock(memoryType, BlockSize, linear, hostVisible, deviceAddress, shared: true);
            if (!created.Ranges!.TryAllocate(size, alignment, out var first))
                throw new VulkanException("A fresh memory block could not satisfy the allocation.");
            return new GpuAllocation(created, first, size);
        }
    }

    public void Free(in GpuAllocation allocation)
    {
        var block = allocation.Block;
        lock (_lock)
        {
            LiveAllocations--;
            if (block.Ranges == null)
            {
                // Freeing the memory unmaps it implicitly.
                _gd.Vk.FreeMemory(_gd.Device, block.Memory, null);
                _blocks.Remove(block);
                BlockCount--;
                return;
            }
            block.Ranges.Free(allocation.Offset, allocation.Size);
        }
    }

    private Block CreateBlock(uint memoryType, ulong size, bool linear, bool hostVisible, bool deviceAddress, bool shared)
    {
        var flags = new MemoryAllocateFlagsInfo
        {
            SType = StructureType.MemoryAllocateFlagsInfo,
            Flags = MemoryAllocateFlags.DeviceAddressBit,
        };
        var info = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            PNext = deviceAddress ? &flags : null,
            AllocationSize = size,
            MemoryTypeIndex = memoryType,
        };
        _gd.Vk.AllocateMemory(_gd.Device, in info, null, out var memory).ThrowOnError("vkAllocateMemory");
        _gd.SetName(memory, $"Memory block {TotalBlocksCreated} ({(shared ? "shared" : "dedicated")}, type {memoryType})");

        void* mapped = null;
        if (hostVisible)
            _gd.Vk.MapMemory(_gd.Device, memory, 0, size, 0, &mapped).ThrowOnError("vkMapMemory");

        var block = new Block
        {
            Memory = memory,
            Mapped = mapped,
            MemoryType = memoryType,
            Linear = linear,
            DeviceAddress = deviceAddress,
            Ranges = shared ? new FreeListAllocator(size) : null,
        };
        _blocks.Add(block);
        BlockCount++;
        TotalBlocksCreated++;
        return block;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            Log.Info($"GPU memory: {TotalBlocksCreated} device memory blocks for {AllocationCount} resource allocations "
                + $"({BlockCount} live at shutdown, {LiveAllocations} allocations not freed).");
            foreach (var block in _blocks) _gd.Vk.FreeMemory(_gd.Device, block.Memory, null);
            _blocks.Clear();
            BlockCount = 0;
        }
    }
}
