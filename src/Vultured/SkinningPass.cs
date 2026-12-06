using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using Buffer = Silk.NET.Vulkan.Buffer;

namespace Vultured;

internal sealed unsafe class SkinningPass : IDisposable
{
    private const uint GroupSize = 64;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Dispatch(uint VertexCount, uint PaletteStart);

    private sealed class Frame
    {
        public GpuBuffer? Palette;
        public GpuBuffer? Output;
        public DescriptorPool Pool;
        public uint PoolCapacity;
        public readonly Dictionary<(Mesh Mesh, SkinPose Pose), ulong> Offsets = [];
    }

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly DescriptorSetLayout _setLayout;
    private readonly PipelineLayout _layout;
    private readonly Pipeline _pipeline;
    private readonly Frame[] _frames;
    private readonly uint _maxRange;
    private readonly uint _maxGroupsX;

    public SkinFramePacking Packing { get; }

    public SkinningPass(GraphicsDevice gd, int frameCount)
    {
        _gd = gd;
        _vk = gd.Vk;
        _frames = Enumerable.Range(0, frameCount).Select(_ => new Frame()).ToArray();
        _vk.GetPhysicalDeviceProperties(gd.PhysicalDevice, out var properties);
        _maxRange = properties.Limits.MaxStorageBufferRange;
        _maxGroupsX = properties.Limits.MaxComputeWorkGroupCount[0];
        Packing = new SkinFramePacking(Math.Max(4ul, properties.Limits.MinStorageBufferOffsetAlignment));

        var bindings = stackalloc DescriptorSetLayoutBinding[3];
        for (uint binding = 0; binding < 3; binding++)
            bindings[binding] = new DescriptorSetLayoutBinding(binding, DescriptorType.StorageBuffer, 1, ShaderStageFlags.ComputeBit);
        var setInfo = new DescriptorSetLayoutCreateInfo(StructureType.DescriptorSetLayoutCreateInfo,
            bindingCount: 3, pBindings: bindings);
        _vk.CreateDescriptorSetLayout(gd.Device, in setInfo, null, out _setLayout)
            .ThrowOnError("vkCreateDescriptorSetLayout (skinning)");
        gd.SetName(_setLayout, "Skinning descriptors");

        var setLayout = _setLayout;
        var push = new PushConstantRange(ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Dispatch));
        var layoutInfo = new PipelineLayoutCreateInfo(StructureType.PipelineLayoutCreateInfo,
            setLayoutCount: 1, pSetLayouts: &setLayout, pushConstantRangeCount: 1, pPushConstantRanges: &push);
        _vk.CreatePipelineLayout(gd.Device, in layoutInfo, null, out _layout).ThrowOnError("vkCreatePipelineLayout (skinning)");
        gd.SetName(_layout, "Skinning pipeline layout");

        var shader = ShaderCompiler.CompileEmbedded(gd, "skinning.comp", ShaderKind.ComputeShader);
        var main = SilkMarshal.StringToPtr("main");
        try
        {
            var stage = new PipelineShaderStageCreateInfo(StructureType.PipelineShaderStageCreateInfo,
                stage: ShaderStageFlags.ComputeBit, module: shader, pName: (byte*)main);
            var info = new ComputePipelineCreateInfo(StructureType.ComputePipelineCreateInfo, stage: stage, layout: _layout);
            _vk.CreateComputePipelines(gd.Device, gd.PipelineCache, 1, in info, null, out _pipeline)
                .ThrowOnError("vkCreateComputePipelines (skinning)");
            gd.SetName(_pipeline, "Skinning compute");
        }
        finally
        {
            SilkMarshal.Free(main);
            _vk.DestroyShaderModule(gd.Device, shader, null);
        }
    }

    /// <summary>Called after waiting for this frame slot's fence.</summary>
    public void Prepare(int index)
    {
        var frame = _frames[index];
        frame.Offsets.Clear();
        if (Packing.Jobs.Count == 0) return;
        foreach (var (key, job) in Packing.Jobs)
            frame.Offsets.Add(key, job.VertexOffset);
        foreach (var (mesh, _) in Packing.Jobs.Keys)
            if (mesh.Skin!.Source.Size > _maxRange)
                throw new InvalidOperationException("The skinned mesh exceeds the GPU's storage buffer range.");
        var paletteBytes = (ulong)Packing.JointCount * (uint)sizeof(Matrix4x4);
        EnsureCapacity(ref frame.Palette, paletteBytes, _maxRange, BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"Skinning palettes {index}");
        Packing.WritePalettes(new Span<Matrix4x4>(frame.Palette!.Map(), Packing.JointCount));
        EnsureCapacity(ref frame.Output, Packing.OutputSize, ulong.MaxValue,
            BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit | RayGeometry.Usage(_gd),
            MemoryPropertyFlags.DeviceLocalBit, $"Skinned vertices {index}");
        EnsurePool(frame, (uint)Packing.Jobs.Count, index);
    }

    public (Buffer Handle, ulong Offset) Vertices(int index, in RenderItem item) =>
        (_frames[index].Output!.Handle, Packing.OutputOffset(item));

    public ulong VertexAddress(int index, in RenderItem item) =>
        _frames[index].Output!.DeviceAddress + Packing.OutputOffset(item);

    public (Buffer Handle, ulong Offset) PreviousVertices(int index, in RenderItem item)
    {
        var previous = _frames[(index + _frames.Length - 1) % _frames.Length];
        return previous.Offsets.TryGetValue((item.Mesh, item.Skin!), out var offset)
            ? (previous.Output!.Handle, offset) : Vertices(index, in item);
    }

    public void Record(CommandBuffer cmd, int index, GpuProfiler profiler)
    {
        if (Packing.Jobs.Count == 0) return;
        var scope = profiler.Begin(cmd, "Skinning");
        var frame = _frames[index];
        // The last frame may still be reading this slot's vertices for motion reconstruction.
        // Transfer also covers initial uploads of bind-pose vertices.
        Barrier(cmd, PipelineStageFlags2.TransferBit | PipelineStageFlags2.VertexAttributeInputBit,
            AccessFlags2.TransferWriteBit | AccessFlags2.VertexAttributeReadBit, PipelineStageFlags2.ComputeShaderBit,
            AccessFlags2.ShaderStorageReadBit | AccessFlags2.ShaderStorageWriteBit);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _pipeline);
        foreach (var (key, job) in Packing.Jobs)
        {
            var geometry = key.Mesh.Skin!;
            var set = CreateSet(frame, geometry, job.VertexOffset);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _layout, 0, 1, in set, 0, null);
            var constants = new Dispatch((uint)geometry.VertexCount, (uint)job.PaletteStart);
            _vk.CmdPushConstants(cmd, _layout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Dispatch), &constants);
            var groups = (constants.VertexCount + GroupSize - 1) / GroupSize;
            var groupsX = Math.Min(groups, _maxGroupsX);
            _vk.CmdDispatch(cmd, groupsX, (groups + groupsX - 1) / groupsX, 1);
        }
        Barrier(cmd, PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderStorageWriteBit,
            PipelineStageFlags2.VertexAttributeInputBit, AccessFlags2.VertexAttributeReadBit);
        profiler.End(cmd, scope);
    }

    private void EnsureCapacity(ref GpuBuffer? buffer, ulong size, ulong limit, BufferUsageFlags usage,
        MemoryPropertyFlags memory, string name)
    {
        if (size > limit) throw new InvalidOperationException($"{name} requires {size} bytes, above the GPU limit of {limit}.");
        if (buffer is not null && buffer.Size >= size) return;
        var replacement = new GpuBuffer(_gd, Math.Max(size, Math.Min((buffer?.Size ?? 0) * 2, limit)), usage, memory, name);
        buffer?.Dispose();
        buffer = replacement;
    }

    private void EnsurePool(Frame frame, uint count, int index)
    {
        if (frame.PoolCapacity >= count)
        {
            _vk.ResetDescriptorPool(_gd.Device, frame.Pool, 0).ThrowOnError("vkResetDescriptorPool (skinning)");
            return;
        }
        var capacity = Math.Max(count, frame.PoolCapacity * 2);
        var size = new DescriptorPoolSize(DescriptorType.StorageBuffer, capacity * 3);
        var info = new DescriptorPoolCreateInfo(StructureType.DescriptorPoolCreateInfo,
            maxSets: capacity, poolSizeCount: 1, pPoolSizes: &size);
        _vk.CreateDescriptorPool(_gd.Device, in info, null, out var replacement).ThrowOnError("vkCreateDescriptorPool (skinning)");
        if (frame.Pool.Handle != 0) _vk.DestroyDescriptorPool(_gd.Device, frame.Pool, null);
        frame.Pool = replacement;
        frame.PoolCapacity = capacity;
        _gd.SetName(replacement, $"Skinning descriptor pool {index}");
    }

    private DescriptorSet CreateSet(Frame frame, SkinGeometry geometry, ulong offset)
    {
        var outputBytes = (ulong)geometry.VertexCount * (uint)sizeof(Vertex);
        var layout = _setLayout;
        var info = new DescriptorSetAllocateInfo(StructureType.DescriptorSetAllocateInfo,
            descriptorPool: frame.Pool, descriptorSetCount: 1, pSetLayouts: &layout);
        _vk.AllocateDescriptorSets(_gd.Device, in info, out var set).ThrowOnError("vkAllocateDescriptorSets (skinning)");
        _gd.SetName(set, "Skinning dispatch");
        var buffers = stackalloc DescriptorBufferInfo[3]
        {
            new(geometry.Source.Handle, 0, geometry.Source.Size),
            new(frame.Output!.Handle, offset, outputBytes),
            new(frame.Palette!.Handle, 0, (ulong)Packing.JointCount * (uint)sizeof(Matrix4x4)),
        };
        var writes = stackalloc WriteDescriptorSet[3];
        for (uint binding = 0; binding < 3; binding++)
            writes[binding] = new WriteDescriptorSet(StructureType.WriteDescriptorSet, dstSet: set,
                dstBinding: binding, descriptorCount: 1, descriptorType: DescriptorType.StorageBuffer, pBufferInfo: &buffers[binding]);
        _vk.UpdateDescriptorSets(_gd.Device, 3, writes, 0, null);
        return set;
    }

    private void Barrier(CommandBuffer cmd, PipelineStageFlags2 sourceStage, AccessFlags2 sourceAccess,
        PipelineStageFlags2 destinationStage, AccessFlags2 destinationAccess)
    {
        var barrier = new MemoryBarrier2(StructureType.MemoryBarrier2, srcStageMask: sourceStage, srcAccessMask: sourceAccess,
            dstStageMask: destinationStage, dstAccessMask: destinationAccess);
        var dependency = new DependencyInfo(StructureType.DependencyInfo, memoryBarrierCount: 1, pMemoryBarriers: &barrier);
        _vk.CmdPipelineBarrier2(cmd, in dependency);
    }

    public void Dispose()
    {
        foreach (var frame in _frames)
        {
            frame.Output?.Dispose();
            frame.Palette?.Dispose();
            if (frame.Pool.Handle != 0) _vk.DestroyDescriptorPool(_gd.Device, frame.Pool, null);
        }
        _vk.DestroyPipeline(_gd.Device, _pipeline, null);
        _vk.DestroyPipelineLayout(_gd.Device, _layout, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _setLayout, null);
    }
}
