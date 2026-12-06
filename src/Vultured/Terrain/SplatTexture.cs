using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// RGBA8 texture, no mip chain, whose texels can be rewritten after creation. Updates copy only the
/// changed rectangle through a staging buffer.
/// </summary>
internal sealed unsafe class SplatTexture : IDisposable
{
    private readonly GraphicsDevice _gd;
    private readonly Image _image;
    private readonly GpuAllocation _allocation;
    private readonly GpuBuffer?[] _staging = new GpuBuffer?[Renderer.FramesInFlight];
    private TexelRect _dirty;
    private bool _initialized;

    public ImageView View { get; }
    public Sampler Sampler { get; }
    public int Size { get; }

    public SplatTexture(GraphicsDevice gd, int size)
    {
        _gd = gd;
        Size = size;
        var vk = gd.Vk;
        const Format format = Format.R8G8B8A8Unorm; // Weights are data, not colour.

        var imageInfo = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = format,
            Extent = new Extent3D((uint)size, (uint)size, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined,
        };
        vk.CreateImage(gd.Device, in imageInfo, null, out _image).ThrowOnError("vkCreateImage");
        gd.SetName(_image, "Terrain splat map");
        vk.GetImageMemoryRequirements(gd.Device, _image, out var requirements);
        _allocation = gd.Allocator.Allocate(requirements, MemoryPropertyFlags.DeviceLocalBit, linear: false);
        vk.BindImageMemory(gd.Device, _image, _allocation.Memory, _allocation.Offset).ThrowOnError("vkBindImageMemory");

        var viewInfo = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _image,
            ViewType = ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
        };
        vk.CreateImageView(gd.Device, in viewInfo, null, out var view).ThrowOnError("vkCreateImageView");
        View = view;
        gd.SetName(View, "Terrain splat map view");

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
        vk.CreateSampler(gd.Device, in samplerInfo, null, out var sampler).ThrowOnError("vkCreateSampler");
        Sampler = sampler;
        gd.SetName(Sampler, "Terrain splat map sampler");
        _dirty = new TexelRect(0, 0, size, size);
    }

    public void MarkDirty(TexelRect rect) => _dirty = _dirty.Union(rect.Clamp(Size, Size));

    // The renderer has already waited on this frame slot's fence. Other slots can still read the image.
    public void RecordUpload(CommandBuffer cmd, int frameIndex, ReadOnlySpan<byte> fullImage)
    {
        var rect = _dirty;
        if (rect.IsEmpty) return;

        var rowBytes = rect.Width * SplatMap.LayerCount;
        var bytes = rowBytes * rect.Height;
        var staging = _staging[frameIndex];
        if (staging is null || staging.Size < (ulong)bytes)
        {
            var capacity = Math.Min((ulong)fullImage.Length, Math.Max((ulong)bytes, (staging?.Size ?? 0) * 2));
            var replacement = new GpuBuffer(_gd, capacity, BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                $"Terrain splat staging [{frameIndex}]");
            staging?.Dispose();
            _staging[frameIndex] = staging = replacement;
        }
        var packed = new Span<byte>(staging.Map(), bytes);
        for (var y = 0; y < rect.Height; y++)
            fullImage.Slice(((rect.Y + y) * Size + rect.X) * SplatMap.LayerCount, rowBytes)
                .CopyTo(packed.Slice(y * rowBytes, rowBytes));

        var vk = _gd.Vk;
        var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
        ImageCommands.Transition(vk, cmd, _image, range,
            _initialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
            _initialized ? SampleStages | PipelineStageFlags2.AllTransferBit : PipelineStageFlags2.None,
            _initialized ? AccessFlags2.ShaderSampledReadBit | AccessFlags2.TransferWriteBit : AccessFlags2.None,
            PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
        var copy = new BufferImageCopy
        {
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageOffset = new Offset3D(rect.X, rect.Y, 0),
            ImageExtent = new Extent3D((uint)rect.Width, (uint)rect.Height, 1),
        };
        vk.CmdCopyBufferToImage(cmd, staging.Handle, _image, ImageLayout.TransferDstOptimal, 1, in copy);
        ImageCommands.Transition(vk, cmd, _image, range,
            ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit,
            SampleStages, AccessFlags2.ShaderSampledReadBit);

        _initialized = true;
        _dirty = default;
    }

    private PipelineStageFlags2 SampleStages => PipelineStageFlags2.FragmentShaderBit |
        (_gd.GraphicsQueueSupportsCompute ? PipelineStageFlags2.ComputeShaderBit : 0);

    public void Dispose()
    {
        foreach (var staging in _staging) staging?.Dispose();
        // Frames still in flight may sample it, as with Texture.
        var (gd, sampler, view, image, allocation) = (_gd, Sampler, View, _image, _allocation);
        gd.DeferDestroy(() =>
        {
            gd.Vk.DestroySampler(gd.Device, sampler, null);
            gd.Vk.DestroyImageView(gd.Device, view, null);
            gd.Vk.DestroyImage(gd.Device, image, null);
            gd.Allocator.Free(allocation);
        });
    }
}
