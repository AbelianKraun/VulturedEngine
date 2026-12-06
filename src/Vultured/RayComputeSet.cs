using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>Per-frame compute descriptors. Set zero shares the renderer's view and light data.</summary>
internal sealed unsafe class RayComputeSet : IDisposable
{
    private readonly GraphicsDevice _gd;
    private readonly DescriptorSetLayout _setLayout;
    private readonly DescriptorPool _pool;
    private readonly DescriptorSet[] _sets = new DescriptorSet[Renderer.FramesInFlight];
    public PipelineLayout Layout { get; }

    public RayComputeSet(GraphicsDevice gd, DescriptorSetLayout frameLayout, uint pushBytes,
        string name, params DescriptorType[] types)
        : this(gd, frameLayout, default, pushBytes, name, types)
    { }

    public RayComputeSet(GraphicsDevice gd, DescriptorSetLayout frameLayout, DescriptorSetLayout materialLayout, uint pushBytes,
        string name, params DescriptorType[] types)
    {
        _gd = gd;
        var bindings = stackalloc DescriptorSetLayoutBinding[types.Length];
        for (var i = 0; i < types.Length; i++)
            bindings[i] = new DescriptorSetLayoutBinding((uint)i, types[i], 1, ShaderStageFlags.ComputeBit);
        var setInfo = new DescriptorSetLayoutCreateInfo(StructureType.DescriptorSetLayoutCreateInfo,
            bindingCount: (uint)types.Length, pBindings: bindings);
        gd.Vk.CreateDescriptorSetLayout(gd.Device, in setInfo, null, out _setLayout)
            .ThrowOnError("vkCreateDescriptorSetLayout " + name);
        gd.SetName(_setLayout, name);
        var layouts = stackalloc DescriptorSetLayout[] { frameLayout, _setLayout, materialLayout };
        var push = new PushConstantRange(ShaderStageFlags.ComputeBit, 0, pushBytes);
        var layoutInfo = new PipelineLayoutCreateInfo(StructureType.PipelineLayoutCreateInfo,
            setLayoutCount: materialLayout.Handle == 0 ? 2u : 3u, pSetLayouts: layouts,
            pushConstantRangeCount: 1, pPushConstantRanges: &push);
        gd.Vk.CreatePipelineLayout(gd.Device, in layoutInfo, null, out var layout).ThrowOnError("vkCreatePipelineLayout " + name);
        Layout = layout;
        gd.SetName(Layout, name);

        var sizes = types.GroupBy(type => type)
            .Select(group => new DescriptorPoolSize(group.Key, (uint)group.Count() * Renderer.FramesInFlight)).ToArray();
        fixed (DescriptorPoolSize* pSizes = sizes)
        {
            var poolInfo = new DescriptorPoolCreateInfo(StructureType.DescriptorPoolCreateInfo,
                maxSets: Renderer.FramesInFlight, poolSizeCount: (uint)sizes.Length, pPoolSizes: pSizes);
            gd.Vk.CreateDescriptorPool(gd.Device, in poolInfo, null, out _pool).ThrowOnError("vkCreateDescriptorPool " + name);
        }
        gd.SetName(_pool, name);
        for (var i = 0; i < _sets.Length; i++)
        {
            var setLayout = _setLayout;
            var allocate = new DescriptorSetAllocateInfo(StructureType.DescriptorSetAllocateInfo,
                descriptorPool: _pool, descriptorSetCount: 1, pSetLayouts: &setLayout);
            gd.Vk.AllocateDescriptorSets(gd.Device, in allocate, out _sets[i]).ThrowOnError("vkAllocateDescriptorSets " + name);
            gd.SetName(_sets[i], $"{name} {i}");
        }
    }

    public void Acceleration(int slot, uint binding, AccelerationStructureKHR top)
    {
        var asWrite = new WriteDescriptorSetAccelerationStructureKHR(StructureType.WriteDescriptorSetAccelerationStructureKhr,
            accelerationStructureCount: 1, pAccelerationStructures: &top);
        var write = Write(slot, binding, DescriptorType.AccelerationStructureKhr);
        write.PNext = &asWrite;
        _gd.Vk.UpdateDescriptorSets(_gd.Device, 1, &write, 0, null);
    }

    public void Image(int slot, uint binding, ImageView view, Sampler sampler = default)
    {
        var storage = sampler.Handle == 0;
        var write = Write(slot, binding, storage ? DescriptorType.StorageImage : DescriptorType.CombinedImageSampler);
        var image = new DescriptorImageInfo(sampler, view, storage ? ImageLayout.General : ImageLayout.ShaderReadOnlyOptimal);
        write.PImageInfo = &image;
        _gd.Vk.UpdateDescriptorSets(_gd.Device, 1, &write, 0, null);
    }

    private WriteDescriptorSet Write(int slot, uint binding, DescriptorType type) =>
        new(StructureType.WriteDescriptorSet, dstSet: _sets[slot], dstBinding: binding, descriptorCount: 1, descriptorType: type);

    public void Dispatch<T>(CommandBuffer cmd, int slot, DescriptorSet frameSet, Pipeline pipeline, in T constants,
        uint groupsX, uint groupsY = 1, uint groupsZ = 1, DescriptorSet materials = default) where T : unmanaged
    {
        var sets = stackalloc DescriptorSet[] { frameSet, _sets[slot], materials };
        _gd.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, pipeline);
        _gd.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, Layout, 0, materials.Handle == 0 ? 2u : 3u, sets, 0, null);
        fixed (T* pConstants = &constants)
            _gd.Vk.CmdPushConstants(cmd, Layout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(T), pConstants);
        _gd.Vk.CmdDispatch(cmd, groupsX, groupsY, groupsZ);
    }

    public void Dispose()
    {
        _gd.DeferDestroy(() =>
        {
            _gd.Vk.DestroyDescriptorPool(_gd.Device, _pool, null);
            _gd.Vk.DestroyPipelineLayout(_gd.Device, Layout, null);
            _gd.Vk.DestroyDescriptorSetLayout(_gd.Device, _setLayout, null);
        });
    }
}
