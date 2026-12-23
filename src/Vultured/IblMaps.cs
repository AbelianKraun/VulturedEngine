using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// Image-based lighting maps for the split-sum approximation: an environment cube (the procedural sky with
/// clouds, or an equirectangular HDR image), its GGX-prefiltered copy with one roughness per mip, a diffuse
/// irradiance cube and a BRDF lookup table. All are drawn with fullscreen passes inside the frame's command buffer.
/// </summary>
internal sealed unsafe class IblMaps : IDisposable
{
    public const uint EnvironmentSize = 256;
    public const uint PrefilterSize = 128;
    public const uint IrradianceSize = 32;
    public const uint BrdfSize = 128;
    private const uint PrefilterMips = 8; // 128 down to 1; mip i holds roughness i / 7.

    private const float SunRefreshCosine = 0.9998477f; // One degree.
    private const int FinalStage = 3;

    private const Format CubeFormat = RenderTarget.HdrFormat;
    private const Format BrdfFormat = Format.R16G16B16A16Sfloat;

    /// <summary>One image with a view over everything and a 2D view per (mip, layer) to draw into.</summary>
    internal sealed class Map : IDisposable
    {
        private readonly GraphicsDevice _gd;
        private readonly GpuAllocation _allocation;
        public Image Image { get; }
        public ImageView View { get; }
        public ImageView[] FaceViews { get; }
        public uint Size { get; }
        public uint Mips { get; }
        public uint Layers { get; }

        public Map(GraphicsDevice gd, uint size, uint mips, uint layers, Format format, bool cube, bool array = false)
        {
            _gd = gd;
            Size = size;
            Mips = mips;
            Layers = layers;
            var imageInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                Flags = cube ? ImageCreateFlags.CreateCubeCompatibleBit : 0,
                ImageType = ImageType.Type2D,
                Format = format,
                Extent = new Extent3D(size, size, 1),
                MipLevels = mips,
                ArrayLayers = layers,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit
                    | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit,
                SharingMode = SharingMode.Exclusive,
                InitialLayout = ImageLayout.Undefined,
            };
            gd.Vk.CreateImage(gd.Device, in imageInfo, null, out var image).ThrowOnError("vkCreateImage");
            Image = image;
            gd.Vk.GetImageMemoryRequirements(gd.Device, image, out var requirements);
            _allocation = gd.Allocator.Allocate(requirements, MemoryPropertyFlags.DeviceLocalBit, linear: false);
            gd.Vk.BindImageMemory(gd.Device, image, _allocation.Memory, _allocation.Offset).ThrowOnError("vkBindImageMemory");

            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = array ? ImageViewType.TypeCubeArray : cube ? ImageViewType.TypeCube : ImageViewType.Type2D,
                Format = format,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, mips, 0, layers),
            };
            gd.Vk.CreateImageView(gd.Device, in viewInfo, null, out var view).ThrowOnError("vkCreateImageView");
            View = view;

            FaceViews = new ImageView[mips * layers];
            for (uint mip = 0; mip < mips; mip++)
            for (uint layer = 0; layer < layers; layer++)
            {
                var faceInfo = viewInfo;
                faceInfo.ViewType = ImageViewType.Type2D;
                faceInfo.SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, mip, 1, layer, 1);
                gd.Vk.CreateImageView(gd.Device, in faceInfo, null, out FaceViews[mip * layers + layer])
                    .ThrowOnError("vkCreateImageView");
            }
        }

        public ImageSubresourceRange All => new(ImageAspectFlags.ColorBit, 0, Mips, 0, Layers);

        public void Dispose()
        {
            foreach (var view in FaceViews) _gd.Vk.DestroyImageView(_gd.Device, view, null);
            _gd.Vk.DestroyImageView(_gd.Device, View, null);
            _gd.Vk.DestroyImage(_gd.Device, Image, null);
            _gd.Allocator.Free(_allocation);
        }
    }

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly PipelineLayout _layout;
    private readonly Action<CommandBuffer, int, float> _pushParameters;
    private sealed class Bank(GraphicsDevice gd) : IDisposable
    {
        public readonly Map Environment = new(gd, EnvironmentSize, MipCount(EnvironmentSize), 6, CubeFormat, cube: true);
        public readonly Map Prefiltered = new(gd, PrefilterSize, PrefilterMips, 6, CubeFormat, cube: true);
        public readonly Map Irradiance = new(gd, IrradianceSize, 1, 6, CubeFormat, cube: true);
        public DescriptorSet ConvolutionInput;

        public void Dispose()
        {
            Environment.Dispose();
            Prefiltered.Dispose();
            Irradiance.Dispose();
        }
    }

    internal readonly record struct AtmosphereSample(Vector3 Sun, Vector4 Moon, float Altitude)
    {
        public bool Changed(in AtmosphereSample previous) =>
            Vector3.Dot(Sun, previous.Sun) < SunRefreshCosine
            || (Math.Max(Moon.W, previous.Moon.W) > 0.004f
                && Vector3.Dot(Moon.AsVector3(), previous.Moon.AsVector3()) < SunRefreshCosine)
            || Math.Abs(Moon.W - previous.Moon.W) > 0.004f
            || Math.Abs(Altitude - previous.Altitude) > 0.1f;
    }

    private sealed record Build(Bank Target, FrameLighting Lighting, AtmosphereSample? Atmosphere,
        DescriptorSet? Hdr, double StartedAt, bool Atomic);

    private readonly Bank _first;
    private readonly Bank _second;
    private Bank _active;
    private readonly Map _brdf;
    private readonly Pipeline _skyPass;
    private readonly Pipeline _equirectPass;
    private readonly Pipeline _prefilterPass;
    private readonly Pipeline _irradiancePass;
    private readonly Pipeline _brdfPass;
    private Pipeline _sheenBrdfPass;
    private bool _brdfDone, _sheenBrdfDone;
    private FrameLighting? _builtFor;
    private AtmosphereSample? _builtAtmosphere;
    private double _builtAt;
    private Build? _build;
    private int _stage;

    public Sampler Sampler { get; }
    private Bank Sampled => _build is { } build && (build.Atomic || _stage == FinalStage) ? build.Target : _active;
    public ImageView PrefilteredView => Sampled.Prefiltered.View;
    public ImageView IrradianceView => Sampled.Irradiance.View;
    public ImageView BrdfView => _brdf.View;

    public IblMaps(GraphicsDevice gd, PipelineLayout layout, Action<CommandBuffer, int, float> pushParameters,
        Func<Sampler, ImageView, DescriptorSet> createConvolutionInput)
    {
        _gd = gd;
        _vk = gd.Vk;
        _layout = layout;
        _pushParameters = pushParameters;
        _first = new Bank(gd);
        _second = new Bank(gd);
        _active = _first;
        _brdf = new Map(gd, BrdfSize, 1, 1, BrdfFormat, cube: false);

        _skyPass = Pass("env_sky.frag", CubeFormat);
        _equirectPass = Pass("env_equirect.frag", CubeFormat);
        _prefilterPass = Pass("ibl_prefilter.frag", CubeFormat);
        _irradiancePass = Pass("ibl_irradiance.frag", CubeFormat);
        _brdfPass = Pass("ibl_brdf.frag", BrdfFormat);

        var samplerInfo = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Linear,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MaxLod = Vk.LodClampNone,
        };
        _vk.CreateSampler(gd.Device, in samplerInfo, null, out var sampler).ThrowOnError("vkCreateSampler");
        Sampler = sampler;
        _first.ConvolutionInput = createConvolutionInput(sampler, _first.Environment.View);
        _second.ConvolutionInput = createConvolutionInput(sampler, _second.Environment.View);

        Pipeline Pass(string fragment, Format format) => PipelineFactory.Create(gd, layout,
            new PipelineOptions("fullscreen.vert", fragment, VertexInput.None, format));
    }

    private static uint MipCount(uint size) => (uint)System.Numerics.BitOperations.Log2(size) + 1;

    /// <summary>Discards an in-progress bake when the source changes.</summary>
    public void Invalidate()
    {
        _builtFor = null;
        _build = null;
    }

    public void Prepare(in FrameLighting lighting, AtmosphereSample? atmosphere, DescriptorSet? hdrSet, double now)
    {
        var sourceChanged = _builtFor is null || atmosphere.HasValue != _builtAtmosphere.HasValue;
        if (_build is not null && !sourceChanged) return;
        if (!sourceChanged)
        {
            if (hdrSet is not null) return;
            var age = now - _builtAt;
            var moved = atmosphere is { } current && _builtAtmosphere is { } previous && current.Changed(in previous);
            var changed = moved || !_builtFor!.Value.Equals(lighting);
            if (!IblSchedule.Due(changed, age, lighting.CloudCoverage)) return;
        }

        // The first result and source switches must be available to the same frame.
        // Subsequent physical-sky bakes snapshot all six faces, then convolve over three frames.
        var atomic = sourceChanged || atmosphere is null;
        var target = atomic ? _active : ReferenceEquals(_active, _first) ? _second : _first;
        _build = new Build(target, lighting, atmosphere, hdrSet, now, atomic);
        _stage = 0;
    }

    public void RecordBrdf(CommandBuffer cmd, bool sheen)
    {
        if (_brdfDone && (!sheen || _sheenBrdfDone)) return;
        if (sheen && _sheenBrdfPass.Handle == 0)
            _sheenBrdfPass = PipelineFactory.Create(_gd, _layout,
                new PipelineOptions("fullscreen.vert", "ibl_brdf.frag", VertexInput.None, BrdfFormat, FragmentVariant: 1),
                "BRDF integration with Charlie sheen");
        BeginDraw(cmd, _brdf);
        DrawFace(cmd, _brdf.FaceViews[0], BrdfSize, sheen ? _sheenBrdfPass : _brdfPass, 0, 0);
        EndDraw(cmd, _brdf);
        _brdfDone = true;
        _sheenBrdfDone = sheen;
    }

    /// <summary>Records the next bake step. Set 0 must already be bound.</summary>
    public void Record(CommandBuffer cmd)
    {
        if (_build is not { } build) return;
        var target = build.Target;
        if (_stage == 0) RecordEnvironment(cmd, target.Environment, build.Hdr);
        if (build.Atomic || _stage > 0)
        {
            var input = target.ConvolutionInput;
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _layout, 1, 1, in input, 0, null);
            if (build.Atomic) RecordPrefilter(cmd, target.Prefiltered, 0, PrefilterMips);
            else if (_stage == 1) RecordPrefilter(cmd, target.Prefiltered, 0, 2);
            else if (_stage == 2) RecordPrefilter(cmd, target.Prefiltered, 2, 3);
            else RecordPrefilter(cmd, target.Prefiltered, 5, PrefilterMips - 5);
        }

        if (!build.Atomic && _stage++ < FinalStage) return;
        BeginDraw(cmd, target.Irradiance);
        for (var face = 0; face < 6; face++)
            DrawFace(cmd, target.Irradiance.FaceViews[face], IrradianceSize, _irradiancePass, face, 0);
        EndDraw(cmd, target.Irradiance);

        _active = target;
        _builtFor = build.Lighting;
        _builtAtmosphere = build.Atmosphere;
        _builtAt = build.StartedAt;
        _build = null;
    }

    private void RecordEnvironment(CommandBuffer cmd, Map environment, DescriptorSet? equirectSet)
    {
        var level0 = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 6);
        ImageCommands.Transition(_vk, cmd, environment.Image, level0, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal,
            PipelineStageFlags2.FragmentShaderBit, AccessFlags2.None,
            PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit);
        if (equirectSet is { } set)
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _layout, 1, 1, in set, 0, null);
        for (var face = 0; face < 6; face++)
            DrawFace(cmd, environment.FaceViews[face], EnvironmentSize, equirectSet is null ? _skyPass : _equirectPass, face, 0);
        ImageMips.Generate(_vk, cmd, environment.Image, EnvironmentSize, EnvironmentSize, environment.Mips, 6,
            ImageLayout.ColorAttachmentOptimal, PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit);
    }

    private void RecordPrefilter(CommandBuffer cmd, Map map, uint firstMip, uint mipCount)
    {
        var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, firstMip, mipCount, 0, 6);
        BeginDraw(cmd, map, range);
        for (var mip = firstMip; mip < firstMip + mipCount; mip++)
            for (var face = 0; face < 6; face++)
                DrawFace(cmd, map.FaceViews[mip * 6 + face], PrefilterSize >> (int)mip, _prefilterPass,
                    face, mip / (float)(PrefilterMips - 1));
        EndDraw(cmd, map, range);
    }

    /// <summary>
    /// Convolves an environment cube, bound through <paramref name="input"/>, into one cube of an array, from
    /// <paramref name="firstMip"/> for roughness 0 to the last mip for 1. Set 0 must already be bound.
    /// </summary>
    public void Prefilter(CommandBuffer cmd, DescriptorSet input, Map target, uint cube, uint firstMip)
    {
        const PipelineStageFlags2 readers = PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit;
        var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, firstMip, target.Mips - firstMip, cube * 6, 6);
        ImageCommands.Transition(_vk, cmd, target.Image, range, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal,
            readers, AccessFlags2.None, PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _layout, 1, 1, in input, 0, null);
        for (var mip = firstMip; mip < target.Mips; mip++)
            for (var face = 0; face < 6; face++)
                DrawFace(cmd, target.FaceViews[mip * target.Layers + cube * 6 + face], target.Size >> (int)mip, _prefilterPass,
                    face, (mip - firstMip) / (float)(target.Mips - 1 - firstMip));
        ImageCommands.Transition(_vk, cmd, target.Image, range, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit, readers, AccessFlags2.ShaderReadBit);
    }

    private void BeginDraw(CommandBuffer cmd, Map map, ImageSubresourceRange? range = null) =>
        ImageCommands.Transition(_vk, cmd, map.Image, range ?? map.All, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal,
            SampleStages(map) | PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit,
            PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit);

    private void EndDraw(CommandBuffer cmd, Map map, ImageSubresourceRange? range = null) =>
        ImageCommands.Transition(_vk, cmd, map.Image, range ?? map.All, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit,
            SampleStages(map), AccessFlags2.ShaderReadBit);

    private PipelineStageFlags2 SampleStages(Map map) =>
        PipelineStageFlags2.FragmentShaderBit | (map == _first.Irradiance || map == _second.Irradiance ? PipelineStageFlags2.ComputeShaderBit : 0);

    private void DrawFace(CommandBuffer cmd, ImageView view, uint size, Pipeline pipeline, int face, float roughness)
    {
        var color = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = view,
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.DontCare,
            StoreOp = AttachmentStoreOp.Store,
        };
        var extent = new Extent2D(size, size);
        var renderingInfo = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D(new Offset2D(0, 0), extent),
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &color,
        };
        _vk.CmdBeginRendering(cmd, in renderingInfo);
        var viewport = new Viewport(0, 0, size, size, 0, 1);
        var scissor = new Rect2D(new Offset2D(0, 0), extent);
        _vk.CmdSetViewport(cmd, 0, 1, in viewport);
        _vk.CmdSetScissor(cmd, 0, 1, in scissor);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline);
        _pushParameters(cmd, face, roughness);
        _vk.CmdDraw(cmd, 3, 1, 0, 0);
        _vk.CmdEndRendering(cmd);
    }

    public void Dispose()
    {
        _vk.DestroySampler(_gd.Device, Sampler, null);
        foreach (var pipeline in new[] { _skyPass, _equirectPass, _prefilterPass, _irradiancePass, _brdfPass })
            _vk.DestroyPipeline(_gd.Device, pipeline, null);
        _first.Dispose();
        _second.Dispose();
        _vk.DestroyPipeline(_gd.Device, _sheenBrdfPass, null);
        _brdf.Dispose();
    }
}
