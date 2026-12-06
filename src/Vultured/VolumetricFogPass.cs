using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;

namespace Vultured;

internal sealed unsafe class VolumetricFogPass : IDisposable
{
    private const PipelineStageFlags2 Compute = PipelineStageFlags2.ComputeShaderBit;
    private const PipelineStageFlags2 Fragment = PipelineStageFlags2.FragmentShaderBit;
    private const ImageLayout ReadOnly = ImageLayout.ShaderReadOnlyOptimal;
    private const ImageLayout Storage = ImageLayout.General;
    private const AccessFlags2 Read = AccessFlags2.ShaderReadBit;
    private const AccessFlags2 Write = AccessFlags2.ShaderWriteBit;
    private static readonly ImageSubresourceRange ColorRange = new(ImageAspectFlags.ColorBit, 0, 1, 0, 1);

    [InlineArray(2 * VolumetricFogSettings.MaxVolumes)]
    private struct VolumeVectors { private Vector4 _first; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Uniforms
    {
        public Matrix4x4 PreviousViewProjection;
        public Vector4 PreviousGrid;
        public Vector4 Height;
        public Vector4 AlbedoPhase;
        public Vector4 WindTime;
        public Vector4 Jitter;
        public VolumeVectors Volumes;
    }

    private sealed class VolumeImage : IDisposable
    {
        private readonly GraphicsDevice _gd;
        private readonly GpuAllocation _allocation;
        public readonly Image Image;
        public readonly ImageView View;

        public VolumeImage(GraphicsDevice gd, uint slices, string name)
        {
            _gd = gd;
            var info = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type3D,
                Format = RenderTarget.HdrFormat,
                Extent = new Extent3D(FogMath.Width, FogMath.Height, slices),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit,
            };
            gd.Vk.CreateImage(gd.Device, in info, null, out Image).ThrowOnError("vkCreateImage (fog)");
            gd.SetName(Image, name);
            gd.Vk.GetImageMemoryRequirements(gd.Device, Image, out var requirements);
            _allocation = gd.Allocator.Allocate(requirements, MemoryPropertyFlags.DeviceLocalBit, linear: false);
            gd.Vk.BindImageMemory(gd.Device, Image, _allocation.Memory, _allocation.Offset).ThrowOnError("vkBindImageMemory (fog)");
            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = Image,
                ViewType = ImageViewType.Type3D,
                Format = info.Format,
                SubresourceRange = ColorRange,
            };
            gd.Vk.CreateImageView(gd.Device, in viewInfo, null, out View).ThrowOnError("vkCreateImageView (fog)");
            gd.SetName(View, name + " view");
        }

        public void Retire() => _gd.DeferDestroy(Dispose);

    public void Dispose()
        {
            _gd.DeferDestroy(() =>
            {
                _gd.Vk.DestroyImageView(_gd.Device, View, null);
                _gd.Vk.DestroyImage(_gd.Device, Image, null);
                _gd.Allocator.Free(_allocation);
            });
        }
    }

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly VolumeImage[] _scattering;
    private readonly VolumeImage _integrated;
    private readonly GpuBuffer[] _uniformBuffers;
    private readonly DescriptorPool _pool;
    private readonly DescriptorSetLayout _setLayout;
    private readonly DescriptorSet[] _sets;
    private readonly PipelineLayout _layout;
    private readonly Pipeline _inject;
    private readonly Pipeline _integrate;
    private Matrix4x4 _previousViewProjection;
    private Vector2 _previousGrid;
    private Vector4 _previousHeight;
    private Vector4 _previousAlbedoPhase;
    private Vector3 _previousWind;
    private uint _previousVersion;
    private uint _frameNumber;
    private bool _initialized;
    private bool _historyValid;
    private bool _enabled;

    public ImageView View => _integrated.View;
    public Sampler Sampler { get; }

    public VolumetricFogPass(GraphicsDevice gd, DescriptorSetLayout frameLayout, int frames)
    {
        _gd = gd;
        _vk = gd.Vk;
        _scattering = new VolumeImage[frames];
        _uniformBuffers = new GpuBuffer[frames];
        _sets = new DescriptorSet[frames];
        _integrated = new VolumeImage(gd, FogMath.Slices + 1, "Integrated fog");
        for (var i = 0; i < frames; i++)
        {
            _scattering[i] = new VolumeImage(gd, FogMath.Slices, $"Fog scattering {i}");
            _uniformBuffers[i] = new GpuBuffer(gd, (ulong)sizeof(Uniforms), BufferUsageFlags.UniformBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"Fog uniforms {i}");
        }

        var samplerInfo = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MinFilter = Filter.Linear,
            MagFilter = Filter.Linear,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
        };
        _vk.CreateSampler(gd.Device, in samplerInfo, null, out var sampler).ThrowOnError("vkCreateSampler (fog)");
        Sampler = sampler;
        gd.SetName(sampler, "Fog volume sampler");

        var bindings = stackalloc DescriptorSetLayoutBinding[]
        {
            new(0, DescriptorType.StorageImage, 1, ShaderStageFlags.ComputeBit),
            new(1, DescriptorType.CombinedImageSampler, 1, ShaderStageFlags.ComputeBit),
            new(2, DescriptorType.StorageImage, 1, ShaderStageFlags.ComputeBit),
            new(3, DescriptorType.UniformBuffer, 1, ShaderStageFlags.ComputeBit),
        };
        var setInfo = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 4,
            PBindings = bindings,
        };
        _vk.CreateDescriptorSetLayout(gd.Device, in setInfo, null, out _setLayout)
            .ThrowOnError("vkCreateDescriptorSetLayout (fog)");
        gd.SetName(_setLayout, "Fog compute set layout");
        var sizes = stackalloc DescriptorPoolSize[]
        {
            new(DescriptorType.StorageImage, (uint)frames * 2),
            new(DescriptorType.CombinedImageSampler, (uint)frames),
            new(DescriptorType.UniformBuffer, (uint)frames),
        };
        var poolInfo = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = (uint)frames,
            PoolSizeCount = 3,
            PPoolSizes = sizes,
        };
        _vk.CreateDescriptorPool(gd.Device, in poolInfo, null, out _pool).ThrowOnError("vkCreateDescriptorPool (fog)");
        gd.SetName(_pool, "Fog descriptor pool");

        var computeSetLayout = _setLayout;
        var allocate = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _pool,
            DescriptorSetCount = 1,
            PSetLayouts = &computeSetLayout,
        };
        for (var i = 0; i < frames; i++)
        {
            _vk.AllocateDescriptorSets(gd.Device, in allocate, out _sets[i]).ThrowOnError("vkAllocateDescriptorSets (fog)");
            gd.SetName(_sets[i], $"Fog compute descriptors {i}");
            WriteDescriptors(i);
        }

        var layouts = stackalloc DescriptorSetLayout[] { frameLayout, _setLayout };
        var layoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 2,
            PSetLayouts = layouts,
        };
        _vk.CreatePipelineLayout(gd.Device, in layoutInfo, null, out _layout).ThrowOnError("vkCreatePipelineLayout (fog)");
        gd.SetName(_layout, "Fog compute layout");
        _inject = CreatePipeline("fog_inject.comp");
        _integrate = CreatePipeline("fog_integrate.comp");
    }

    private void WriteDescriptors(int slot)
    {
        var previous = (slot + _sets.Length - 1) % _sets.Length;
        var scattering = new DescriptorImageInfo(default, _scattering[slot].View, Storage);
        var history = new DescriptorImageInfo(Sampler, _scattering[previous].View, ReadOnly);
        var integrated = new DescriptorImageInfo(default, _integrated.View, Storage);
        var uniforms = new DescriptorBufferInfo(_uniformBuffers[slot].Handle, 0, _uniformBuffers[slot].Size);
        var writes = stackalloc WriteDescriptorSet[]
        {
            MakeWrite(_sets[slot], 0, DescriptorType.StorageImage, &scattering),
            MakeWrite(_sets[slot], 1, DescriptorType.CombinedImageSampler, &history),
            MakeWrite(_sets[slot], 2, DescriptorType.StorageImage, &integrated),
            MakeWrite(_sets[slot], 3, DescriptorType.UniformBuffer, buffer: &uniforms),
        };
        _vk.UpdateDescriptorSets(_gd.Device, 4, writes, 0, null);
    }

    private static WriteDescriptorSet MakeWrite(DescriptorSet set, uint binding, DescriptorType type,
        DescriptorImageInfo* image = null, DescriptorBufferInfo* buffer = null) => new()
    {
        SType = StructureType.WriteDescriptorSet,
        DstSet = set,
        DstBinding = binding,
        DescriptorCount = 1,
        DescriptorType = type,
        PImageInfo = image,
        PBufferInfo = buffer,
    };

    private Pipeline CreatePipeline(string name)
    {
        var module = ShaderCompiler.CompileEmbedded(_gd, name, ShaderKind.ComputeShader);
        try
        {
            byte* entryPoint = stackalloc byte[] { (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0 };
            var info = new ComputePipelineCreateInfo
            {
                SType = StructureType.ComputePipelineCreateInfo,
                Layout = _layout,
                Stage = new PipelineShaderStageCreateInfo
                {
                    SType = StructureType.PipelineShaderStageCreateInfo,
                    Stage = ShaderStageFlags.ComputeBit,
                    Module = module,
                    PName = entryPoint,
                },
            };
            _vk.CreateComputePipelines(_gd.Device, _gd.PipelineCache, 1, in info, null, out var pipeline)
                .ThrowOnError("vkCreateComputePipelines (fog)");
            _gd.SetName(pipeline, name);
            return pipeline;
        }
        finally
        {
            _vk.DestroyShaderModule(_gd.Device, module, null);
        }
    }

    public Vector4 Prepare(int slot, VolumetricFogSettings settings, in Matrix4x4 viewProjection,
        float near, float far, float time, WeatherState? weather = null)
    {
        var number = _frameNumber++;
        _enabled = settings.Enabled || weather is { FogDensity: > 0 };
        if (!_enabled)
        {
            _historyValid = false;
            return default;
        }

        var grid = new Vector2(near, FogMath.LogDepthRange(near, far));
        var height = new Vector4(FiniteClamp(weather?.FogDensity ?? settings.Density, 0, 10), FiniteClamp(settings.HeightFalloff, 0, 10),
            FiniteClamp(settings.BaseHeight, -float.MaxValue, float.MaxValue), FiniteClamp(settings.NoiseStrength, 0, 1));
        var albedoPhase = new Vector4(FiniteClamp(settings.Albedo.X, 0, 1), FiniteClamp(settings.Albedo.Y, 0, 1),
            FiniteClamp(settings.Albedo.Z, 0, 1), FiniteClamp(settings.Anisotropy, -0.95f, 0.95f));
        var wind = new Vector3(FiniteClamp(settings.Wind.X, -1000, 1000), FiniteClamp(settings.Wind.Y, -1000, 1000),
            FiniteClamp(settings.Wind.Z, -1000, 1000));
        if (weather is { } state) wind = new Vector3(state.Wind.X, 0, state.Wind.Y);
        var volumes = settings.Volumes;
        var reuse = _historyValid && settings.HistoryVersion == _previousVersion
            && height == _previousHeight && albedoPhase == _previousAlbedoPhase && wind == _previousWind;
        var uniforms = new Uniforms
        {
            PreviousViewProjection = _previousViewProjection,
            PreviousGrid = new Vector4(_previousGrid, reuse ? 1 : 0, volumes.Length),
            Height = height,
            AlbedoPhase = albedoPhase,
            WindTime = new Vector4(wind, time),
            Jitter = new Vector4(FogMath.Jitter(number), 0),
        };
        for (var i = 0; i < volumes.Length; i++)
        {
            uniforms.Volumes[2 * i] = volumes[i].CenterDensity;
            uniforms.Volumes[2 * i + 1] = volumes[i].ExtentsShape;
        }
        _uniformBuffers[slot].Write(new ReadOnlySpan<Uniforms>(in uniforms));
        _previousViewProjection = viewProjection;
        _previousGrid = grid;
        _previousHeight = height;
        _previousAlbedoPhase = albedoPhase;
        _previousWind = wind;
        _previousVersion = settings.HistoryVersion;
        _historyValid = true;
        return new Vector4(FogMath.Slices, grid.Y, 0, 0);
    }

    private static float FiniteClamp(float value, float min, float max) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : 0;

    public void Record(CommandBuffer cmd, int slot, DescriptorSet frameSet, GpuProfiler profiler)
    {
        if (!_initialized)
        {
            foreach (var volume in _scattering)
                Transition(cmd, volume, ImageLayout.Undefined, ReadOnly, PipelineStageFlags2.None, AccessFlags2.None, Compute, Read);
            Transition(cmd, _integrated, ImageLayout.Undefined, ReadOnly, PipelineStageFlags2.None, AccessFlags2.None, Fragment, Read);
            _initialized = true;
        }
        if (!_enabled) return;

        var sets = stackalloc DescriptorSet[] { frameSet, _sets[slot] };
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _layout, 0, 2, sets, 0, null);

        var scattering = _scattering[slot];
        var scope = profiler.Begin(cmd, "Fog scattering");
        Transition(cmd, scattering, ReadOnly, Storage, Compute, Read, Compute, Write);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _inject);
        _vk.CmdDispatch(cmd, (FogMath.Width + 7) / 8, (FogMath.Height + 7) / 8, FogMath.Slices);
        profiler.End(cmd, scope);

        scope = profiler.Begin(cmd, "Fog integration");
        Transition(cmd, scattering, Storage, Storage, Compute, Write, Compute, Read);
        Transition(cmd, _integrated, ReadOnly, Storage, Fragment, Read, Compute, Write);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, _integrate);
        _vk.CmdDispatch(cmd, (FogMath.Width + 7) / 8, (FogMath.Height + 7) / 8, 1);
        Transition(cmd, scattering, Storage, ReadOnly, Compute, Read | Write, Compute, Read);
        Transition(cmd, _integrated, Storage, ReadOnly, Compute, Write, Fragment, Read);
        profiler.End(cmd, scope);
    }

    private void Transition(CommandBuffer cmd, VolumeImage volume, ImageLayout from, ImageLayout to,
        PipelineStageFlags2 sourceStage, AccessFlags2 sourceAccess, PipelineStageFlags2 targetStage, AccessFlags2 targetAccess) =>
        ImageCommands.Transition(_vk, cmd, volume.Image, ColorRange, from, to, sourceStage, sourceAccess, targetStage, targetAccess);

    public void Retire() => _gd.DeferDestroy(Dispose);

    public void Dispose()
    {
        _vk.DestroyPipeline(_gd.Device, _integrate, null);
        _vk.DestroyPipeline(_gd.Device, _inject, null);
        _vk.DestroyPipelineLayout(_gd.Device, _layout, null);
        _vk.DestroyDescriptorPool(_gd.Device, _pool, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _setLayout, null);
        _vk.DestroySampler(_gd.Device, Sampler, null);
        foreach (var buffer in _uniformBuffers) buffer.Dispose();
        foreach (var volume in _scattering) volume.Dispose();
        _integrated.Dispose();
    }
}
