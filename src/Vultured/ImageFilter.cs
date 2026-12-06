using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>Records image filters with one descriptor set per draw and in-flight slot.</summary>
internal sealed unsafe class ImageFilter : IDisposable
{
    internal readonly record struct Input(ImageView View, Sampler Sampler);
    internal readonly record struct Parameters(Vector4 Values, Vector4 Extra = default, Vector4 Lens = default);
    private const int Bindings = 4;
    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly DescriptorSetLayout _setLayout;
    private readonly PipelineLayout _layout;
    private readonly DescriptorPool _pool;
    private readonly DescriptorSet[,] _sets;
    private readonly List<Pipeline> _pipelines = [];

    internal Sampler Linear { get; }
    internal Sampler Nearest { get; }

    internal ImageFilter(GraphicsDevice gd, int drawsPerFrame, int frames)
    {
        _gd = gd;
        _vk = gd.Vk;
        var bindings = stackalloc DescriptorSetLayoutBinding[Bindings];
        for (uint i = 0; i < Bindings; i++)
            bindings[i] = new(i, DescriptorType.CombinedImageSampler, 1, ShaderStageFlags.FragmentBit);
        var setInfo = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = Bindings, PBindings = bindings,
        };
        _vk.CreateDescriptorSetLayout(gd.Device, in setInfo, null, out _setLayout).ThrowOnError("vkCreateDescriptorSetLayout (image filter)");
        var layout = _setLayout;
        var push = new PushConstantRange(ShaderStageFlags.FragmentBit, 0, (uint)sizeof(Parameters));
        var layoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 1, PSetLayouts = &layout,
            PushConstantRangeCount = 1, PPushConstantRanges = &push,
        };
        _vk.CreatePipelineLayout(gd.Device, in layoutInfo, null, out _layout).ThrowOnError("vkCreatePipelineLayout (image filter)");

        var count = (uint)(frames * drawsPerFrame);
        var size = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, count * Bindings);
        var poolInfo = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo, MaxSets = count, PoolSizeCount = 1, PPoolSizes = &size,
        };
        _vk.CreateDescriptorPool(gd.Device, in poolInfo, null, out _pool).ThrowOnError("vkCreateDescriptorPool (image filter)");
        _sets = new DescriptorSet[frames, drawsPerFrame];
        var allocate = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = _pool, DescriptorSetCount = 1, PSetLayouts = &layout,
        };
        for (var frame = 0; frame < frames; frame++)
            for (var draw = 0; draw < drawsPerFrame; draw++)
                _vk.AllocateDescriptorSets(gd.Device, in allocate, out _sets[frame, draw]).ThrowOnError("vkAllocateDescriptorSets (image filter)");

        Linear = CreateSampler(Filter.Linear);
        Nearest = CreateSampler(Filter.Nearest);
    }

    private Sampler CreateSampler(Filter filter)
    {
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo, MagFilter = filter, MinFilter = filter,
            AddressModeU = SamplerAddressMode.ClampToEdge, AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
        };
        _vk.CreateSampler(_gd.Device, in info, null, out var sampler).ThrowOnError("vkCreateSampler (image filter)");
        return sampler;
    }

    internal Pipeline CreatePipeline(string shader, Format format, int variant, string name)
    {
        var pipeline = PipelineFactory.Create(_gd, _layout,
            new PipelineOptions("fullscreen.vert", shader, VertexInput.None, format, FragmentVariant: variant), name);
        _pipelines.Add(pipeline);
        return pipeline;
    }

    internal void Draw(CommandBuffer cmd, int frame, int draw, Pipeline pipeline, RenderTarget target,
        Parameters parameters, params ReadOnlySpan<Input> inputs)
    {
        var set = _sets[frame, draw];
        var images = stackalloc DescriptorImageInfo[Bindings];
        var writes = stackalloc WriteDescriptorSet[Bindings];
        for (uint i = 0; i < Bindings; i++)
        {
            var input = i < inputs.Length ? inputs[(int)i] : inputs[0];
            images[i] = new(input.Sampler, input.View, ImageLayout.ShaderReadOnlyOptimal);
            writes[i] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = i,
                DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, PImageInfo = &images[i],
            };
        }
        _vk.UpdateDescriptorSets(_gd.Device, Bindings, writes, 0, null);

        target.BeginWrite(cmd);
        var attachment = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo, ImageView = target.View,
            ImageLayout = ImageLayout.ColorAttachmentOptimal, LoadOp = AttachmentLoadOp.DontCare, StoreOp = AttachmentStoreOp.Store,
        };
        var rendering = new RenderingInfo
        {
            SType = StructureType.RenderingInfo, RenderArea = new Rect2D(default, target.Extent),
            LayerCount = 1, ColorAttachmentCount = 1, PColorAttachments = &attachment,
        };
        _vk.CmdBeginRendering(cmd, in rendering);
        var viewport = new Viewport(0, 0, target.Extent.Width, target.Extent.Height, 0, 1);
        _vk.CmdSetViewport(cmd, 0, 1, in viewport);
        _vk.CmdSetScissor(cmd, 0, 1, in rendering.RenderArea);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _layout, 0, 1, in set, 0, null);
        _vk.CmdPushConstants(cmd, _layout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(Parameters), &parameters);
        _vk.CmdDraw(cmd, 3, 1, 0, 0);
        _vk.CmdEndRendering(cmd);
        target.BeginRead(cmd);
    }

    public void Dispose()
    {
        _gd.DeferDestroy(() =>
        {
            foreach (var pipeline in _pipelines) _vk.DestroyPipeline(_gd.Device, pipeline, null);
            _vk.DestroyDescriptorPool(_gd.Device, _pool, null);
            _vk.DestroyPipelineLayout(_gd.Device, _layout, null);
            _vk.DestroyDescriptorSetLayout(_gd.Device, _setLayout, null);
            _vk.DestroySampler(_gd.Device, Linear, null);
            _vk.DestroySampler(_gd.Device, Nearest, null);
        });
    }
}
