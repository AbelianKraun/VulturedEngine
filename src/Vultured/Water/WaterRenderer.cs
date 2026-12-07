using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

internal sealed unsafe partial class WaterRenderer : IDisposable
{
    private const ShaderStageFlags SurfaceStages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;
    private const PipelineStageFlags2 SurfaceShaderStages = PipelineStageFlags2.VertexShaderBit | PipelineStageFlags2.FragmentShaderBit;
    private const MemoryPropertyFlags DeviceMemory = MemoryPropertyFlags.DeviceLocalBit;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct SurfaceConstants(
        Vector4 OriginAndTime, Vector4 RippleGrid, Vector4 Absorption, Vector4 DeepColor, Vector4 Flow, Vector4 Shore);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct StepConstants(Vector4 Impulse, Vector4 Settings);

    private sealed class Surface(Mesh? mesh, GpuBuffer[] buffers, DescriptorPool pool, DescriptorSet[] sets,
        int version, Texture flow, Texture normal)
    {
        public readonly Mesh? Mesh = mesh;
        public readonly GpuBuffer[] Buffers = buffers;
        public readonly DescriptorPool Pool = pool;
        public readonly DescriptorSet[] Sets = sets;
        public readonly int Version = version;
        public readonly Texture Flow = flow, Normal = normal;
        public int Current;
        public OceanResources? Ocean;
    }

    // RippleGrid.w in the surface constants: how the shaders place and shade the surface.
    private const float OpenOcean = 0, CurrentOrStill = 1, OceanInShape = 2;

    private readonly GraphicsDevice _gd;
    private Vk Vk => _gd.Vk;
    private readonly SampleCountFlags _samples;
    private readonly DescriptorSetLayout _frameLayout, _sceneLayout, _bodyLayout;
    private readonly PipelineLayout _graphicsLayout, _computeLayout;
    private readonly Pipeline _graphicsPipeline, _computePipeline;
    private Pipeline _prepassPipeline;
    private readonly Sampler _colorSampler, _depthSampler;
    private readonly GpuBuffer _waves;
    private readonly Dictionary<WaterBody, Surface> _surfaces = [];
    private readonly uint[] _oceanIndexCounts = new uint[OceanGrid.Levels];
    private Mesh? _oceanMesh;
    private SceneInputs? _inputs;

    public WaterRenderer(GraphicsDevice gd, DescriptorSetLayout frameLayout, SampleCountFlags samples)
    {
        _gd = gd;
        _samples = samples;
        _frameLayout = frameLayout;
        _sceneLayout = CreateSetLayout("Water opaque inputs",
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit));
        _bodyLayout = CreateSetLayout("Water surface resources",
            (DescriptorType.StorageBuffer, SurfaceStages | ShaderStageFlags.ComputeBit),
            (DescriptorType.StorageBuffer, ShaderStageFlags.ComputeBit),
            (DescriptorType.UniformBuffer, SurfaceStages),
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit));
        _graphicsLayout = CreatePipelineLayout("Water surface layout", SurfaceStages,
            (uint)sizeof(SurfaceConstants), frameLayout, _sceneLayout, _bodyLayout);
        _computeLayout = CreatePipelineLayout("Water ripple layout", ShaderStageFlags.ComputeBit,
            (uint)sizeof(StepConstants), _bodyLayout);
        _graphicsPipeline = CreateSurfacePipeline(_graphicsLayout, "water");
        _computePipeline = PipelineFactory.CreateCompute(gd, _computeLayout, "water_ripple.comp");
        _colorSampler = CreateClampSampler(Filter.Linear, "Water opaque colour sampler");
        _depthSampler = CreateClampSampler(Filter.Nearest, "Water opaque depth sampler");
        _waves = GpuBuffer.CreateWithData<Vector4>(gd, [.. WaterBody.GerstnerWaves, .. ToonWaves.Waves], BufferUsageFlags.UniformBufferBit, "Analytic ocean waves");
    }

    public bool Active => _surfaces.Count != 0;
    internal IEnumerable<WaterBody> Bodies => _surfaces.Keys;

    private Pipeline CreateSurfacePipeline(PipelineLayout layout, string shader) =>
        PipelineFactory.Create(_gd, layout, SurfaceOptions(shader));

    private PipelineOptions SurfaceOptions(string shader) => new(
        shader + ".vert", shader + ".frag", VertexInput.PositionNormalUv, RenderTarget.HdrFormat, _samples,
        CompareOp.LessOrEqual, DepthWrite: true);

    // Still and flowing water reflects the screen through the material SSR pass, which traces what the prepass drew.
    private static bool ReflectsScreen(WaterBody body, bool open) =>
        !open && !body.HasOceanWaves && body.Current.ScreenReflections;

    public void Add(WaterBody body, Texture defaultTexture)
    {
        if (body.Surface is null) _oceanMesh ??= Mesh.Create(_gd, OceanGrid.Create(_oceanIndexCounts));
        var buffers = new[]
        {
            GpuBuffer.CreateWithData(_gd, body.Ripples.Cells, BufferUsageFlags.StorageBufferBit, "Water ripple grid A"),
            new GpuBuffer(_gd, (ulong)(RippleGrid.Size * RippleGrid.Size * sizeof(Vector2)),
                BufferUsageFlags.StorageBufferBit, DeviceMemory, "Water ripple grid B"),
        };
        var pool = CreatePool("Water surface descriptors", 2,
            new DescriptorPoolSize(DescriptorType.StorageBuffer, 4),
            new DescriptorPoolSize(DescriptorType.UniformBuffer, 2),
            new DescriptorPoolSize(DescriptorType.CombinedImageSampler, 4));
        var sets = new DescriptorSet[2];
        var flow = body.FlowTexture ?? defaultTexture;
        var normal = body.NormalTexture ?? defaultTexture;
        for (var i = 0; i < sets.Length; i++)
        {
            var set = sets[i] = AllocateSet(pool, _bodyLayout, $"Water surface grid {i}");
            WriteBuffer(set, 0, buffers[i], DescriptorType.StorageBuffer);
            WriteBuffer(set, 1, buffers[1 - i], DescriptorType.StorageBuffer);
            WriteBuffer(set, 2, _waves, DescriptorType.UniformBuffer);
            WriteImage(set, 3, flow.Sampler, flow.View);
            WriteImage(set, 4, normal.Sampler, normal.View);
        }
        var mesh = body.Surface is { } geometry ? Mesh.Create(_gd, geometry) : null;
        _surfaces.Add(body, new Surface(mesh, buffers, pool, sets, body.SurfaceVersion, flow, normal));
    }

    /// <summary>Rebuilds the GPU copy of <paramref name="body"/> when its surface, ripple area or textures changed.</summary>
    public void Refresh(WaterBody body, Texture defaultTexture)
    {
        var surface = _surfaces[body];
        if (surface.Version == body.SurfaceVersion && surface.Flow == (body.FlowTexture ?? defaultTexture)
            && surface.Normal == (body.NormalTexture ?? defaultTexture)) return;
        Release(body, surface);
        Add(body, defaultTexture);
    }

    public bool Remove(WaterBody body)
    {
        if (!_surfaces.TryGetValue(body, out var surface)) return false;
        Release(body, surface);
        body.Owner = null;
        if (_surfaces.Count == 0) DisposeInputs();
        return true;
    }

    private void Release(WaterBody body, Surface surface)
    {
        _surfaces.Remove(body);
        surface.Mesh?.Dispose();
        surface.Ocean?.Dispose();
        foreach (var buffer in surface.Buffers) buffer.Dispose();
        _gd.DeferDestroy(() => Vk.DestroyDescriptorPool(_gd.Device, surface.Pool, null));
    }

    public void RecordSimulation(CommandBuffer cmd, float delta)
    {
        // The same queue uses these grids in consecutive frames. Order transfers and last frame's draw
        // before any new read or write, even if a different frame slot is in flight.
        Barrier(cmd,
            PipelineStageFlags2.TransferBit | PipelineStageFlags2.ComputeShaderBit | SurfaceShaderStages,
            AccessFlags2.TransferWriteBit | AccessFlags2.ShaderWriteBit | AccessFlags2.ShaderReadBit);
        Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _computePipeline);
        foreach (var (body, surface) in _surfaces)
        {
            var steps = body.AdvanceClock(delta);
            if (steps == 0) continue;

            foreach (var impulse in body.PendingImpulses)
            {
                body.Ripples.Impulse(in impulse);
                Dispatch(cmd, surface, new StepConstants(new Vector4(impulse.GridPosition, impulse.GridRadius, impulse.Velocity), default));
                body.HasRipples = true;
            }
            body.PendingImpulses.Clear();
            if (!body.HasRipples) continue;

            var step = new StepConstants(default, new Vector4(body.Ripples.CourantSquared, RippleGrid.Damping, 0, 0));
            for (var i = 0; i < steps; i++)
            {
                body.Ripples.Step();
                Dispatch(cmd, surface, step);
            }
        }
    }

    private void Dispatch(CommandBuffer cmd, Surface surface, StepConstants constants)
    {
        var set = surface.Sets[surface.Current];
        Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _computeLayout, 0, 1, in set, 0, null);
        Vk.CmdPushConstants(cmd, _computeLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(StepConstants), &constants);
        Vk.CmdDispatch(cmd, RippleGrid.Size / 8, RippleGrid.Size / 8, 1);
        surface.Current = 1 - surface.Current;
        // Order writes to the next grid and reads from the old grid before swapping them.
        Barrier(cmd, PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderWriteBit | AccessFlags2.ShaderReadBit);
    }

    private void Barrier(CommandBuffer cmd, PipelineStageFlags2 src, AccessFlags2 access)
    {
        var barrier = new MemoryBarrier2
        {
            SType = StructureType.MemoryBarrier2,
            SrcStageMask = src,
            SrcAccessMask = access,
            DstStageMask = PipelineStageFlags2.ComputeShaderBit | SurfaceShaderStages,
            DstAccessMask = AccessFlags2.ShaderReadBit | AccessFlags2.ShaderWriteBit,
        };
        var dependency = new DependencyInfo
        {
            SType = StructureType.DependencyInfo,
            MemoryBarrierCount = 1,
            PMemoryBarriers = &barrier,
        };
        Vk.CmdPipelineBarrier2(cmd, in dependency);
    }

    /// <summary>
    /// Draws the depth, roughness and motion of the surfaces that reflect the screen into the screen prepass that is
    /// recording, so the SSR pass traces their reflections.
    /// </summary>
    public void RecordPrepass(CommandBuffer cmd, DescriptorSet frame)
    {
        var bound = false;
        foreach (var (body, surface) in _surfaces)
        {
            if (!ReflectsScreen(body, surface.Mesh is null)) continue;
            if (!bound)
            {
                if (_prepassPipeline.Handle == 0)
                    _prepassPipeline = PipelineFactory.Create(_gd, _graphicsLayout,
                        ScreenSpacePasses.PrepassOptions(SurfaceOptions("water")));
                Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _prepassPipeline);
                Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _graphicsLayout, 0, 1, in frame, 0, null);
                bound = true;
            }
            Draw(cmd, _graphicsLayout, surface, Constants(body, false, default));
        }
    }

    public void RecordSurfaces(CommandBuffer cmd, DescriptorSet frame, Camera camera)
    {
        var sets = stackalloc DescriptorSet[] { frame, _inputs!.Set };
        Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _graphicsLayout, 0, 2, sets, 0, null);
        var cameraX = MathF.Floor(camera.Position.X / OceanGrid.NearSpacing) * OceanGrid.NearSpacing;
        var cameraZ = MathF.Floor(camera.Position.Z / OceanGrid.NearSpacing) * OceanGrid.NearSpacing;
        var level = 0;
        var reach = OceanGrid.HalfWidth * OceanGrid.NearSpacing;
        while (level < OceanGrid.Levels - 1 && reach < camera.Far + 4)
        {
            level++;
            reach *= 2;
        }
        foreach (var (body, surface) in _surfaces)
        {
            var open = surface.Mesh is null;
            var settings = body.Current;
            var fft = body.HasOceanWaves && settings.Preset == WaterPreset.Realistic && surface.Ocean is not null ? _fft : null;
            var layout = fft?.GraphicsLayout ?? _graphicsLayout;
            Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, fft?.Graphics ?? _graphicsPipeline);
            if (fft is not null)
            {
                var maps = surface.Ocean!.Sample;
                Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, layout, 3, 1, in maps, 0, null);
            }

            Draw(cmd, layout, surface, Constants(body, open, new Vector2(cameraX, cameraZ)), level);
        }
    }

    // oceanCenter is the camera position snapped to the open ocean's grid.
    private SurfaceConstants Constants(WaterBody body, bool open, Vector2 oceanCenter)
    {
        var settings = body.Current;
        var oceanWaves = body.HasOceanWaves;
        var screenReflections = ReflectsScreen(body, open);
        return new SurfaceConstants(
            new Vector4(oceanCenter, body.Elevation, (float)body.Seconds),
            new Vector4(body.Ripples.Origin, 1 / body.Ripples.Spacing, open ? OpenOcean : oceanWaves ? OceanInShape : CurrentOrStill),
            new Vector4(settings.Absorption, settings.NormalTiling),
            new Vector4(settings.DeepColor, settings.Waves == WaterWaves.Flow ? settings.FlowDistance : 0),
            new Vector4(WaterFlow.Phases(body.Seconds * settings.FlowRate), oceanWaves ? (float)settings.Preset : 0),
            new Vector4(settings.ShoreBlend, screenReflections ? 1 : 0, settings.RainRipples ? 1 : 0, settings.Roughness));
    }

    private void Draw(CommandBuffer cmd, PipelineLayout layout, Surface surface, SurfaceConstants constants, int level = 0)
    {
        var mesh = surface.Mesh ?? _oceanMesh!;
        var bodySet = surface.Sets[surface.Current];
        Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, layout, 2, 1, in bodySet, 0, null);
        Vk.CmdPushConstants(cmd, layout, SurfaceStages, 0, (uint)sizeof(SurfaceConstants), &constants);
        var vertex = mesh.Vertices.Handle;
        ulong offset = 0;
        Vk.CmdBindVertexBuffers(cmd, 0, 1, in vertex, in offset);
        Vk.CmdBindIndexBuffer(cmd, mesh.Indices.Handle, 0, IndexType.Uint32);
        Vk.CmdDrawIndexed(cmd, surface.Mesh is null ? _oceanIndexCounts[level] : mesh.IndexCount, 1, 0, 0, 0);
    }

    private DescriptorSetLayout CreateSetLayout(string name, params (DescriptorType Type, ShaderStageFlags Stages)[] fields)
    {
        var bindings = stackalloc DescriptorSetLayoutBinding[fields.Length];
        for (var i = 0; i < fields.Length; i++)
            bindings[i] = new DescriptorSetLayoutBinding((uint)i, fields[i].Type, 1, fields[i].Stages);
        var info = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = (uint)fields.Length,
            PBindings = bindings,
        };
        Vk.CreateDescriptorSetLayout(_gd.Device, in info, null, out var layout).ThrowOnError("vkCreateDescriptorSetLayout");
        _gd.SetName(layout, name);
        return layout;
    }

    private PipelineLayout CreatePipelineLayout(string name, ShaderStageFlags stages, uint bytes, params DescriptorSetLayout[] sets)
    {
        var range = new PushConstantRange(stages, 0, bytes);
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
            _gd.SetName(layout, name);
            return layout;
        }
    }

    private DescriptorPool CreatePool(string name, uint setCount, params DescriptorPoolSize[] sizes)
    {
        fixed (DescriptorPoolSize* poolSizes = sizes)
        {
            var info = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                MaxSets = setCount,
                PoolSizeCount = (uint)sizes.Length,
                PPoolSizes = poolSizes,
            };
            Vk.CreateDescriptorPool(_gd.Device, in info, null, out var pool).ThrowOnError("vkCreateDescriptorPool");
            _gd.SetName(pool, name);
            return pool;
        }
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

    private void WriteBuffer(DescriptorSet set, uint binding, GpuBuffer buffer, DescriptorType type)
    {
        var info = new DescriptorBufferInfo(buffer.Handle, 0, buffer.Size);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = binding,
            DescriptorCount = 1,
            DescriptorType = type,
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

    public void Dispose()
    {
        foreach (var body in _surfaces.Keys.ToArray()) Remove(body);
        DisposeInputs();
        _fft?.Dispose();
        _waves.Dispose();
        _oceanMesh?.Dispose();
        _gd.DeferDestroy(() =>
        {
            Vk.DestroyPipeline(_gd.Device, _graphicsPipeline, null);
            if (_prepassPipeline.Handle != 0) Vk.DestroyPipeline(_gd.Device, _prepassPipeline, null);
            Vk.DestroyPipeline(_gd.Device, _computePipeline, null);
            Vk.DestroyPipelineLayout(_gd.Device, _graphicsLayout, null);
            Vk.DestroyPipelineLayout(_gd.Device, _computeLayout, null);
            Vk.DestroyDescriptorSetLayout(_gd.Device, _sceneLayout, null);
            Vk.DestroyDescriptorSetLayout(_gd.Device, _bodyLayout, null);
            Vk.DestroySampler(_gd.Device, _colorSampler, null);
            Vk.DestroySampler(_gd.Device, _depthSampler, null);
        });
    }
}
