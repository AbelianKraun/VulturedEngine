using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// The targets of weighted blended transparency and the pass that puts them over the scene. The layers add up in two
/// targets with the scene's sample count, which resolve to one sample each; <see cref="Composite"/> divides them.
/// Views, mirrors and probe faces of one size share their targets, since each one is put over its scene before the next.
/// </summary>
internal sealed unsafe class WeightedTransparencyPass : IDisposable
{
    internal const Format WeightFormat = Format.R16Sfloat;

    /// <summary>Frames a size stays allocated without being drawn, so a mirror or probe that skips frames keeps its targets.</summary>
    private const int KeptFrames = 120;

    private sealed class Targets
    {
        public required RenderTarget Colors, Weights;
        public RenderTarget? MultisampledColors, MultisampledWeights;
        public DescriptorPool Pool;
        public DescriptorSet Set;
        public long LastFrame;
    }

    private readonly GraphicsDevice _gd;
    private readonly SampleCountFlags _samples;
    private readonly DescriptorSetLayout _setLayout;
    private readonly PipelineLayout _layout;
    private readonly Pipeline _composite;
    private readonly Sampler _sampler;
    private readonly Dictionary<(uint Width, uint Height), Targets> _targets = [];
    private Targets? _current;
    private long _frame;
    private Vk Vk => _gd.Vk;

    public WeightedTransparencyPass(GraphicsDevice gd, SampleCountFlags samples)
    {
        _gd = gd;
        _samples = samples;
        var bindings = stackalloc DescriptorSetLayoutBinding[]
        {
            new(0, DescriptorType.CombinedImageSampler, 1, ShaderStageFlags.FragmentBit),
            new(1, DescriptorType.CombinedImageSampler, 1, ShaderStageFlags.FragmentBit),
        };
        var setInfo = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 2,
            PBindings = bindings,
        };
        Vk.CreateDescriptorSetLayout(gd.Device, in setInfo, null, out _setLayout).ThrowOnError("vkCreateDescriptorSetLayout");
        gd.SetName(_setLayout, "Weighted transparency");
        var setLayout = _setLayout;
        var layoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &setLayout,
        };
        Vk.CreatePipelineLayout(gd.Device, in layoutInfo, null, out _layout).ThrowOnError("vkCreatePipelineLayout");
        gd.SetName(_layout, "Weighted transparency");
        var samplerInfo = new SamplerCreateInfo { SType = StructureType.SamplerCreateInfo };
        Vk.CreateSampler(gd.Device, in samplerInfo, null, out _sampler).ThrowOnError("vkCreateSampler");
        gd.SetName(_sampler, "Weighted transparency");
        _composite = PipelineFactory.Create(gd, _layout, new PipelineOptions("fullscreen.vert", "weighted_transparency.frag",
            VertexInput.None, RenderTarget.HdrFormat, samples, CompareOp.Always, Blend: BlendMode.Alpha), "Weighted transparency composite");
    }

    /// <summary>Frees the sizes no view has used for a while.</summary>
    public void BeginFrame()
    {
        _frame++;
        foreach (var (size, targets) in _targets)
        {
            if (_frame - targets.LastFrame <= KeptFrames) continue;
            Release(targets);
            _targets.Remove(size);
        }
    }

    /// <summary>Begins the pass the layers are drawn in, tested against the scene's depth without writing it.</summary>
    public void Begin(CommandBuffer cmd, Extent2D extent, RenderTarget sceneDepth)
    {
        if (!_targets.TryGetValue((extent.Width, extent.Height), out var targets))
            _targets.Add((extent.Width, extent.Height), targets = Create(extent));
        targets.LastFrame = _frame;
        _current = targets;
        var colors = stackalloc RenderingAttachmentInfo[]
        {
            // Nothing covers the scene yet: no colour, no weight, and all of the scene shows.
            Attachment(cmd, targets.Colors, targets.MultisampledColors, new ClearColorValue(0f, 0f, 0f, 1f)),
            Attachment(cmd, targets.Weights, targets.MultisampledWeights, new ClearColorValue(0f, 0f, 0f, 0f)),
        };
        // The pass before may have resolved the depth, which reads it in the colour output stage.
        sceneDepth.BeginWrite(cmd, keepContents: true, afterDepthResolve: _samples != SampleCountFlags.Count1Bit);
        var depth = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = sceneDepth.View,
            ImageLayout = ImageLayout.DepthAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Load,
            StoreOp = AttachmentStoreOp.Store,
        };
        var info = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D(default, extent),
            LayerCount = 1,
            ColorAttachmentCount = 2,
            PColorAttachments = colors,
            PDepthAttachment = &depth,
        };
        Vk.CmdBeginRendering(cmd, in info);
    }

    public void End(CommandBuffer cmd)
    {
        Vk.CmdEndRendering(cmd);
        _current!.Colors.BeginRead(cmd);
        _current.Weights.BeginRead(cmd);
    }

    /// <summary>Puts the layers of the last <see cref="Begin"/> over the scene, inside its pass. Changes descriptor set 0.</summary>
    public void Composite(CommandBuffer cmd)
    {
        var set = _current!.Set;
        Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _composite);
        Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _layout, 0, 1, in set, 0, null);
        Vk.CmdDraw(cmd, 3, 1, 0, 0);
    }

    private static RenderingAttachmentInfo Attachment(CommandBuffer cmd, RenderTarget target, RenderTarget? multisampled, ClearColorValue clear)
    {
        target.BeginWrite(cmd);
        multisampled?.BeginWrite(cmd);
        var info = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = (multisampled ?? target).View,
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = multisampled is null ? AttachmentStoreOp.Store : AttachmentStoreOp.DontCare,
            ClearValue = new ClearValue(clear),
        };
        if (multisampled is null) return info;
        info.ResolveMode = ResolveModeFlags.AverageBit;
        info.ResolveImageView = target.View;
        info.ResolveImageLayout = ImageLayout.ColorAttachmentOptimal;
        return info;
    }

    private Targets Create(Extent2D extent)
    {
        var multisampled = _samples != SampleCountFlags.Count1Bit;
        var targets = new Targets
        {
            Colors = RenderTarget.SampledColor(_gd, extent, RenderTarget.HdrFormat, "Transparent layer colours"),
            Weights = RenderTarget.SampledColor(_gd, extent, WeightFormat, "Transparent layer weights"),
            MultisampledColors = multisampled
                ? RenderTarget.MultisampledColor(_gd, extent, RenderTarget.HdrFormat, _samples, "Multisampled transparent layer colours") : null,
            MultisampledWeights = multisampled
                ? RenderTarget.MultisampledColor(_gd, extent, WeightFormat, _samples, "Multisampled transparent layer weights") : null,
        };
        var size = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, 2);
        var poolInfo = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = 1,
            PoolSizeCount = 1,
            PPoolSizes = &size,
        };
        Vk.CreateDescriptorPool(_gd.Device, in poolInfo, null, out targets.Pool).ThrowOnError("vkCreateDescriptorPool");
        var layout = _setLayout;
        var allocate = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = targets.Pool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout,
        };
        Vk.AllocateDescriptorSets(_gd.Device, in allocate, out targets.Set).ThrowOnError("vkAllocateDescriptorSets");
        var images = stackalloc DescriptorImageInfo[]
        {
            new(_sampler, targets.Colors.View, ImageLayout.ShaderReadOnlyOptimal),
            new(_sampler, targets.Weights.View, ImageLayout.ShaderReadOnlyOptimal),
        };
        var writes = stackalloc WriteDescriptorSet[2];
        for (var i = 0; i < 2; i++)
            writes[i] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = targets.Set,
                DstBinding = (uint)i,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = images + i,
            };
        Vk.UpdateDescriptorSets(_gd.Device, 2, writes, 0, null);
        return targets;
    }

    private void Release(Targets targets)
    {
        var pool = targets.Pool;
        _gd.DeferDestroy(() => Vk.DestroyDescriptorPool(_gd.Device, pool, null));
        targets.Colors.Dispose();
        targets.Weights.Dispose();
        targets.MultisampledColors?.Dispose();
        targets.MultisampledWeights?.Dispose();
    }

    public void Dispose()
    {
        foreach (var targets in _targets.Values) Release(targets);
        _targets.Clear();
        _gd.DeferDestroy(() =>
        {
            Vk.DestroyPipeline(_gd.Device, _composite, null);
            Vk.DestroyPipelineLayout(_gd.Device, _layout, null);
            Vk.DestroyDescriptorSetLayout(_gd.Device, _setLayout, null);
            Vk.DestroySampler(_gd.Device, _sampler, null);
        });
    }
}
