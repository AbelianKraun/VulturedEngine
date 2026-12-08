using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

internal sealed unsafe partial class WaterRenderer
{
    private const int OceanSize = OceanSpectrum.Size;
    private const int CascadeCount = OceanSpectrum.Cascades;
    private const int MapLayers = CascadeCount * 3;
    private const int MapMips = 9;
    private const int SpectrumSamples = OceanSize * OceanSize * CascadeCount;
    private const ShaderStageFlags ComputeStage = ShaderStageFlags.ComputeBit;
    private const DescriptorType StorageBuffer = DescriptorType.StorageBuffer;
    private const DescriptorType StorageImage = DescriptorType.StorageImage;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct OceanConstants(Vector4 Clock, Vector4 Wind);

    private sealed class OceanResources(WaterRenderer owner) : IDisposable
    {
        private readonly GraphicsDevice _gd = owner._gd;
        private readonly GpuBuffer _spectrum = owner.CreateOceanBuffer(sizeof(Vector2), "Ocean initial spectrum");
        private readonly GpuBuffer _first = owner.CreateOceanBuffer(sizeof(Vector4), "Ocean FFT A");
        private readonly GpuBuffer _second = owner.CreateOceanBuffer(sizeof(Vector4), "Ocean FFT B");
        private readonly RenderTarget _maps = RenderTarget.StorageArray(owner._gd, OceanSize, MapLayers, MapMips, "Ocean spectral maps");
        private readonly DescriptorPool _pool = owner.CreatePool("Ocean descriptors", 3,
            new DescriptorPoolSize(StorageBuffer, 6), new DescriptorPoolSize(StorageImage, 2),
            new DescriptorPoolSize(DescriptorType.CombinedImageSampler, 1));

        public DescriptorSet Forward { get; private set; }
        public DescriptorSet Reverse { get; private set; }
        public DescriptorSet Sample { get; private set; }
        public Vector3 PreviousWind { get; set; }
        public bool Initialized { get; private set; }
        public bool ResetFoam { get; set; } = true;

        public void BindDescriptors(WaterRenderer renderer, OceanPipelines pipelines)
        {
            Forward = renderer.AllocateSet(_pool, pipelines.ComputeSet, "Ocean FFT forward");
            Reverse = renderer.AllocateSet(_pool, pipelines.ComputeSet, "Ocean FFT reverse");
            Sample = renderer.AllocateSet(_pool, pipelines.SampleSet, "Ocean surface maps");
            BindStorage(Forward, _first, _second);
            BindStorage(Reverse, _second, _first);
            renderer.WriteImage(Sample, 0, pipelines.Sampler, _maps.View);

            void BindStorage(DescriptorSet set, GpuBuffer source, GpuBuffer destination)
            {
                renderer.WriteBuffer(set, 0, _spectrum, StorageBuffer);
                renderer.WriteBuffer(set, 1, source, StorageBuffer);
                renderer.WriteBuffer(set, 2, destination, StorageBuffer);
                var info = new DescriptorImageInfo(default, _maps.MipView(0), ImageLayout.General);
                var write = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = set,
                    DstBinding = 3,
                    DescriptorCount = 1,
                    DescriptorType = StorageImage,
                    PImageInfo = &info,
                };
                _gd.Vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
            }
        }

        public void BeginResolve(CommandBuffer cmd)
        {
            ImageCommands.Transition(_gd.Vk, cmd, _maps.Image, new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, MapLayers),
                Initialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined, ImageLayout.General,
                Initialized ? SurfaceShaderStages | PipelineStageFlags2.AllTransferBit : PipelineStageFlags2.TopOfPipeBit,
                Initialized ? AccessFlags2.ShaderReadBit | AccessFlags2.TransferReadBit : AccessFlags2.None,
                PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderReadBit | AccessFlags2.ShaderWriteBit);
        }

        public void GenerateMips(CommandBuffer cmd)
        {
            ImageMips.Generate(_gd.Vk, cmd, _maps.Image, OceanSize, OceanSize, MapMips, MapLayers,
                ImageLayout.General, PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderWriteBit, SurfaceShaderStages);
            Initialized = true;
            ResetFoam = false;
        }

        public void Dispose()
        {
            _gd.DeferDestroy(() => _gd.Vk.DestroyDescriptorPool(_gd.Device, _pool, null));
            _spectrum.Dispose();
            _first.Dispose();
            _second.Dispose();
            _maps.Dispose();
        }
    }

    private sealed class OceanPipelines : IDisposable
    {
        private readonly GraphicsDevice _gd;
        public readonly DescriptorSetLayout ComputeSet, SampleSet;
        public readonly PipelineLayout ComputeLayout, GraphicsLayout;
        public readonly Pipeline Seed, Evolve, Stockham, Resolve, Graphics;
        public readonly Sampler Sampler;

        public OceanPipelines(WaterRenderer owner)
        {
            _gd = owner._gd;
            var vk = _gd.Vk;
            vk.GetPhysicalDeviceFormatProperties(_gd.PhysicalDevice, RenderTarget.HdrFormat, out var properties);
            const FormatFeatureFlags required = FormatFeatureFlags.StorageImageBit | FormatFeatureFlags.SampledImageFilterLinearBit
                | FormatFeatureFlags.BlitSrcBit | FormatFeatureFlags.BlitDstBit;
            if ((properties.OptimalTilingFeatures & required) != required)
                throw new NotSupportedException("The realistic ocean needs RGBA16F storage images with linear mip blits.");

            ComputeSet = owner.CreateSetLayout("Ocean compute resources", (StorageBuffer, ComputeStage),
                (StorageBuffer, ComputeStage), (StorageBuffer, ComputeStage), (StorageImage, ComputeStage));
            SampleSet = owner.CreateSetLayout("Ocean sampled resources", (DescriptorType.CombinedImageSampler, SurfaceStages));
            ComputeLayout = owner.CreatePipelineLayout("Ocean simulation layout", ComputeStage,
                (uint)sizeof(OceanConstants), ComputeSet);
            GraphicsLayout = owner.CreatePipelineLayout("Ocean surface layout", SurfaceStages,
                (uint)sizeof(WaterSurfaceUniforms), owner._frameLayout, owner._sceneLayout, owner._bodyLayout, SampleSet);
            Seed = PipelineFactory.CreateCompute(_gd, ComputeLayout, "ocean_seed.comp");
            Evolve = PipelineFactory.CreateCompute(_gd, ComputeLayout, "ocean_evolve.comp");
            Stockham = PipelineFactory.CreateCompute(_gd, ComputeLayout, "ocean_stockham.comp");
            Resolve = PipelineFactory.CreateCompute(_gd, ComputeLayout, "ocean_resolve.comp");
            Graphics = owner.CreateSurfacePipeline(GraphicsLayout, "ocean");
            var info = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                MipmapMode = SamplerMipmapMode.Linear,
                AddressModeU = SamplerAddressMode.Repeat,
                AddressModeV = SamplerAddressMode.Repeat,
                AddressModeW = SamplerAddressMode.ClampToEdge,
                MaxLod = MapMips - 1,
            };
            vk.CreateSampler(_gd.Device, in info, null, out Sampler).ThrowOnError("vkCreateSampler (ocean)");
            _gd.SetName(Sampler, "Ocean periodic trilinear sampler");
        }

        public void Dispose()
        {
            _gd.DeferDestroy(() =>
            {
                var vk = _gd.Vk;
                vk.DestroyPipeline(_gd.Device, Seed, null);
                vk.DestroyPipeline(_gd.Device, Evolve, null);
                vk.DestroyPipeline(_gd.Device, Stockham, null);
                vk.DestroyPipeline(_gd.Device, Resolve, null);
                vk.DestroyPipeline(_gd.Device, Graphics, null);
                vk.DestroyPipelineLayout(_gd.Device, ComputeLayout, null);
                vk.DestroyPipelineLayout(_gd.Device, GraphicsLayout, null);
                vk.DestroyDescriptorSetLayout(_gd.Device, ComputeSet, null);
                vk.DestroyDescriptorSetLayout(_gd.Device, SampleSet, null);
                vk.DestroySampler(_gd.Device, Sampler, null);
            });
        }
    }

    private OceanPipelines? _fft;

    private GpuBuffer CreateOceanBuffer(int elementSize, string name) =>
        new(_gd, (ulong)(SpectrumSamples * elementSize), BufferUsageFlags.StorageBufferBit, DeviceMemory, name);

    public void RecordOceanSimulation(CommandBuffer cmd, float delta, GpuProfiler profiler)
    {
        var scope = -1;
        foreach (var (body, surface) in _surfaces)
        {
            if (!body.HasOceanWaves || body.Current.Preset != WaterPreset.Realistic)
            {
                if (surface.Ocean is { } paused) paused.ResetFoam = true;
                continue;
            }

            var pipelines = _fft ??= new OceanPipelines(this);
            if (surface.Ocean is null)
            {
                surface.Ocean = new OceanResources(this);
                surface.Ocean.BindDescriptors(this, pipelines);
            }

            if (scope == -1) scope = profiler.Begin(cmd, "Ocean FFT and mips");
            RecordOcean(cmd, body, surface.Ocean, pipelines, delta);
        }
        if (scope != -1) profiler.End(cmd, scope);
    }

    private void RecordOcean(CommandBuffer cmd, WaterBody body, OceanResources ocean, OceanPipelines pipelines, float delta)
    {
        var wind = new Vector3(OceanSpectrum.WindDirection(body.WindDirectionDegrees), Math.Clamp(body.Current.WindSpeed, 0, 35));
        var refresh = !ocean.Initialized || wind != ocean.PreviousWind;
        ocean.PreviousWind = wind;
        var constants = new OceanConstants(
            new Vector4((float)body.Seconds, delta, ocean.ResetFoam || refresh ? 1 : 0, 0), new Vector4(wind, 0));
        Vk.CmdPushConstants(cmd, pipelines.ComputeLayout, ComputeStage, 0, (uint)sizeof(OceanConstants), &constants);
        if (refresh) Dispatch(pipelines.Seed, ocean.Forward, OceanSize / 8, OceanSize / 8, CascadeCount);
        Dispatch(pipelines.Evolve, ocean.Forward, OceanSize / 8, OceanSize / 8, CascadeCount);
        Dispatch(pipelines.Stockham, ocean.Forward, OceanSize, CascadeCount, 1);
        Dispatch(pipelines.Stockham, ocean.Reverse, OceanSize, CascadeCount, 1);

        ocean.BeginResolve(cmd);
        Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, pipelines.Resolve);
        var resolveSet = ocean.Forward;
        Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, pipelines.ComputeLayout, 0, 1, in resolveSet, 0, null);
        Vk.CmdDispatch(cmd, OceanSize / 8, OceanSize / 8, CascadeCount);
        ocean.GenerateMips(cmd);

        void Dispatch(Pipeline pipeline, DescriptorSet set, uint x, uint y, uint z)
        {
            Vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, pipeline);
            Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, pipelines.ComputeLayout, 0, 1, in set, 0, null);
            Vk.CmdDispatch(cmd, x, y, z);
            Barrier(cmd, PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderWriteBit | AccessFlags2.ShaderReadBit);
        }
    }
}
