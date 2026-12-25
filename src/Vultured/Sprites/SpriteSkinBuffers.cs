using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// The GPU half of the sprite rigs: for each view the vertices and indices of their parts, and as set 3 the colours and bones
/// that sprite_skin.vert reads. A slot is made on the first rig a view draws, so a scene without any costs nothing.
/// </summary>
internal sealed unsafe class SpriteSkinBuffers : IDisposable
{
    private sealed class Slot
    {
        public GpuBuffer? Vertices, Indices, Data;
        public DescriptorPool Pool;
        public DescriptorSet Set;
    }

    private readonly GraphicsDevice _gd;
    private readonly List<Slot> _slots = [];

    public DescriptorSetLayout SetLayout { get; }

    public SpriteSkinBuffers(GraphicsDevice gd)
    {
        _gd = gd;
        var binding = new DescriptorSetLayoutBinding(0, DescriptorType.StorageBuffer, 1, ShaderStageFlags.VertexBit);
        var info = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = 1, PBindings = &binding };
        gd.Vk.CreateDescriptorSetLayout(gd.Device, in info, null, out var layout).ThrowOnError("vkCreateDescriptorSetLayout (sprite rigs)");
        SetLayout = layout;
    }

    public void Prepare(int slotIndex, SpriteBatcher batcher)
    {
        if (batcher.SkinIndices.IsEmpty) return;
        while (_slots.Count <= slotIndex) _slots.Add(new Slot());
        var slot = _slots[slotIndex];
        Write(ref slot.Vertices, batcher.SkinVertices, BufferUsageFlags.VertexBufferBit, "Sprite rig vertices");
        Write(ref slot.Indices, batcher.SkinIndices, BufferUsageFlags.IndexBufferBit, "Sprite rig indices");
        if (Write(ref slot.Data, batcher.SkinData, BufferUsageFlags.StorageBufferBit, "Sprite rig bones")) WriteSet(slot);
    }

    /// <summary>Binds the buffers of a slot that <see cref="Prepare"/> filled. The vertices take the place of the sprites' instances.</summary>
    public void Bind(CommandBuffer cmd, int slotIndex, PipelineLayout layout)
    {
        var slot = _slots[slotIndex];
        var (vertices, set) = (slot.Vertices!.Handle, slot.Set);
        ulong offset = 0;
        _gd.Vk.CmdBindVertexBuffers(cmd, 0, 1, in vertices, in offset);
        _gd.Vk.CmdBindIndexBuffer(cmd, slot.Indices!.Handle, 0, IndexType.Uint32);
        _gd.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, layout, 3, 1, in set, 0, null);
    }

    /// <summary>Makes room and copies the data. True when the buffer is a new one.</summary>
    private bool Write<T>(ref GpuBuffer? buffer, ReadOnlySpan<T> data, BufferUsageFlags usage, string name) where T : unmanaged
    {
        var bytes = (ulong)data.Length * (uint)sizeof(T);
        var grown = buffer is null || buffer.Size < bytes;
        if (grown)
        {
            var larger = new GpuBuffer(_gd, Math.Max(bytes, (buffer?.Size ?? 8192) * 2), usage,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, name);
            buffer?.Dispose();
            buffer = larger;
        }
        buffer!.Write(data);
        return grown;
    }

    private void WriteSet(Slot slot)
    {
        if (slot.Pool.Handle == 0)
        {
            var size = new DescriptorPoolSize(DescriptorType.StorageBuffer, 1);
            var pool = new DescriptorPoolCreateInfo { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PoolSizeCount = 1, PPoolSizes = &size };
            _gd.Vk.CreateDescriptorPool(_gd.Device, in pool, null, out slot.Pool).ThrowOnError("vkCreateDescriptorPool (sprite rigs)");
            var layout = SetLayout;
            var allocate = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = slot.Pool, DescriptorSetCount = 1, PSetLayouts = &layout,
            };
            _gd.Vk.AllocateDescriptorSets(_gd.Device, in allocate, out slot.Set).ThrowOnError("vkAllocateDescriptorSets (sprite rigs)");
        }
        var buffer = new DescriptorBufferInfo(slot.Data!.Handle, 0, slot.Data.Size);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstSet = slot.Set, DstBinding = 0, DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &buffer,
        };
        _gd.Vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
    }

    public void ReleaseSlots(int keep)
    {
        for (var index = _slots.Count - 1; index >= keep; index--)
        {
            var slot = _slots[index];
            slot.Vertices?.Dispose();
            slot.Indices?.Dispose();
            slot.Data?.Dispose();
            var (gd, pool) = (_gd, slot.Pool);
            if (pool.Handle != 0) gd.DeferDestroy(() => gd.Vk.DestroyDescriptorPool(gd.Device, pool, null));
            _slots.RemoveAt(index);
        }
    }

    public void Dispose()
    {
        ReleaseSlots(0);
        _gd.Vk.DestroyDescriptorSetLayout(_gd.Device, SetLayout, null);
    }
}
