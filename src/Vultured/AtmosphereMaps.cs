using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>Compute-generated atmosphere tables. All accesses are ordered on the renderer's graphics queue.</summary>
internal sealed unsafe class AtmosphereMaps : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Parameters
    {
        public Matrix4x4 InverseViewProjection;
        public Vector4 Sun;
        public Vector4 Moon;
        public Vector4 View;
    }

    private sealed class Lookup : IDisposable
    {
        private readonly GraphicsDevice _gd;
        private readonly GpuAllocation? _allocation;
        public Image Image { get; }
        public ImageView View { get; }
        public Extent3D Size { get; }
        public ImageLayout Layout { get; set; }

        public Lookup(GraphicsDevice gd, string name, uint width, uint height, uint depth = 1)
        {
            _gd = gd;
            Size = new Extent3D(width, height, depth);
            const Format format = Format.R16G16B16A16Sfloat;
            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = depth == 1 ? ImageType.Type2D : ImageType.Type3D,
                Format = format,
                Extent = Size,
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit,
            };
            gd.Vk.CreateImage(gd.Device, in imageInfo, null, out var image).ThrowOnError("vkCreateImage");
            Image = image;
            try
            {
                gd.Vk.GetImageMemoryRequirements(gd.Device, image, out var requirements);
                var allocation = gd.Allocator.Allocate(requirements, MemoryPropertyFlags.DeviceLocalBit, linear: false);
                _allocation = allocation;
                gd.Vk.BindImageMemory(gd.Device, image, allocation.Memory, allocation.Offset).ThrowOnError("vkBindImageMemory");
                var viewInfo = new ImageViewCreateInfo
                {
                    SType = StructureType.ImageViewCreateInfo,
                    Image = image,
                    ViewType = depth == 1 ? ImageViewType.Type2D : ImageViewType.Type3D,
                    Format = format,
                    SubresourceRange = ColorRange,
                };
                gd.Vk.CreateImageView(gd.Device, in viewInfo, null, out var view).ThrowOnError("vkCreateImageView");
                View = view;
                gd.SetName(image, name);
                gd.SetName(view, name);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            _gd.Vk.DestroyImageView(_gd.Device, View, null);
            _gd.Vk.DestroyImage(_gd.Device, Image, null);
            if (_allocation is { } allocation) _gd.Allocator.Free(allocation);
        }
    }

    private readonly record struct Pass(Pipeline Pipeline, DescriptorSet Set, Lookup Output, Lookup? SecondOutput);
    private static readonly ImageSubresourceRange ColorRange = new(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
    private const PipelineStageFlags2 SampleStages = PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.FragmentShaderBit;
    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly List<Lookup> _images = [];
    private readonly List<Pass> _passes = [];
    private readonly DescriptorSetLayout _setLayout;
    private readonly DescriptorPool _pool;
    private readonly PipelineLayout _layout;
    private readonly Pass _transmittance;
    private readonly Pass _multiple;
    private readonly Pass _sky;
    private readonly Pass _aerial;
    private Parameters? _lastSky;
    private Parameters? _lastAerial;

    public Sampler Sampler { get; }
    public ImageView SkyView => _sky.Output.View;
    public ImageView AerialRadiance => _aerial.Output.View;
    public ImageView AerialTransmittance => _aerial.SecondOutput!.View;

    public AtmosphereMaps(GraphicsDevice gd)
    {
        _gd = gd;
        _vk = gd.Vk;
        try
        {
            _setLayout = CreateSetLayout();
            _pool = CreatePool();
            _layout = CreatePipelineLayout();
            var samplerInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                AddressModeU = SamplerAddressMode.ClampToEdge,
                AddressModeV = SamplerAddressMode.ClampToEdge,
                AddressModeW = SamplerAddressMode.ClampToEdge,
            };
            _vk.CreateSampler(gd.Device, in samplerInfo, null, out var sampler).ThrowOnError("vkCreateSampler");
            Sampler = sampler;
            gd.SetName(sampler, "Atmosphere LUT sampler");

            var transmittance = AddLookup("Atmosphere transmittance", 256, 64);
            var multiple = AddLookup("Atmosphere multiple scattering", 32, 32);
            var sky = AddLookup("Atmosphere sky view", 192, 108);
            var aerial = AddLookup("Aerial perspective radiance", 32, 24, 32);
            var attenuation = AddLookup("Aerial perspective transmittance", 32, 24, 32);
            _transmittance = CreatePass("atmosphere_transmittance.comp", transmittance);
            _multiple = CreatePass("atmosphere_multiple.comp", multiple, transmittance);
            _sky = CreatePass("atmosphere_sky_view.comp", sky, transmittance, multiple);
            _aerial = CreatePass("atmosphere_aerial.comp", aerial, transmittance, multiple, attenuation);
        }
        catch
        {
            Release();
            throw;
        }
    }

    public void Record(CommandBuffer cmd, Parameters parameters)
    {
        if (parameters.View.Y <= 0)
        {
            // These views are statically referenced by graphics shaders even when the sky is disabled.
            MakeReadable(cmd, _sky.Output);
            MakeReadable(cmd, _aerial.Output);
            MakeReadable(cmd, _aerial.SecondOutput!);
            return;
        }

        var rebuildTables = _transmittance.Output.Layout == ImageLayout.Undefined;
        var rebuildSky = _lastSky is not { } sky || !SameSky(in sky, in parameters);
        var rebuildAerial = _lastAerial is not { } aerial || !SameSky(in aerial, in parameters)
            || aerial.View.Y != parameters.View.Y || aerial.InverseViewProjection != parameters.InverseViewProjection;
        if (!rebuildTables && !rebuildSky && !rebuildAerial) return;

        _vk.CmdPushConstants(cmd, _layout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Parameters), &parameters);
        if (rebuildTables)
        {
            Dispatch(cmd, in _transmittance, 8, 8, 1);
            Dispatch(cmd, in _multiple, 8, 8, 1);
        }
        if (rebuildSky)
        {
            Dispatch(cmd, in _sky, 8, 8, 1);
            _lastSky = parameters;
        }
        if (rebuildAerial)
        {
            Dispatch(cmd, in _aerial, 4, 4, 4);
            _lastAerial = parameters;
        }
    }

    private static bool SameSky(in Parameters a, in Parameters b) =>
        a.Sun == b.Sun && a.Moon == b.Moon && a.View.X == b.View.X;

    private void Dispatch(CommandBuffer cmd, in Pass pass, uint x, uint y, uint z)
    {
        MakeWritable(cmd, pass.Output);
        if (pass.SecondOutput is { } second) MakeWritable(cmd, second);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, pass.Pipeline);
        var set = pass.Set;
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _layout, 0, 1, in set, 0, null);
        var size = pass.Output.Size;
        _vk.CmdDispatch(cmd, (size.Width + x - 1) / x, (size.Height + y - 1) / y, (size.Depth + z - 1) / z);
        MakeReadable(cmd, pass.Output);
        if (pass.SecondOutput is { } extra) MakeReadable(cmd, extra);
    }

    private void MakeWritable(CommandBuffer cmd, Lookup lookup)
    {
        var initialized = lookup.Layout != ImageLayout.Undefined;
        ImageCommands.Transition(_vk, cmd, lookup.Image, ColorRange, lookup.Layout, ImageLayout.General,
            initialized ? SampleStages : PipelineStageFlags2.None, initialized ? AccessFlags2.ShaderSampledReadBit : AccessFlags2.None,
            PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderStorageWriteBit);
        lookup.Layout = ImageLayout.General;
    }

    private void MakeReadable(CommandBuffer cmd, Lookup lookup)
    {
        if (lookup.Layout == ImageLayout.ShaderReadOnlyOptimal) return;
        var written = lookup.Layout == ImageLayout.General;
        ImageCommands.Transition(_vk, cmd, lookup.Image, ColorRange, lookup.Layout, ImageLayout.ShaderReadOnlyOptimal,
            written ? PipelineStageFlags2.ComputeShaderBit : PipelineStageFlags2.None,
            written ? AccessFlags2.ShaderStorageWriteBit : AccessFlags2.None, SampleStages, AccessFlags2.ShaderSampledReadBit);
        lookup.Layout = ImageLayout.ShaderReadOnlyOptimal;
    }

    private Lookup AddLookup(string name, uint width, uint height, uint depth = 1)
    {
        var image = new Lookup(_gd, name, width, height, depth);
        _images.Add(image);
        return image;
    }

    private DescriptorSetLayout CreateSetLayout()
    {
        var bindings = stackalloc DescriptorSetLayoutBinding[4];
        for (uint i = 0; i < 4; i++)
            bindings[i] = new DescriptorSetLayoutBinding(i,
                i < 2 ? DescriptorType.CombinedImageSampler : DescriptorType.StorageImage, 1, ShaderStageFlags.ComputeBit);
        var info = new DescriptorSetLayoutCreateInfo(StructureType.DescriptorSetLayoutCreateInfo,
            bindingCount: 4, pBindings: bindings);
        _vk.CreateDescriptorSetLayout(_gd.Device, in info, null, out var layout).ThrowOnError("vkCreateDescriptorSetLayout");
        _gd.SetName(layout, "Atmosphere compute descriptors");
        return layout;
    }

    private DescriptorPool CreatePool()
    {
        var sizes = stackalloc DescriptorPoolSize[]
        {
            new(DescriptorType.CombinedImageSampler, 8),
            new(DescriptorType.StorageImage, 8),
        };
        var info = new DescriptorPoolCreateInfo(StructureType.DescriptorPoolCreateInfo,
            maxSets: 4, poolSizeCount: 2, pPoolSizes: sizes);
        _vk.CreateDescriptorPool(_gd.Device, in info, null, out var pool).ThrowOnError("vkCreateDescriptorPool");
        _gd.SetName(pool, "Atmosphere compute descriptor pool");
        return pool;
    }

    private PipelineLayout CreatePipelineLayout()
    {
        var setLayout = _setLayout;
        var range = new PushConstantRange(ShaderStageFlags.ComputeBit, 0, (uint)sizeof(Parameters));
        var info = new PipelineLayoutCreateInfo(StructureType.PipelineLayoutCreateInfo,
            setLayoutCount: 1, pSetLayouts: &setLayout, pushConstantRangeCount: 1, pPushConstantRanges: &range);
        _vk.CreatePipelineLayout(_gd.Device, in info, null, out var layout).ThrowOnError("vkCreatePipelineLayout");
        _gd.SetName(layout, "Atmosphere compute pipeline layout");
        return layout;
    }

    private Pass CreatePass(string shader, Lookup output, Lookup? transmittance = null, Lookup? multiple = null, Lookup? secondary = null)
    {
        var setLayout = _setLayout;
        var allocation = new DescriptorSetAllocateInfo(StructureType.DescriptorSetAllocateInfo,
            descriptorPool: _pool, descriptorSetCount: 1, pSetLayouts: &setLayout);
        _vk.AllocateDescriptorSets(_gd.Device, in allocation, out var set).ThrowOnError("vkAllocateDescriptorSets");
        if (transmittance is not null) WriteLookup(set, 0, transmittance.View, sampled: true);
        if (multiple is not null) WriteLookup(set, 1, multiple.View, sampled: true);
        WriteLookup(set, 2, output.View, sampled: false);
        if (secondary is not null) WriteLookup(set, 3, secondary.View, sampled: false);
        _gd.SetName(set, shader);

        var module = ShaderCompiler.CompileEmbedded(_gd, shader, ShaderKind.ComputeShader);
        Pipeline pipeline;
        try
        {
            var main = stackalloc byte[] { (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0 };
            var stage = new PipelineShaderStageCreateInfo(StructureType.PipelineShaderStageCreateInfo,
                stage: ShaderStageFlags.ComputeBit, module: module, pName: main);
            var info = new ComputePipelineCreateInfo(StructureType.ComputePipelineCreateInfo, stage: stage, layout: _layout);
            _vk.CreateComputePipelines(_gd.Device, _gd.PipelineCache, 1, in info, null, out pipeline)
                .ThrowOnError("vkCreateComputePipelines");
        }
        finally
        {
            _vk.DestroyShaderModule(_gd.Device, module, null);
        }
        var pass = new Pass(pipeline, set, output, secondary);
        _passes.Add(pass);
        _gd.SetName(pipeline, shader);
        return pass;
    }

    private void WriteLookup(DescriptorSet set, uint binding, ImageView view, bool sampled)
    {
        var image = new DescriptorImageInfo(sampled ? Sampler : default, view,
            sampled ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.General);
        var write = new WriteDescriptorSet(StructureType.WriteDescriptorSet, dstSet: set, dstBinding: binding,
            descriptorCount: 1, descriptorType: sampled ? DescriptorType.CombinedImageSampler : DescriptorType.StorageImage,
            pImageInfo: &image);
        _vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
    }

    public void Dispose() => _gd.DeferDestroy(Release);

    private void Release()
    {
        foreach (var pass in _passes) _vk.DestroyPipeline(_gd.Device, pass.Pipeline, null);
        _vk.DestroyPipelineLayout(_gd.Device, _layout, null);
        _vk.DestroyDescriptorPool(_gd.Device, _pool, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _setLayout, null);
        _vk.DestroySampler(_gd.Device, Sampler, null);
        foreach (var image in _images) image.Dispose();
    }
}
