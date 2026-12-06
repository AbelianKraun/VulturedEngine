using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>Reuses the opaque draw lists at 1x, then generates indirect-lighting inputs for the MSAA pass.</summary>
internal sealed unsafe class ScreenSpacePasses : IDisposable
{
    private const Format SurfaceFormat = Format.R8G8B8A8Unorm;
    private const Format VelocityFormat = Format.R16G16Sfloat;
    private const Format VisibilityFormat = Format.R16Sfloat;
    private const Format ReflectionFormat = RenderTarget.HdrFormat;
    private const Format DepthBoundsFormat = Format.R32G32Sfloat;
    private const int ImageBindings = 5;

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly DescriptorSetLayout _setLayout;
    private readonly PipelineLayout _layout;
    private Pipeline _gtao, _trace, _aoTemporal, _ssrTemporal, _aoUpsample, _ssrUpsample;
    private Pipeline _depthBase, _depthReduce, _hdrCopy, _hdrReduce;
    private readonly GpuBuffer[] _uniforms = new GpuBuffer[Renderer.FramesInFlight];
    internal Sampler NearestSampler { get; }
    private readonly Sampler _linear;
    private Pipeline _outline;
    private Geometry? _geometry;
    private DepthHierarchy? _hierarchy;
    private Targets? _targets;
    private Matrix4x4 _previousViewProjection;
    private Matrix4x4 _previousProjection;
    private Vector4 _previousParameters;
    private bool _previousAo, _previousSsr;
    private uint _sequence;
    internal ViewMotionHistory Motion;
    internal RenderTarget Depth(int slot) => _geometry!.Depth[slot];
    internal RenderTarget Surface => _geometry!.Surface;
    internal RayShadowsPass? RayShadows;
    internal RayReflectionsPass? RayReflections;
    // Current UV minus previous UV, before shutter scaling.
    internal RenderTarget Velocity => _geometry!.Velocity;

    private readonly record struct Uniforms(
        Matrix4x4 Projection, Matrix4x4 InverseProjection, Matrix4x4 PreviousClipFromView,
        Vector4 Parameters, Vector4 Temporal, Vector4 ReflectionFade);

    private sealed record Geometry(GraphicsDevice Device, DescriptorPool Pool, RenderTarget[] Depth,
        RenderTarget Surface, RenderTarget Velocity, DescriptorSet[] OutlineSets) : IDisposable
    {
        public void Dispose()
        {
            Device.DeferDestroy(() => Device.Vk.DestroyDescriptorPool(Device.Device, Pool, null));
            foreach (var target in Depth) target.Dispose();
            Surface.Dispose();
            Velocity.Dispose();
        }
    }

    private sealed record DepthHierarchy(GraphicsDevice Device, DescriptorPool Pool, RenderTarget Bounds,
        DescriptorSet[] Levels) : IDisposable
    {
        public void Dispose()
        {
            Device.DeferDestroy(() => Device.Vk.DestroyDescriptorPool(Device.Device, Pool, null));
            Bounds.Dispose();
        }
    }

    private sealed class Targets : IDisposable
    {
        public required GraphicsDevice Device;
        public required DescriptorPool Pool;
        public required RenderTarget Hdr;
        public required RenderTarget AoRaw, Ao, ReflectionRaw, Reflection;
        public required RenderTarget[] AoHistory, ReflectionHistory;
        public required DescriptorSet[] HdrLevels;
        public required DescriptorSet[] AoTrace, ReflectionTrace, AoFilter, ReflectionFilter, AoUpscale, ReflectionUpscale;

        public void Dispose()
        {
            Device.DeferDestroy(() => Device.Vk.DestroyDescriptorPool(Device.Device, Pool, null));
            foreach (var target in AoHistory) target.Dispose();
            foreach (var target in ReflectionHistory) target.Dispose();
            Hdr.Dispose();
            AoRaw.Dispose();
            Ao.Dispose();
            ReflectionRaw.Dispose();
            Reflection.Dispose();
        }
    }

    internal static PipelineOptions PrepassOptions(in PipelineOptions options) => options with
    {
        FragmentShader = Path.GetFileNameWithoutExtension(options.FragmentShader) + "_prepass.frag",
        ColorFormat = SurfaceFormat,
        SecondaryColorFormat = VelocityFormat,
        Samples = SampleCountFlags.Count1Bit,
        FragmentVariant = 1,
    };

    internal ScreenSpacePasses(GraphicsDevice gd)
    {
        _gd = gd;
        _vk = gd.Vk;
        var bindings = stackalloc DescriptorSetLayoutBinding[ImageBindings + 1];
        bindings[0] = new DescriptorSetLayoutBinding(0, DescriptorType.UniformBuffer, 1, ShaderStageFlags.FragmentBit);
        for (uint i = 1; i <= ImageBindings; i++)
            bindings[i] = new DescriptorSetLayoutBinding(i, DescriptorType.CombinedImageSampler, 1, ShaderStageFlags.FragmentBit);
        var setInfo = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = ImageBindings + 1,
            PBindings = bindings,
        };
        _vk.CreateDescriptorSetLayout(gd.Device, in setInfo, null, out _setLayout)
            .ThrowOnError("vkCreateDescriptorSetLayout (screen space)");
        gd.SetName(_setLayout, "Screen space descriptor layout");
        var setLayout = _setLayout;
        var push = new PushConstantRange(ShaderStageFlags.FragmentBit, 0, 32);
        var layoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &setLayout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &push,
        };
        _vk.CreatePipelineLayout(gd.Device, in layoutInfo, null, out _layout).ThrowOnError("vkCreatePipelineLayout (screen space)");
        gd.SetName(_layout, "Screen space pipeline layout");
        NearestSampler = CreateSampler(Filter.Nearest, SamplerMipmapMode.Nearest, "Screen space nearest");
        _linear = CreateSampler(Filter.Linear, SamplerMipmapMode.Linear, "Screen space linear");
        for (var i = 0; i < _uniforms.Length; i++)
            _uniforms[i] = new GpuBuffer(gd, (ulong)sizeof(Uniforms), BufferUsageFlags.UniformBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"Screen space uniforms {i}");
    }

    private void CreateIndirectLightingPipelines()
    {
        if (_gtao.Handle != 0) return;
        _gtao = Fullscreen("screen_gtao.frag", VisibilityFormat, "GTAO horizons");
        _trace = Fullscreen("screen_reflections.frag", ReflectionFormat, "SSR Hi-Z trace");
        _aoTemporal = Fullscreen("screen_filter.frag", VisibilityFormat, "GTAO spatial and temporal filter", 0);
        _ssrTemporal = Fullscreen("screen_filter.frag", ReflectionFormat, "SSR spatial and temporal filter", 1);
        _aoUpsample = Fullscreen("screen_upsample.frag", VisibilityFormat, "GTAO bilateral upsample", 0);
        _ssrUpsample = Fullscreen("screen_upsample.frag", ReflectionFormat, "SSR bilateral upsample", 1);
        _hdrCopy = Fullscreen("screen_reduce.frag", ReflectionFormat, "SSR copy frame HDR", 2);
        _hdrReduce = Fullscreen("screen_reduce.frag", ReflectionFormat, "SSR HDR mip filter", 3);
    }

    private Pipeline Fullscreen(string shader, Format format, string name, int? variant = null) =>
        PipelineFactory.Create(_gd, _layout, new PipelineOptions("fullscreen.vert", shader, VertexInput.None,
            format, FragmentVariant: variant), name);

    private Sampler CreateSampler(Filter filter, SamplerMipmapMode mipmapMode, string name)
    {
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = filter,
            MinFilter = filter,
            MipmapMode = mipmapMode,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MaxLod = Vk.LodClampNone,
        };
        _vk.CreateSampler(_gd.Device, in info, null, out var sampler).ThrowOnError("vkCreateSampler (screen space)");
        _gd.SetName(sampler, name);
        return sampler;
    }

    /// <summary>Discard history on resize, projection changes, settings changes or an explicit camera cut.</summary>
    internal void ResetHistory()
    {
        _previousAo = _previousSsr = false;
        _sequence = 0;
        RayShadows?.Reset();
    }

    internal void Resize()
    {
        RayShadows?.Dispose();
        RayShadows = null;
        RayReflections?.Dispose();
        RayReflections = null;
        _targets?.Dispose();
        _targets = null;
        _hierarchy?.Dispose();
        _hierarchy = null;
        _geometry?.Dispose();
        _geometry = null;
        ResetHistory();
        Motion = default;
    }

    internal (ImageView Ao, ImageView Reflection) Prepare(int slot, Camera camera, RenderTarget hdr,
        bool ao, bool ssr, Vector4 parameters, bool grassHiZ = false)
    {
        _geometry ??= CreateGeometry(hdr.Extent);
        if (ao || ssr || grassHiZ) _hierarchy ??= CreateDepthHierarchy(hdr.Extent);
        if (ao || ssr) CreateIndirectLightingPipelines();
        var targets = ao || ssr ? _targets ??= CreateTargets(hdr) : null;
        var projection = camera.ProjectionMatrix((float)hdr.Extent.Width / hdr.Extent.Height);
        var view = camera.ViewMatrix;
        Matrix4x4.Invert(projection, out var inverseProjection);
        Matrix4x4.Invert(view, out var inverseView);
        if (projection != _previousProjection || parameters != _previousParameters) ResetHistory();

        var values = new Uniforms(projection, inverseProjection, inverseView * _previousViewProjection, parameters,
            new Vector4(_previousAo ? 1f : 0f, _previousSsr ? 1f : 0f, _sequence++ % 24, camera.Near),
            new Vector4(ScreenSpaceMath.ReflectionEdgeWidth, ScreenSpaceMath.ReflectionFadeStart,
                ScreenSpaceMath.ReflectionFadeEnd, 0));
        _uniforms[slot].Write(new ReadOnlySpan<Uniforms>(in values));
        _previousViewProjection = view * projection;
        _previousProjection = projection;
        _previousParameters = parameters;
        _previousAo = ao;
        _previousSsr = ssr;
        return targets is null ? default : (targets.Ao.View, targets.Reflection.View);
    }

    internal void BeginPrepass(CommandBuffer cmd, int slot, bool load = false)
    {
        var geometry = _geometry!;
        var depth = geometry.Depth[slot];
        if (_targets is { } targets)
        {
            // Bindings are valid even on the first frame; the history-valid uniforms gate their contents.
            geometry.Depth[1 - slot].BeginRead(cmd);
            targets.Ao.BeginRead(cmd);
            targets.Reflection.BeginRead(cmd);
        }
        depth.BeginWrite(cmd, keepContents: load);
        geometry.Surface.BeginWrite(cmd, keepContents: load);
        geometry.Velocity.BeginWrite(cmd, keepContents: load);
        var velocity = ColorAttachment(geometry.Velocity.View);
        velocity.LoadOp = load ? AttachmentLoadOp.Load : AttachmentLoadOp.Clear;
        velocity.ClearValue = default;
        var colors = stackalloc RenderingAttachmentInfo[] { ColorAttachment(geometry.Surface.View), velocity };
        if (load) colors[0].LoadOp = AttachmentLoadOp.Load;
        var depthAttachment = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = depth.View,
            ImageLayout = ImageLayout.DepthAttachmentOptimal,
            LoadOp = load ? AttachmentLoadOp.Load : AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue(depthStencil: new ClearDepthStencilValue(1f, 0)),
        };
        var rendering = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D(default, depth.Extent),
            LayerCount = 1,
            ColorAttachmentCount = 2,
            PColorAttachments = colors,
            PDepthAttachment = &depthAttachment,
        };
        _vk.CmdBeginRendering(cmd, in rendering);
    }

    internal void EndPrepass(CommandBuffer cmd, int slot)
    {
        _vk.CmdEndRendering(cmd);
        _geometry!.Depth[slot].BeginRead(cmd);
        _geometry.Surface.BeginRead(cmd);
        _geometry.Velocity.BeginRead(cmd);
    }

    internal ImageView RecordDepthHierarchy(CommandBuffer cmd, int slot)
    {
        if (_depthBase.Handle == 0)
        {
            _depthBase = Fullscreen("screen_reduce.frag", DepthBoundsFormat, "Hi-Z from full depth", 0);
            _depthReduce = Fullscreen("screen_reduce.frag", DepthBoundsFormat, "Hi-Z reduction", 1);
        }
        var hierarchy = _hierarchy!;
        Draw(cmd, _depthBase, hierarchy.Levels[slot], hierarchy.Bounds);
        for (var i = 1; i < hierarchy.Bounds.MipViews.Length; i++)
            Draw(cmd, _depthReduce, hierarchy.Levels[Renderer.FramesInFlight + i - 1], hierarchy.Bounds, i);
        return hierarchy.Bounds.View;
    }

    internal void Record(CommandBuffer cmd, int slot, bool ao, bool ssr, GpuProfiler profiler)
    {
        var targets = _targets!;
        var previous = 1 - slot;
        if (ao)
        {
            var scope = profiler.Begin(cmd, "GTAO");
            targets.AoHistory[previous].BeginRead(cmd);
            Draw(cmd, _gtao, targets.AoTrace[slot], targets.AoRaw);
            Draw(cmd, _aoTemporal, targets.AoFilter[slot], targets.AoHistory[slot]);
            Draw(cmd, _aoUpsample, targets.AoUpscale[slot], targets.Ao);
            profiler.End(cmd, scope);
        }
        if (ssr)
        {
            var scope = profiler.Begin(cmd, "SSR Hi-Z");
            RecordDepthHierarchy(cmd, slot);
            profiler.End(cmd, scope);

            scope = profiler.Begin(cmd, "SSR trace and filter");
            for (var i = 0; i < targets.HdrLevels.Length; i++) targets.Hdr.BeginRead(cmd, i);
            targets.ReflectionHistory[previous].BeginRead(cmd);
            Draw(cmd, _trace, targets.ReflectionTrace[slot], targets.ReflectionRaw);
            Draw(cmd, _ssrTemporal, targets.ReflectionFilter[slot], targets.ReflectionHistory[slot]);
            Draw(cmd, _ssrUpsample, targets.ReflectionUpscale[slot], targets.Reflection);
            profiler.End(cmd, scope);
        }
    }

    internal void CaptureHdr(CommandBuffer cmd, RenderTarget hdr, GpuProfiler profiler)
    {
        var scope = profiler.Begin(cmd, "SSR HDR history");
        var targets = _targets!;
        hdr.BeginRead(cmd);
        Draw(cmd, _hdrCopy, targets.HdrLevels[0], targets.Hdr);
        for (var i = 1; i < targets.HdrLevels.Length; i++)
            Draw(cmd, _hdrReduce, targets.HdrLevels[i], targets.Hdr, i);
        profiler.End(cmd, scope);
    }

    internal void RecordOutline(CommandBuffer cmd, RenderTarget hdr, int slot, OutlineSettings settings, GpuProfiler profiler)
    {
        if (_outline.Handle == 0)
            _outline = PipelineFactory.Create(_gd, _layout, new PipelineOptions(
                "fullscreen.vert", "outline_screen.frag", VertexInput.None, RenderTarget.HdrFormat, Blend: BlendMode.Alpha),
                "Depth and normal outlines");
        var scope = profiler.Begin(cmd, "Screen outlines");
        var constants = stackalloc Vector4[] { settings.Color, settings.Parameters };
        _vk.CmdPushConstants(cmd, _layout, ShaderStageFlags.FragmentBit, 0, 32, constants);
        Draw(cmd, _outline, _geometry!.OutlineSets[slot], hdr, blendOver: true);
        profiler.End(cmd, scope);
    }

    private void Draw(CommandBuffer cmd, Pipeline pipeline, DescriptorSet set, RenderTarget target, int mip = 0, bool blendOver = false)
    {
        target.BeginWrite(cmd, keepContents: blendOver, mip: mip);
        var extent = target.MipExtent(mip);
        var color = ColorAttachment(target.MipView(mip));
        if (blendOver) color.LoadOp = AttachmentLoadOp.Load;
        var rendering = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D(default, extent),
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &color,
        };
        _vk.CmdBeginRendering(cmd, in rendering);
        var viewport = new Viewport(0, 0, extent.Width, extent.Height, 0, 1);
        _vk.CmdSetViewport(cmd, 0, 1, in viewport);
        _vk.CmdSetScissor(cmd, 0, 1, in rendering.RenderArea);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _layout, 0, 1, in set, 0, null);
        _vk.CmdDraw(cmd, 3, 1, 0, 0);
        _vk.CmdEndRendering(cmd);
        target.BeginRead(cmd, mip);
    }

    private static RenderingAttachmentInfo ColorAttachment(ImageView view) => new()
    {
        SType = StructureType.RenderingAttachmentInfo,
        ImageView = view,
        ImageLayout = ImageLayout.ColorAttachmentOptimal,
        LoadOp = AttachmentLoadOp.DontCare,
        StoreOp = AttachmentStoreOp.Store,
    };

    private Geometry CreateGeometry(Extent2D extent)
    {
        const int slots = Renderer.FramesInFlight;
        var pool = CreatePool(slots);
        var depth = new RenderTarget[slots];
        var surface = RenderTarget.SampledColor(_gd, extent, SurfaceFormat, "Screen roughness and geometric normals",
            sampledInCompute: _gd.SupportsRayQuery);
        var sets = new DescriptorSet[slots];
        for (var slot = 0; slot < slots; slot++)
        {
            depth[slot] = RenderTarget.SampledDepth(_gd, extent, $"Screen depth {slot}");
            sets[slot] = Set(pool, slot, (depth[slot].View, NearestSampler), (surface.View, NearestSampler));
        }
        var velocity = RenderTarget.SampledColor(_gd, extent, VelocityFormat, "Screen velocity",
            sampledInCompute: _gd.SupportsRayQuery);
        return new Geometry(_gd, pool, depth, surface, velocity, sets);
    }

    private DepthHierarchy CreateDepthHierarchy(Extent2D full)
    {
        var extent = new Extent2D(ScreenSpaceMath.MipSize(full.Width, 1), ScreenSpaceMath.MipSize(full.Height, 1));
        var mips = ScreenSpaceMath.MipCount(extent.Width, extent.Height);
        const int slots = Renderer.FramesInFlight;
        var levels = new DescriptorSet[slots + mips - 1];
        var pool = CreatePool((uint)levels.Length);
        var bounds = RenderTarget.SampledColor(_gd, extent, DepthBoundsFormat, "Hi-Z depth bounds", (uint)mips,
            sampledInCompute: true);
        for (var slot = 0; slot < slots; slot++)
            levels[slot] = Set(pool, slot, (_geometry!.Depth[slot].View, NearestSampler));
        for (var i = 1; i < mips; i++)
            levels[slots + i - 1] = Set(pool, 0, (bounds.MipView(i - 1), NearestSampler));
        return new DepthHierarchy(_gd, pool, bounds, levels);
    }

    private Targets CreateTargets(RenderTarget sourceHdr)
    {
        var full = sourceHdr.Extent;
        var half = new Extent2D((full.Width + 1) / 2, (full.Height + 1) / 2);
        var hdrMips = Math.Min(7, ScreenSpaceMath.MipCount(full.Width, full.Height));
        const int slots = Renderer.FramesInFlight;
        var pool = CreatePool((uint)(slots * 6 + hdrMips));
        var targets = new Targets
        {
            Device = _gd,
            Pool = pool,
            Hdr = Color(full, ReflectionFormat, "Previous scene HDR", (uint)hdrMips),
            AoRaw = Color(half, VisibilityFormat, "GTAO raw"),
            Ao = Color(full, VisibilityFormat, "GTAO upsampled"),
            ReflectionRaw = Color(half, ReflectionFormat, "SSR raw"),
            Reflection = Color(full, ReflectionFormat, "SSR upsampled"),
            AoHistory = [Color(half, VisibilityFormat, "GTAO history A"), Color(half, VisibilityFormat, "GTAO history B")],
            ReflectionHistory = [Color(half, ReflectionFormat, "SSR history A"), Color(half, ReflectionFormat, "SSR history B")],
            HdrLevels = new DescriptorSet[hdrMips],
            AoTrace = new DescriptorSet[slots],
            ReflectionTrace = new DescriptorSet[slots],
            AoFilter = new DescriptorSet[slots],
            ReflectionFilter = new DescriptorSet[slots],
            AoUpscale = new DescriptorSet[slots],
            ReflectionUpscale = new DescriptorSet[slots],
        };
        for (var slot = 0; slot < slots; slot++)
        {
            var previous = 1 - slot;
            var depth = _geometry!.Depth[slot].View;
            var oldDepth = _geometry.Depth[previous].View;
            targets.AoTrace[slot] = Set(pool, slot, (depth, NearestSampler));
            targets.ReflectionTrace[slot] = Set(pool, slot, (depth, NearestSampler), (oldDepth, NearestSampler),
                (_geometry.Surface.View, NearestSampler), (_hierarchy!.Bounds.View, NearestSampler), (targets.Hdr.View, _linear));
            targets.AoFilter[slot] = Set(pool, slot, (depth, NearestSampler), (oldDepth, NearestSampler),
                (targets.AoRaw.View, NearestSampler), (targets.AoHistory[previous].View, NearestSampler));
            targets.ReflectionFilter[slot] = Set(pool, slot, (depth, NearestSampler), (oldDepth, NearestSampler),
                (targets.ReflectionRaw.View, NearestSampler), (targets.ReflectionHistory[previous].View, NearestSampler));
            targets.AoUpscale[slot] = Set(pool, slot, (depth, NearestSampler), (targets.AoHistory[slot].View, NearestSampler));
            targets.ReflectionUpscale[slot] = Set(pool, slot, (depth, NearestSampler), (targets.ReflectionHistory[slot].View, NearestSampler));
        }
        targets.HdrLevels[0] = Set(pool, 0, (sourceHdr.View, NearestSampler));
        for (var i = 1; i < hdrMips; i++)
            targets.HdrLevels[i] = Set(pool, 0, (targets.Hdr.MipView(i - 1), NearestSampler));
        return targets;
    }

    private RenderTarget Color(Extent2D extent, Format format, string name, uint levels = 1) =>
        RenderTarget.SampledColor(_gd, extent, format, name, levels);

    private DescriptorPool CreatePool(uint count)
    {
        var sizes = stackalloc DescriptorPoolSize[]
        {
            new(DescriptorType.UniformBuffer, count),
            new(DescriptorType.CombinedImageSampler, count * ImageBindings),
        };
        var info = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = count,
            PoolSizeCount = 2,
            PPoolSizes = sizes,
        };
        _vk.CreateDescriptorPool(_gd.Device, in info, null, out var pool)
            .ThrowOnError("vkCreateDescriptorPool (screen space)");
        _gd.SetName(pool, "Screen space descriptors");
        return pool;
    }

    private DescriptorSet Set(DescriptorPool pool, int slot, params ReadOnlySpan<(ImageView View, Sampler Sampler)> images)
    {
        var layout = _setLayout;
        var info = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = pool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout,
        };
        _vk.AllocateDescriptorSets(_gd.Device, in info, out var set).ThrowOnError("vkAllocateDescriptorSets (screen space)");
        var buffer = new DescriptorBufferInfo(_uniforms[slot].Handle, 0, (ulong)sizeof(Uniforms));
        var writes = stackalloc WriteDescriptorSet[images.Length + 1];
        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.UniformBuffer,
            PBufferInfo = &buffer,
        };
        var imageInfos = stackalloc DescriptorImageInfo[images.Length];
        for (var i = 0; i < images.Length; i++)
        {
            imageInfos[i] = new DescriptorImageInfo(images[i].Sampler, images[i].View, ImageLayout.ShaderReadOnlyOptimal);
            writes[i + 1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = (uint)i + 1,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = imageInfos + i,
            };
        }
        _vk.UpdateDescriptorSets(_gd.Device, (uint)images.Length + 1, writes, 0, null);
        return set;
    }

    public void Dispose()
    {
        Resize();
        foreach (var pipeline in new[] { _gtao, _trace, _aoTemporal, _ssrTemporal, _aoUpsample, _ssrUpsample,
            _depthBase, _depthReduce, _hdrCopy, _hdrReduce })
            if (pipeline.Handle != 0) _vk.DestroyPipeline(_gd.Device, pipeline, null);
        foreach (var uniform in _uniforms) uniform.Dispose();
        if (_outline.Handle != 0) _vk.DestroyPipeline(_gd.Device, _outline, null);
        _vk.DestroySampler(_gd.Device, NearestSampler, null);
        _vk.DestroySampler(_gd.Device, _linear, null);
        _vk.DestroyPipelineLayout(_gd.Device, _layout, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _setLayout, null);
    }
}
