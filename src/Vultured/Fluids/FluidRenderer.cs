#if !VULTURED_BROWSER
using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// Draws Fluid components as a screen-space liquid surface (van der Laan, Green and Sainz 2009): particle spheres into a
/// view-depth target, their summed thickness at half resolution, the depth smoothed by a narrow-range filter (Truong and
/// Yuksel 2018) run as separable passes, then one full-screen composite that refracts, absorbs and reflects into the scene.
/// Every volume shares the passes; the depth target carries the front volume's index, so each pixel takes the look of
/// the nearest liquid.
/// </summary>
internal sealed unsafe class FluidRenderer : IDisposable
{
    private const ShaderStageFlags Stages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;
    private const Format DepthFormat = Format.R32G32Sfloat;
    private const Format ThicknessFormat = Format.R16G16Sfloat;
    // The depth pass draws spheres this much larger than the particles, so neighbours overlap into one surface.
    private const float SurfaceRadiusScale = 1.6f;

    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        public Vector4 Camera; // xyz = position, w = 1 for an orthographic camera
        public Vector4 Right; // xyz = camera right, w = pixels per metre at view depth 1 (at any depth when orthographic)
        public Vector4 Up; // xyz = camera up, w = volume index of the draw
        public Vector4 Target; // xy = pass target size in pixels; particle passes: z = sphere radius scale; smoothing: zw = step in texels
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VolumeLook
    {
        public Vector4 ColorAbsorption; // rgb = tint, a = absorption per metre
        public Vector4 Surface; // x = particle radius, y = refraction index, z = roughness, w = foam
        public Vector4 Smoothing; // x = smoothing radius in metres
    }

    private readonly record struct Draw(uint First, uint Count, int Volume);

    private sealed class Slot
    {
        public GpuBuffer? Particles, Volumes;
        public DescriptorSet Set;
        public readonly List<(FluidVolume Volume, int Version)> Uploaded = [];
    }

    /// <summary>The per-view targets of the passes; views of different sizes each own one.</summary>
    internal sealed class Targets(FluidRenderer owner, Extent2D extent)
    {
        public readonly Extent2D Extent = extent;
        public readonly RenderTarget Surface = RenderTarget.SampledColor(owner._gd, extent, DepthFormat, "Liquid depth");
        public readonly RenderTarget Smoothing = RenderTarget.SampledColor(owner._gd, extent, DepthFormat, "Liquid depth smoothing");
        public readonly RenderTarget Depth = RenderTarget.Depth(owner._gd, extent, SampleCountFlags.Count1Bit, "Liquid sphere depth");
        public readonly RenderTarget Thickness = RenderTarget.SampledColor(owner._gd,
            new Extent2D(Math.Max(1, extent.Width / 2), Math.Max(1, extent.Height / 2)), ThicknessFormat, "Liquid thickness");
        public DescriptorPool Pool;
        public DescriptorSet FromSurface, FromSmoothing;

        public void Retire()
        {
            var (gd, pool) = (owner._gd, Pool);
            gd.DeferDestroy(() => gd.Vk.DestroyDescriptorPool(gd.Device, pool, null));
            Surface.Dispose();
            Smoothing.Dispose();
            Depth.Dispose();
            Thickness.Dispose();
        }
    }

    private readonly GraphicsDevice _gd;
    private Vk Vk => _gd.Vk;
    private readonly DescriptorSetLayout _particleLayout, _imageLayout;
    private readonly PipelineLayout _layout;
    private readonly Pipeline _depth, _thickness, _smooth, _composite;
    private readonly Sampler _linear, _nearest;
    private readonly DescriptorPool _slotPool;
    private readonly Slot[] _slots = new Slot[Renderer.FramesInFlight];
    private readonly List<Draw> _draws = [];
    private VolumeLook[] _looks = [];
    private int _slot;
    private int _iterations;

    public FluidRenderer(GraphicsDevice gd, DescriptorSetLayout frameLayout, DescriptorSetLayout opaqueLayout, SampleCountFlags samples)
    {
        _gd = gd;
        _particleLayout = CreateSetLayout("Liquid particles", DescriptorType.StorageBuffer, DescriptorType.StorageBuffer);
        _imageLayout = CreateSetLayout("Liquid surface images", DescriptorType.CombinedImageSampler, DescriptorType.CombinedImageSampler);
        _layout = CreatePipelineLayout(frameLayout, opaqueLayout, _particleLayout, _imageLayout);
        var particles = new PipelineOptions("fluid_particle.vert", "fluid_depth.frag", VertexInput.None, DepthFormat,
            DepthCompare: CompareOp.Less, DepthWrite: true, Topology: PrimitiveTopology.TriangleStrip);
        _depth = PipelineFactory.Create(gd, _layout, particles, "Liquid depth");
        _thickness = PipelineFactory.Create(gd, _layout, particles with
        {
            FragmentShader = "fluid_thickness.frag", ColorFormat = ThicknessFormat, DepthCompare = null, DepthWrite = false,
            Blend = BlendMode.Additive,
        }, "Liquid thickness");
        _smooth = PipelineFactory.Create(gd, _layout,
            new PipelineOptions("fullscreen.vert", "fluid_smooth.frag", VertexInput.None, DepthFormat), "Liquid smoothing");
        _composite = PipelineFactory.Create(gd, _layout, new PipelineOptions("fullscreen.vert", "fluid_composite.frag",
            VertexInput.None, RenderTarget.HdrFormat, samples, CompareOp.LessOrEqual, DepthWrite: true, Blend: BlendMode.Alpha),
            "Liquid composite");
        _linear = CreateSampler(Filter.Linear, "Liquid linear sampler");
        _nearest = CreateSampler(Filter.Nearest, "Liquid nearest sampler");
        _slotPool = CreatePool("Liquid particle descriptors", (uint)_slots.Length,
            new DescriptorPoolSize(DescriptorType.StorageBuffer, (uint)_slots.Length * 2));
        for (var i = 0; i < _slots.Length; i++)
            _slots[i] = new Slot { Set = AllocateSet(_slotPool, _particleLayout, $"Liquid particles {i}") };
    }

    /// <summary>True when the last <see cref="Prepare"/> found particles to draw.</summary>
    public bool Active => _draws.Count != 0;

    /// <summary>
    /// Writes the particles of <paramref name="volumes"/> into the buffers of frame slot <paramref name="slot"/>, whose
    /// previous frame has finished. A slot that already holds the same versions of the same volumes is left as it is.
    /// </summary>
    public void Prepare(int slot, IReadOnlyList<FluidVolume> volumes, FluidSceneSettings settings)
    {
        _slot = slot;
        var smoothing = float.IsFinite(settings.SmoothingRadius) ? Math.Clamp(settings.SmoothingRadius, 0, 8) : 0;
        _iterations = smoothing > 0 ? Math.Clamp(settings.SmoothingIterations, 1, 4) : 0;
        _draws.Clear();
        var data = _slots[slot];
        var total = 0;
        if (_looks.Length < volumes.Count) _looks = new VolumeLook[Math.Max(8, volumes.Count * 2)];
        for (var i = 0; i < volumes.Count; i++)
        {
            var volume = volumes[i];
            var look = volume.Current;
            _looks[i] = new VolumeLook
            {
                ColorAbsorption = new Vector4(look.Color, look.Absorption),
                Surface = new Vector4(look.ParticleRadius, look.RefractionIndex, look.Roughness, look.Foam),
                Smoothing = new Vector4(look.ParticleRadius * smoothing, 0, 0, 0),
            };
            if (volume.Count > 0) _draws.Add(new Draw((uint)total, (uint)volume.Count, i));
            total += volume.Count;
        }
        if (total == 0) return;

        if (data.Particles is null || data.Particles.Size < (ulong)(total * sizeof(Vector4)))
        {
            data.Particles?.Dispose();
            data.Particles = new GpuBuffer(_gd, (ulong)(Math.Max(4096, total + total / 2) * sizeof(Vector4)),
                BufferUsageFlags.StorageBufferBit, MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                $"Liquid particles {slot}");
            WriteBuffer(data.Set, 0, data.Particles);
            data.Uploaded.Clear();
        }
        if (data.Volumes is null || data.Volumes.Size < (ulong)(volumes.Count * sizeof(VolumeLook)))
        {
            data.Volumes?.Dispose();
            data.Volumes = new GpuBuffer(_gd, (ulong)(_looks.Length * sizeof(VolumeLook)), BufferUsageFlags.StorageBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"Liquid looks {slot}");
            WriteBuffer(data.Set, 1, data.Volumes);
        }
        data.Volumes.Write(new ReadOnlySpan<VolumeLook>(_looks, 0, volumes.Count));
        if (!Uploaded(data, volumes))
        {
            var mapped = (Vector4*)data.Particles.Map();
            data.Uploaded.Clear();
            foreach (var volume in volumes)
            {
                var positions = volume.Positions;
                var velocities = volume.Velocities;
                for (var i = 0; i < positions.Length; i++) *mapped++ = new Vector4(positions[i], velocities[i].Length());
                data.Uploaded.Add((volume, volume.Version));
            }
        }
    }

    private static bool Uploaded(Slot data, IReadOnlyList<FluidVolume> volumes)
    {
        if (data.Uploaded.Count != volumes.Count) return false;
        for (var i = 0; i < volumes.Count; i++)
            if (!ReferenceEquals(data.Uploaded[i].Volume, volumes[i]) || data.Uploaded[i].Version != volumes[i].Version) return false;
        return true;
    }

    /// <summary>Creates or resizes <paramref name="targets"/> for a view of <paramref name="extent"/>.</summary>
    public void PrepareTargets(Extent2D extent, ref Targets? targets)
    {
        if (targets is not null && targets.Extent.Equals(extent)) return;
        targets?.Retire();
        var next = new Targets(this, extent);
        next.Pool = CreatePool("Liquid view descriptors", 2, new DescriptorPoolSize(DescriptorType.CombinedImageSampler, 4));
        next.FromSurface = AllocateSet(next.Pool, _imageLayout, "Liquid surface images");
        next.FromSmoothing = AllocateSet(next.Pool, _imageLayout, "Liquid smoothing images");
        WriteImage(next.FromSurface, 0, _nearest, next.Surface.View);
        WriteImage(next.FromSurface, 1, _linear, next.Thickness.View);
        WriteImage(next.FromSmoothing, 0, _nearest, next.Smoothing.View);
        WriteImage(next.FromSmoothing, 1, _linear, next.Thickness.View);
        targets = next;
    }

    /// <summary>
    /// Records the depth, thickness and smoothing passes for one view, outside any rendering. The opaque scene inputs
    /// must be readable; liquid behind them is left out.
    /// </summary>
    public void RecordSurface(CommandBuffer cmd, DescriptorSet frame, DescriptorSet opaqueScene, Camera camera,
        Targets targets, GpuProfiler profiler)
    {
        var sets = stackalloc DescriptorSet[] { frame, opaqueScene, _slots[_slot].Set };
        Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _layout, 0, 3, sets, 0, null);
        var constants = CameraConstants(camera, targets.Extent);
        constants.Target.Z = SurfaceRadiusScale;

        var scope = profiler.Begin(cmd, "Liquid depth");
        targets.Surface.BeginWrite(cmd);
        targets.Depth.BeginWrite(cmd);
        var color = Attachment(targets.Surface, AttachmentLoadOp.Clear);
        var depth = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = targets.Depth.View,
            ImageLayout = ImageLayout.DepthAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.DontCare,
            ClearValue = new ClearValue(depthStencil: new ClearDepthStencilValue(1f, 0)),
        };
        Begin(cmd, targets.Extent, &color, &depth);
        Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _depth);
        DrawParticles(cmd, ref constants);
        Vk.CmdEndRendering(cmd);
        profiler.End(cmd, scope);

        scope = profiler.Begin(cmd, "Liquid thickness");
        targets.Thickness.BeginWrite(cmd);
        color = Attachment(targets.Thickness, AttachmentLoadOp.Clear);
        constants.Target = new Vector4(targets.Thickness.Extent.Width, targets.Thickness.Extent.Height, 1, 0);
        Begin(cmd, targets.Thickness.Extent, &color, null);
        Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _thickness);
        DrawParticles(cmd, ref constants);
        Vk.CmdEndRendering(cmd);
        targets.Thickness.BeginRead(cmd);
        targets.Surface.BeginRead(cmd);
        profiler.End(cmd, scope);

        if (_iterations == 0) return;
        scope = profiler.Begin(cmd, "Liquid smoothing");
        Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _smooth);
        constants.Up.W = 0;
        for (var i = 0; i < _iterations; i++)
        {
            Smooth(cmd, ref constants, targets.Extent, targets.FromSurface, targets.Smoothing, new Vector2(1, 0));
            Smooth(cmd, ref constants, targets.Extent, targets.FromSmoothing, targets.Surface, new Vector2(0, 1));
        }
        profiler.End(cmd, scope);
    }

    /// <summary>Draws the liquid surface into the scene rendering that is recording, testing and writing its depth.</summary>
    public void RecordComposite(CommandBuffer cmd, DescriptorSet frame, DescriptorSet opaqueScene, Camera camera, Targets targets)
    {
        var sets = stackalloc DescriptorSet[] { frame, opaqueScene, _slots[_slot].Set, targets.FromSurface };
        Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _layout, 0, 4, sets, 0, null);
        Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _composite);
        var constants = CameraConstants(camera, targets.Extent);
        Vk.CmdPushConstants(cmd, _layout, Stages, 0, (uint)sizeof(Constants), &constants);
        Vk.CmdDraw(cmd, 3, 1, 0, 0);
    }

    private void Smooth(CommandBuffer cmd, ref Constants constants, Extent2D extent, DescriptorSet source, RenderTarget destination,
        Vector2 step)
    {
        destination.BeginWrite(cmd);
        var color = Attachment(destination, AttachmentLoadOp.DontCare);
        Begin(cmd, extent, &color, null);
        Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _layout, 3, 1, in source, 0, null);
        constants.Target = new Vector4(extent.Width, extent.Height, step.X, step.Y);
        fixed (Constants* pushed = &constants)
            Vk.CmdPushConstants(cmd, _layout, Stages, 0, (uint)sizeof(Constants), pushed);
        Vk.CmdDraw(cmd, 3, 1, 0, 0);
        Vk.CmdEndRendering(cmd);
        destination.BeginRead(cmd);
    }

    private void DrawParticles(CommandBuffer cmd, ref Constants constants)
    {
        foreach (var draw in _draws)
        {
            constants.Up.W = draw.Volume;
            fixed (Constants* pushed = &constants)
                Vk.CmdPushConstants(cmd, _layout, Stages, 0, (uint)sizeof(Constants), pushed);
            Vk.CmdDraw(cmd, 4, draw.Count, 0, draw.First);
        }
    }

    private static Constants CameraConstants(Camera camera, Extent2D extent)
    {
        var orthographic = camera.Projection == ProjectionMode.Orthographic;
        var pixels = extent.Height * 0.5f / (orthographic ? camera.OrthographicSize : MathF.Tan(camera.FieldOfView * 0.5f));
        return new Constants
        {
            Camera = new Vector4(camera.Position, orthographic ? 1 : 0),
            Right = new Vector4(camera.Right, pixels),
            Up = new Vector4(camera.Up, 0),
            Target = new Vector4(extent.Width, extent.Height, 0, 0),
        };
    }

    private void Begin(CommandBuffer cmd, Extent2D extent, RenderingAttachmentInfo* color, RenderingAttachmentInfo* depth)
    {
        var rendering = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D(default, extent),
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = color,
            PDepthAttachment = depth,
        };
        Vk.CmdBeginRendering(cmd, in rendering);
        var viewport = new Viewport(0, 0, extent.Width, extent.Height, 0, 1);
        var scissor = new Rect2D(default, extent);
        Vk.CmdSetViewport(cmd, 0, 1, in viewport);
        Vk.CmdSetScissor(cmd, 0, 1, in scissor);
    }

    private static RenderingAttachmentInfo Attachment(RenderTarget target, AttachmentLoadOp load) => new()
    {
        SType = StructureType.RenderingAttachmentInfo,
        ImageView = target.View,
        ImageLayout = ImageLayout.ColorAttachmentOptimal,
        LoadOp = load,
        StoreOp = AttachmentStoreOp.Store,
    };

    private DescriptorSetLayout CreateSetLayout(string name, DescriptorType first, DescriptorType second)
    {
        var bindings = stackalloc DescriptorSetLayoutBinding[] { new(0, first, 1, Stages), new(1, second, 1, Stages) };
        var info = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 2,
            PBindings = bindings,
        };
        Vk.CreateDescriptorSetLayout(_gd.Device, in info, null, out var layout).ThrowOnError("vkCreateDescriptorSetLayout");
        _gd.SetName(layout, name);
        return layout;
    }

    private PipelineLayout CreatePipelineLayout(params DescriptorSetLayout[] sets)
    {
        var range = new PushConstantRange(Stages, 0, (uint)sizeof(Constants));
        fixed (DescriptorSetLayout* layouts = sets)
        {
            var info = new PipelineLayoutCreateInfo
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = (uint)sets.Length,
                PSetLayouts = layouts,
                PushConstantRangeCount = 1,
                PPushConstantRanges = &range,
            };
            Vk.CreatePipelineLayout(_gd.Device, in info, null, out var layout).ThrowOnError("vkCreatePipelineLayout");
            _gd.SetName(layout, "Liquid layout");
            return layout;
        }
    }

    private DescriptorPool CreatePool(string name, uint sets, DescriptorPoolSize size)
    {
        var info = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = sets,
            PoolSizeCount = 1,
            PPoolSizes = &size,
        };
        Vk.CreateDescriptorPool(_gd.Device, in info, null, out var pool).ThrowOnError("vkCreateDescriptorPool");
        _gd.SetName(pool, name);
        return pool;
    }

    private DescriptorSet AllocateSet(DescriptorPool pool, DescriptorSetLayout layout, string name)
    {
        var info = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = pool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout,
        };
        Vk.AllocateDescriptorSets(_gd.Device, in info, out var set).ThrowOnError("vkAllocateDescriptorSets");
        _gd.SetName(set, name);
        return set;
    }

    private void WriteBuffer(DescriptorSet set, uint binding, GpuBuffer buffer)
    {
        var info = new DescriptorBufferInfo(buffer.Handle, 0, buffer.Size);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = binding,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &info,
        };
        Vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
    }

    private void WriteImage(DescriptorSet set, uint binding, Sampler sampler, ImageView view)
    {
        var info = new DescriptorImageInfo(sampler, view, ImageLayout.ShaderReadOnlyOptimal);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = binding,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &info,
        };
        Vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
    }

    private Sampler CreateSampler(Filter filter, string name)
    {
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = filter,
            MinFilter = filter,
            MipmapMode = SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
        };
        Vk.CreateSampler(_gd.Device, in info, null, out var sampler).ThrowOnError("vkCreateSampler");
        _gd.SetName(sampler, name);
        return sampler;
    }

    public void Dispose()
    {
        foreach (var slot in _slots)
        {
            slot.Particles?.Dispose();
            slot.Volumes?.Dispose();
        }
        _gd.DeferDestroy(() =>
        {
            Vk.DestroyPipeline(_gd.Device, _depth, null);
            Vk.DestroyPipeline(_gd.Device, _thickness, null);
            Vk.DestroyPipeline(_gd.Device, _smooth, null);
            Vk.DestroyPipeline(_gd.Device, _composite, null);
            Vk.DestroyPipelineLayout(_gd.Device, _layout, null);
            Vk.DestroyDescriptorPool(_gd.Device, _slotPool, null);
            Vk.DestroyDescriptorSetLayout(_gd.Device, _particleLayout, null);
            Vk.DestroyDescriptorSetLayout(_gd.Device, _imageLayout, null);
            Vk.DestroySampler(_gd.Device, _linear, null);
            Vk.DestroySampler(_gd.Device, _nearest, null);
        });
    }
}
#endif
