using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private SubsurfaceTargets? _subsurface;
    private DescriptorSetLayout _subsurfaceLayout;
    private PipelineLayout _subsurfacePipelineLayout;
    private Pipeline _subsurfaceHorizontal, _subsurfaceComposite;

    private float SubsurfaceRadius => _settings.SubsurfaceRadius;
    private float SubsurfaceStrength => _settings.SubsurfaceStrength;
    private bool DrawSubsurface => _needsSubsurface && SubsurfaceRadius > 0 && SubsurfaceStrength > 0;

    private sealed class SubsurfaceTargets(Renderer owner, Extent2D extent)
    {
        public readonly RenderTarget Diffuse = RenderTarget.SampledColor(owner._gd, extent, RenderTarget.HdrFormat, "SSS diffuse light");
        public readonly RenderTarget Horizontal = RenderTarget.SampledColor(owner._gd, extent, RenderTarget.HdrFormat, "SSS horizontal diffusion");
        public readonly RenderTarget? Multisampled = owner._samples == SampleCountFlags.Count1Bit ? null
            : RenderTarget.MultisampledColor(owner._gd, extent, RenderTarget.HdrFormat, owner._samples, "SSS MSAA diffuse light");
        public DescriptorPool Pool;
        public DescriptorSet HorizontalSet;
        public DescriptorSet CompositeSet;

        public void Retire()
        {
            owner._gd.DeferDestroy(() => owner._vk.DestroyDescriptorPool(owner._gd.Device, Pool, null));
            Multisampled?.Dispose();
            Horizontal.Dispose();
            Diffuse.Dispose();
        }
    }

    private void PrepareSubsurface(Extent2D extent, ref SubsurfaceTargets? targets)
    {
        if (_subsurfaceLayout.Handle == 0)
        {
            _subsurfaceLayout = CreateSetLayout(
                (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),
                (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit));
            var layout = _subsurfaceLayout;
            var push = new PushConstantRange(ShaderStageFlags.FragmentBit, 0, (uint)sizeof(Vector4));
            var info = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = 1,
                PSetLayouts = &layout,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &push,
            };
            _vk.CreatePipelineLayout(_gd.Device, in info, null, out _subsurfacePipelineLayout).ThrowOnError("vkCreatePipelineLayout");
            _gd.SetName(_subsurfacePipelineLayout, "SSS diffusion layout");
            var options = new PipelineOptions("fullscreen.vert", "subsurface.frag", VertexInput.None, RenderTarget.HdrFormat);
            _subsurfaceHorizontal = PipelineFactory.Create(_gd, _subsurfacePipelineLayout, options, "SSS horizontal");
            _subsurfaceComposite = PipelineFactory.Create(_gd, _subsurfacePipelineLayout,
                options with { Samples = _samples, Blend = BlendMode.Additive, FragmentVariant = 1 }, "SSS vertical composite");
        }

        if (targets is not null && targets.Diffuse.Extent.Equals(extent)) return;
        targets?.Retire();
        var next = new SubsurfaceTargets(this, extent);
        var size = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, 4);
        var poolInfo = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = 2,
            PoolSizeCount = 1,
            PPoolSizes = &size,
        };
        _vk.CreateDescriptorPool(_gd.Device, in poolInfo, null, out next.Pool).ThrowOnError("vkCreateDescriptorPool");
        _gd.SetName(next.Pool, "SSS view descriptors");
        next.HorizontalSet = AllocateSet(_subsurfaceLayout, next.Pool);
        next.CompositeSet = AllocateSet(_subsurfaceLayout, next.Pool);
        WriteImage(next.HorizontalSet, 0, _sceneDepthSampler, next.Diffuse.View);
        WriteImage(next.HorizontalSet, 1, _sceneDepthSampler, next.Diffuse.View);
        WriteImage(next.CompositeSet, 0, _sceneDepthSampler, next.Diffuse.View);
        WriteImage(next.CompositeSet, 1, _sceneDepthSampler, next.Horizontal.View);
        targets = next;
    }

    private void RecordSubsurface(CommandBuffer cmd, DescriptorSet frameSet, Camera camera,
        RenderTarget sceneColor, RenderTarget sceneDepth, SubsurfaceTargets targets)
    {
        var scope = _profiler.Begin(cmd, "SSS diffuse capture");
        var diffuse = targets.Multisampled ?? targets.Diffuse;
        diffuse.BeginWrite(cmd);
        if (targets.Multisampled is not null) targets.Diffuse.BeginWrite(cmd);
        sceneDepth.BeginDepthTests(cmd, resolved: false);
        var color = SubsurfaceColor(diffuse, AttachmentLoadOp.Clear);
        if (targets.Multisampled is not null)
        {
            color.ResolveMode = ResolveModeFlags.AverageBit;
            color.ResolveImageLayout = ImageLayout.ColorAttachmentOptimal;
            color.ResolveImageView = targets.Diffuse.View;
            color.StoreOp = AttachmentStoreOp.DontCare;
        }
        var depth = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = sceneDepth.View,
            ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal,
            LoadOp = AttachmentLoadOp.Load,
            StoreOp = AttachmentStoreOp.None,
        };
        var rendering = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D(default, sceneColor.Extent),
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &color,
            PDepthAttachment = &depth,
        };
        _vk.CmdBeginRendering(cmd, in rendering);
        SetViewport(cmd, diffuse.Extent);
        Material? material = null;
        Mesh? mesh = null;
        Pipeline bound = default;
        foreach (var batch in _opaqueBatches)
        {
            var surface = batch.Representative.Material;
            if (!UsesSubsurface(surface)) continue;
            var pipeline = LayerPipeline(3, surface.Layers.DoubleSided, EffectiveDisplacement(surface));
            if (pipeline.Handle != bound.Handle)
            {
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline);
                bound = pipeline;
            }
            DrawBatch(cmd, batch, bindMaterial: true, ref material, ref mesh, layered: true);
        }
        _vk.CmdEndRendering(cmd);
        targets.Diffuse.BeginRead(cmd);
        _profiler.End(cmd, scope);

        // Project world units into screen pixels. The sign distinguishes orthographic projection.
        var scale = sceneColor.Extent.Height * 0.5f * SubsurfaceRadius;
        scale = camera.Projection == ProjectionMode.Orthographic
            ? -scale / camera.OrthographicSize : scale / MathF.Tan(camera.FieldOfView * 0.5f);
        var parameters = new Vector4(scale, camera.Near, camera.Far, Math.Clamp(SubsurfaceStrength, 0f, 1f));
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _subsurfacePipelineLayout, 0, 1, in targets.HorizontalSet, 0, null);
        _vk.CmdPushConstants(cmd, _subsurfacePipelineLayout, ShaderStageFlags.FragmentBit, 0,
            (uint)sizeof(Vector4), &parameters);
        rendering.PDepthAttachment = null;

        scope = _profiler.Begin(cmd, "SSS horizontal");
        targets.Horizontal.BeginWrite(cmd);
        color = SubsurfaceColor(targets.Horizontal, AttachmentLoadOp.DontCare);
        _vk.CmdBeginRendering(cmd, in rendering);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _subsurfaceHorizontal);
        _vk.CmdDraw(cmd, 3, 1, 0, 0);
        _vk.CmdEndRendering(cmd);
        targets.Horizontal.BeginRead(cmd);
        _profiler.End(cmd, scope);

        scope = _profiler.Begin(cmd, "SSS vertical composite");
        sceneColor.BeginWrite(cmd, keepContents: true);
        color = SubsurfaceColor(sceneColor, AttachmentLoadOp.Load);
        _vk.CmdBeginRendering(cmd, in rendering);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _subsurfaceComposite);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _subsurfacePipelineLayout, 0, 1, in targets.CompositeSet, 0, null);
        _vk.CmdDraw(cmd, 3, 1, 0, 0);
        _vk.CmdEndRendering(cmd);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in frameSet, 0, null);
        _profiler.End(cmd, scope);
    }

    private static RenderingAttachmentInfo SubsurfaceColor(RenderTarget target, AttachmentLoadOp load) => new()
    {
        SType = StructureType.RenderingAttachmentInfo,
        ImageView = target.View,
        ImageLayout = ImageLayout.ColorAttachmentOptimal,
        LoadOp = load,
        StoreOp = AttachmentStoreOp.Store,
    };

    private void DisposeSubsurface()
    {
        _subsurface?.Retire();
        _vk.DestroyPipeline(_gd.Device, _subsurfaceHorizontal, null);
        _vk.DestroyPipeline(_gd.Device, _subsurfaceComposite, null);
        _vk.DestroyPipelineLayout(_gd.Device, _subsurfacePipelineLayout, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _subsurfaceLayout, null);
    }
}
