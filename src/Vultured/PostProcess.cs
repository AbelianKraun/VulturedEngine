using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// Turns the HDR scene image into the final picture: adds sun shafts and a lens flare, then bloom from a chain of
/// progressively smaller blurred copies, then tone-maps into the swapchain image.
/// </summary>
internal sealed unsafe partial class PostProcess : IDisposable
{
    private const int BloomLevels = PostUniforms.BloomLevels;

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly GpuProfiler _profiler;
    private readonly DescriptorSetLayout _setLayout;
    private readonly DescriptorPool _descriptorPool;
    private readonly PipelineLayout _pipelineLayout;
    // Set 0 is the picture as for every pass, set 1 the colour table.
    private readonly PipelineLayout _toneLayout;
    private readonly Sampler _sampler;
    internal Sampler Sampler => _sampler;
    private readonly Pipeline _downsample;
    private readonly Pipeline _upsample;
    private readonly Pipeline _toneMap;
    private readonly Pipeline _fxaa;
    private readonly Pipeline _pixelUpscale;
    private readonly Format _outputFormat;
    private readonly bool _ownsPipelines;
    private readonly DescriptorSet _ldrSet;
    // One per frame in flight: the colour table may change while an earlier frame still reads the last one.
    private readonly DescriptorSet[] _lutSets = new DescriptorSet[Renderer.FramesInFlight];
    private RenderTarget _ldr = null!;
    private ulong _frame;
    private LensEffects? _lensEffects;

    internal void RecordLensEffects(CommandBuffer cmd, int frame, RenderTarget depth, RenderTarget surface,
        PostProcessSettings settings, Camera camera, float frameSeconds)
    {
        _lensEffects ??= new LensEffects(_gd, Hdr.Extent);
        _lensEffects.Record(cmd, frame, Hdr, depth, surface, settings, camera, frameSeconds, _profiler);
    }

    internal void ReleaseLensEffects()
    {
        _lensEffects?.Dispose();
        _lensEffects = null;
    }

    private readonly Pipeline _sunMask;
    private readonly Pipeline _godRays;
    private readonly Pipeline _lensFlare;
    private readonly DescriptorSet _maskSet;
    private RenderTarget _mask = null!;
    private readonly DescriptorSet _hdrSet;
    private readonly DescriptorSet[] _bloomSets = new DescriptorSet[BloomLevels];
    private readonly RenderTarget[] _bloom = new RenderTarget[BloomLevels];

    /// <summary>The image the scene is drawn (or resolved) into.</summary>
    public RenderTarget Hdr { get; private set; } = null!;

    public PostProcess(GraphicsDevice gd, Extent2D extent, Format outputFormat, GpuProfiler profiler)
    {
        _gd = gd;
        _vk = gd.Vk;
        _profiler = profiler;
        _ownsPipelines = true;

        var binding = new DescriptorSetLayoutBinding
        {
            Binding = 0,
            DescriptorType = DescriptorType.CombinedImageSampler,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.FragmentBit,
        };
        var setLayoutInfo = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 1,
            PBindings = &binding,
        };
        _vk.CreateDescriptorSetLayout(gd.Device, in setLayoutInfo, null, out _setLayout)
            .ThrowOnError("vkCreateDescriptorSetLayout");

        _outputFormat = outputFormat;

        var pushConstants = new PushConstantRange(ShaderStageFlags.FragmentBit, 0, (uint)sizeof(PushValues));
        var setLayout = _setLayout;
        var layoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &setLayout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &pushConstants,
        };
        _vk.CreatePipelineLayout(gd.Device, in layoutInfo, null, out _pipelineLayout)
            .ThrowOnError("vkCreatePipelineLayout");

        var toneConstants = new PushConstantRange(ShaderStageFlags.FragmentBit, 0, (uint)sizeof(ToneValues));
        var toneSets = stackalloc DescriptorSetLayout[] { _setLayout, _setLayout };
        layoutInfo.SetLayoutCount = 2;
        layoutInfo.PSetLayouts = toneSets;
        layoutInfo.PPushConstantRanges = &toneConstants;
        _vk.CreatePipelineLayout(gd.Device, in layoutInfo, null, out _toneLayout).ThrowOnError("vkCreatePipelineLayout");

        var samplerInfo = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
        };
        _vk.CreateSampler(gd.Device, in samplerInfo, null, out _sampler).ThrowOnError("vkCreateSampler");

        _downsample = PipelineFactory.Create(gd, _pipelineLayout, new PipelineOptions(
            "fullscreen.vert", "bloom_down.frag", VertexInput.None, RenderTarget.HdrFormat));
        _upsample = PipelineFactory.Create(gd, _pipelineLayout, new PipelineOptions(
            "fullscreen.vert", "bloom_up.frag", VertexInput.None, RenderTarget.HdrFormat, Blend: BlendMode.Additive));
        _toneMap = PipelineFactory.Create(gd, _toneLayout, new PipelineOptions(
            "fullscreen.vert", "tonemap.frag", VertexInput.None, outputFormat));
        _fxaa = PipelineFactory.Create(gd, _pipelineLayout, new PipelineOptions(
            "fullscreen.vert", "fxaa.frag", VertexInput.None, outputFormat));
        _pixelUpscale = PipelineFactory.Create(gd, _pipelineLayout, new PipelineOptions(
            "fullscreen.vert", "pixel_upscale.frag", VertexInput.None, outputFormat));
        _sunMask = PipelineFactory.Create(gd, _pipelineLayout, new PipelineOptions(
            "fullscreen.vert", "sun_mask.frag", VertexInput.None, RenderTarget.HdrFormat));
        _godRays = PipelineFactory.Create(gd, _pipelineLayout, new PipelineOptions(
            "fullscreen.vert", "god_rays.frag", VertexInput.None, RenderTarget.HdrFormat, Blend: BlendMode.Additive));
        _lensFlare = PipelineFactory.Create(gd, _pipelineLayout, new PipelineOptions(
            "fullscreen.vert", "lens_flare.frag", VertexInput.None, RenderTarget.HdrFormat, Blend: BlendMode.Additive));

        _descriptorPool = CreateDescriptorPool();
        (_hdrSet, _maskSet, _ldrSet) = AllocateImageSets();
        CreateTargets(extent);
    }

    // The window post processor owns the pipelines and outlives the viewport resources.
    private PostProcess(PostProcess shared, Extent2D extent)
    {
        _gd = shared._gd;
        _vk = shared._vk;
        _profiler = shared._profiler;
        _setLayout = shared._setLayout;
        _pipelineLayout = shared._pipelineLayout;
        _toneLayout = shared._toneLayout;
        _sampler = shared._sampler;
        _outputFormat = shared._outputFormat;
        _downsample = shared._downsample;
        _upsample = shared._upsample;
        _toneMap = shared._toneMap;
        _fxaa = shared._fxaa;
        _pixelUpscale = shared._pixelUpscale;
        _sunMask = shared._sunMask;
        _godRays = shared._godRays;
        _lensFlare = shared._lensFlare;
        _descriptorPool = CreateDescriptorPool();
        (_hdrSet, _maskSet, _ldrSet) = AllocateImageSets();
        CreateTargets(extent);
    }

    public PostProcess CreateForView(Extent2D extent) => new(this, extent);

    private DescriptorPool CreateDescriptorPool()
    {
        var poolSize = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, BloomLevels + 3 + Renderer.FramesInFlight);
        var poolInfo = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = BloomLevels + 3 + Renderer.FramesInFlight,
            PoolSizeCount = 1,
            PPoolSizes = &poolSize,
        };
        _vk.CreateDescriptorPool(_gd.Device, in poolInfo, null, out var pool)
            .ThrowOnError("vkCreateDescriptorPool");
        return pool;
    }

    private (DescriptorSet Hdr, DescriptorSet Mask, DescriptorSet Ldr) AllocateImageSets()
    {
        var hdr = AllocateSet();
        for (var i = 0; i < BloomLevels; i++) _bloomSets[i] = AllocateSet();
        for (var i = 0; i < _lutSets.Length; i++) _lutSets[i] = AllocateSet();
        return (hdr, AllocateSet(), AllocateSet());
    }

    /// <summary>Push constant block shared by every pass: the first vector is the pass's main input, the second extra data.</summary>
    private readonly record struct PushValues(Vector4 Values, Vector4 Extra);

    /// <summary>Push constants of the tone map pass, as tonemap.frag declares them.</summary>
    private readonly record struct ToneValues(Vector4 Grade, Vector4 Finish, Vector4 Lift, Vector4 Gamma, Vector4 Gain,
        Vector4 FilterRedGreen, Vector4 FilterBlue);

    /// <summary>Recreates the images for a new output size. The GPU must be idle.</summary>
    public void Resize(Extent2D extent)
    {
        DestroyTargets();
        CreateTargets(extent);
    }

    /// <summary>
    /// Records bloom, tone mapping with grading, and FXAA. Expects <see cref="Hdr"/> to have just been drawn into
    /// and the output image to be ready for drawing. With <paramref name="pixels"/> the picture is smaller than
    /// <paramref name="outputArea"/>, and enlarging it to whole pixels takes the place of FXAA.
    /// </summary>
    public void Record(
        CommandBuffer cmd, ImageView output, Extent2D outputExtent, float exposure, float nightExposure, float bloomStrength,
        PostProcessSettings settings, in SunScreen sun, Rect2D? outputArea = null, Image outputImage = default,
        CustomPostFrame? custom = null, PixelLayout? pixels = null, Texture? lut = null, Metering metering = default)
    {
        var automatic = Meter(in metering, settings);
        // The picture's brightness takes the place of the sun's height, which nightExposure follows.
        exposure *= settings.AutoExposure ? automatic : automatic * nightExposure;
        var lutSize = lut is { IsDisposed: false } && lut.CanBind(_gd) ? ColorLut.Size(lut.Width, lut.Height) : 0;
        var post = PostUniforms.Create(settings, exposure, bloomStrength, _frame++, lutSize);
        var lutSet = _lutSets[metering.Slot];
        WriteSet(lutSet, lutSize > 0 ? lut!.View : Hdr.View);
        Hdr.BeginRead(cmd);
        if (sun.GodRays > 0 || sun.LensFlare > 0) RecordSunEffects(cmd, in sun);

        var bloomScope = _profiler.Begin(cmd, "Bloom");
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _downsample);
        var source = Hdr;
        var sourceSet = _hdrSet;
        for (var i = 0; i < BloomLevels; i++)
        {
            _bloom[i].BeginWrite(cmd);
            Draw(cmd, _bloom[i].View, _bloom[i].Extent, AttachmentLoadOp.DontCare, sourceSet, TexelSize(source, 0));
            _bloom[i].BeginRead(cmd);
            source = _bloom[i];
            sourceSet = _bloomSets[i];
        }
        if (settings.AutoExposure && metering.Meter is not null) CopyForMeter(cmd, in metering);

        // Walk back up, adding each blurred level onto the sharper one above it.
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _upsample);
        for (var i = BloomLevels - 2; i >= 0; i--)
        {
            _bloom[i].BeginWrite(cmd, keepContents: true);
            Draw(cmd, _bloom[i].View, _bloom[i].Extent, AttachmentLoadOp.Load, _bloomSets[i + 1], TexelSize(_bloom[i + 1], 1f));
            _bloom[i].BeginRead(cmd);
        }
        Hdr.BeginWrite(cmd, keepContents: true);
        Draw(cmd, Hdr.View, Hdr.Extent, AttachmentLoadOp.Load, _bloomSets[0], TexelSize(_bloom[0], post.Effects.X));
        Hdr.BeginRead(cmd);
        _profiler.End(cmd, bloomScope);

        var toneInput = _hdrSet;
        if (custom is { } effects)
        {
            effects.Depth.BeginRead(cmd);
            _custom ??= new CustomTargets(_gd);
            _custom.Prepare(effects, _setLayout);
            if (effects.Before.Count > 0)
            {
                var previous = RecordCustomChain(cmd, effects, hdr: true);
                toneInput = _custom.ToneInput(effects.Frame);
                WriteSet(toneInput, previous.View);
            }
        }

        // Grading, vignette and grain happen in the tone map pass. FXAA needs the finished LDR picture as input,
        // so with FXAA on the tone map goes to an intermediate image first.
        var toneMapScope = _profiler.Begin(cmd, "Tone map");
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _toneMap);
        var tone = new ToneValues(post.Grade, post.Finish, post.Lift, post.Gamma, post.Gain, post.FilterRedGreen, post.FilterBlue);
        var customLdr = custom is { After.Count: > 0 };
        var second = settings.Fxaa || pixels is not null;
        if (!second && !customLdr)
        {
            if (outputArea.HasValue) ImageCommands.ContinueColor(_vk, cmd, outputImage);
            DrawToneMap(cmd, output, outputExtent, outputArea.HasValue ? AttachmentLoadOp.Load : AttachmentLoadOp.DontCare,
                toneInput, lutSet, in tone, outputArea);
            _profiler.End(cmd, toneMapScope);
            return;
        }
        _ldr.BeginWrite(cmd);
        DrawToneMap(cmd, _ldr.View, _ldr.Extent, AttachmentLoadOp.DontCare, toneInput, lutSet, in tone);
        _ldr.BeginRead(cmd);
        _profiler.End(cmd, toneMapScope);
        var fxaaInput = _ldrSet;
        if (customLdr)
        {
            var effectsLdr = custom!.Value;
            if (!second)
            {
                RecordCustomChain(cmd, effectsLdr, hdr: false, output, outputExtent, outputArea, outputImage);
                return;
            }
            var previous = RecordCustomChain(cmd, effectsLdr, hdr: false);
            fxaaInput = _custom!.FxaaInput(effectsLdr.Frame);
            WriteSet(fxaaInput, previous.View);
        }
        if (pixels is { } layout && outputArea is { } area)
        {
            var upscaleScope = _profiler.Begin(cmd, "Pixel upscale");
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _pixelUpscale);
            var (left, top) = layout.Origin((int)area.Extent.Width, (int)area.Extent.Height);
            DrawOutput(cmd, output, outputExtent, outputArea, outputImage, fxaaInput, new(area.Offset.X + left, area.Offset.Y + top, layout.Scale, 0));
            _profiler.End(cmd, upscaleScope);
            return;
        }
        var fxaaScope = _profiler.Begin(cmd, "FXAA");
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _fxaa);
        DrawOutput(cmd, output, outputExtent, outputArea, outputImage, fxaaInput, TexelSize(_ldr, 0));
        _profiler.End(cmd, fxaaScope);
    }

    /// <summary>
    /// Adds shafts and flare to the HDR image before bloom, so both also glow. Both read a half-resolution
    /// mask of the sun disc rather than the full image: cheaper, and the blur hides the lower resolution.
    /// </summary>
    private void RecordSunEffects(CommandBuffer cmd, in SunScreen sun)
    {
        var scope = _profiler.Begin(cmd, "Sun mask");
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _sunMask);
        _mask.BeginWrite(cmd);
        Draw(cmd, _mask.View, _mask.Extent, AttachmentLoadOp.DontCare, _hdrSet, default);
        _mask.BeginRead(cmd);
        _profiler.End(cmd, scope);

        var extra = new Vector4(sun.Uv, sun.AspectRatio, 0);
        if (sun.GodRays > 0)
        {
            scope = _profiler.Begin(cmd, "God rays");
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _godRays);
            AddToHdr(cmd, new Vector4(0, 0, sun.GodRays, 0), extra);
            _profiler.End(cmd, scope);
        }
        if (sun.LensFlare > 0)
        {
            scope = _profiler.Begin(cmd, "Lens flare");
            _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _lensFlare);
            AddToHdr(cmd, new Vector4(0, 0, sun.LensFlare, 0), extra);
            _profiler.End(cmd, scope);
        }
    }

    private void AddToHdr(CommandBuffer cmd, Vector4 values, Vector4 extra)
    {
        Hdr.BeginWrite(cmd, keepContents: true);
        Draw(cmd, Hdr.View, Hdr.Extent, AttachmentLoadOp.Load, _maskSet, values, extra);
        Hdr.BeginRead(cmd);
    }

    private static Vector4 TexelSize(RenderTarget source, float strength) =>
        new(1f / source.Extent.Width, 1f / source.Extent.Height, strength, 0);

    private void DrawOutput(CommandBuffer cmd, ImageView output, Extent2D extent, Rect2D? area, Image image,
        DescriptorSet source, Vector4 values, Vector4 extra = default)
    {
        if (area.HasValue) ImageCommands.ContinueColor(_vk, cmd, image);
        Draw(cmd, output, extent, area.HasValue ? AttachmentLoadOp.Load : AttachmentLoadOp.DontCare, source, values, extra, area);
    }

    private void Draw(
        CommandBuffer cmd, ImageView target, Extent2D extent, AttachmentLoadOp loadOp, DescriptorSet source,
        Vector4 values, Vector4 extra = default, Rect2D? rect = null,
        PipelineLayout? layoutOverride = null, DescriptorSet parameters = default)
    {
        var layout = layoutOverride ?? _pipelineLayout;
        BeginDraw(cmd, target, extent, loadOp, rect);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, layout, 0, 1, in source, 0, null);
        if (parameters.Handle != 0)
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, layout, 2, 1, in parameters, 0, null);
        var push = new PushValues(values, extra);
        _vk.CmdPushConstants(cmd, layout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(PushValues), &push);
        _vk.CmdDraw(cmd, 3, 1, 0, 0);
        _vk.CmdEndRendering(cmd);
    }

    private void DrawToneMap(CommandBuffer cmd, ImageView target, Extent2D extent, AttachmentLoadOp loadOp, DescriptorSet source,
        DescriptorSet lut, in ToneValues values, Rect2D? rect = null)
    {
        BeginDraw(cmd, target, extent, loadOp, rect);
        var sets = stackalloc DescriptorSet[] { source, lut };
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _toneLayout, 0, 2, sets, 0, null);
        var push = values;
        _vk.CmdPushConstants(cmd, _toneLayout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(ToneValues), &push);
        _vk.CmdDraw(cmd, 3, 1, 0, 0);
        _vk.CmdEndRendering(cmd);
    }

    /// <summary>Starts rendering into <paramref name="target"/>, over <paramref name="rect"/> or all of it.</summary>
    private void BeginDraw(CommandBuffer cmd, ImageView target, Extent2D extent, AttachmentLoadOp loadOp, Rect2D? rect)
    {
        var color = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = target,
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = loadOp,
            StoreOp = AttachmentStoreOp.Store,
        };
        var area = rect ?? new Rect2D(default, extent);
        var renderingInfo = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = area,
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &color,
        };
        _vk.CmdBeginRendering(cmd, in renderingInfo);
        var viewport = new Viewport(area.Offset.X, area.Offset.Y, area.Extent.Width, area.Extent.Height, 0, 1);
        _vk.CmdSetViewport(cmd, 0, 1, in viewport);
        _vk.CmdSetScissor(cmd, 0, 1, in area);
    }

    private void CreateTargets(Extent2D extent)
    {
        Hdr = RenderTarget.SampledColor(_gd, extent, RenderTarget.HdrFormat, "HDR colour", copySource: true);
        WriteSet(_hdrSet, Hdr.View);
        _ldr = RenderTarget.SampledColor(_gd, extent, _outputFormat, "Tone mapped colour");
        WriteSet(_ldrSet, _ldr.View);
        _mask = RenderTarget.SampledColor(
            _gd, new Extent2D(Math.Max(1, extent.Width / 2), Math.Max(1, extent.Height / 2)), RenderTarget.HdrFormat);
        WriteSet(_maskSet, _mask.View);
        for (var i = 0; i < BloomLevels; i++)
        {
            var levelExtent = new Extent2D(
                Math.Max(1, extent.Width >> (i + 1)), Math.Max(1, extent.Height >> (i + 1)));
            _bloom[i] = RenderTarget.SampledColor(_gd, levelExtent, RenderTarget.HdrFormat, $"Bloom level {i}", copySource: i == BloomLevels - 1);
            WriteSet(_bloomSets[i], _bloom[i].View);
        }
    }

    private void DestroyTargets()
    {
        ReleaseLensEffects();
        ReleaseCustomTargets();
        ReleaseReadings();
        Hdr.Dispose();
        _ldr.Dispose();
        _mask.Dispose();
        foreach (var level in _bloom) level.Dispose();
    }

    private DescriptorSet AllocateSet()
    {
        var layout = _setLayout;
        var info = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout,
        };
        _vk.AllocateDescriptorSets(_gd.Device, in info, out var set).ThrowOnError("vkAllocateDescriptorSets");
        return set;
    }

    private void WriteSet(DescriptorSet set, ImageView view)
    {
        var imageInfo = new DescriptorImageInfo(_sampler, view, ImageLayout.ShaderReadOnlyOptimal);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imageInfo,
        };
        _vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
    }

    public void Dispose()
    {
        DestroyTargets();
        if (!_ownsPipelines)
        {
            _gd.DeferDestroy(() => _vk.DestroyDescriptorPool(_gd.Device, _descriptorPool, null));
            return;
        }
        _vk.DestroyPipeline(_gd.Device, _downsample, null);
        _vk.DestroyPipeline(_gd.Device, _upsample, null);
        _vk.DestroyPipeline(_gd.Device, _toneMap, null);
        _vk.DestroyPipeline(_gd.Device, _fxaa, null);
        _vk.DestroyPipeline(_gd.Device, _pixelUpscale, null);
        _vk.DestroyPipeline(_gd.Device, _sunMask, null);
        _vk.DestroyPipeline(_gd.Device, _godRays, null);
        _vk.DestroyPipeline(_gd.Device, _lensFlare, null);
        _vk.DestroyPipelineLayout(_gd.Device, _pipelineLayout, null);
        _vk.DestroyPipelineLayout(_gd.Device, _toneLayout, null);
        _vk.DestroyDescriptorPool(_gd.Device, _descriptorPool, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _setLayout, null);
        _vk.DestroySampler(_gd.Device, _sampler, null);
    }

}
