using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>A sampled image array with independently replaceable layers.</summary>
internal sealed unsafe class SampledImageArray : IDisposable
{
    private readonly GraphicsDevice _gd;
    private const PipelineStageFlags2 ReadStages =
        PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit;
    private Vk Vk => _gd.Vk;
    private readonly GpuAllocation _allocation;
    public Image Image { get; }
    public ImageView View { get; }
    public uint Mips { get; }
    public uint Layers { get; }

    public SampledImageArray(GraphicsDevice gd, uint size, uint mips, uint layers, Format format, bool cube, string name)
    {
        _gd = gd;
        Mips = mips;
        Layers = layers;
        var info = new ImageCreateInfo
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
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined,
        };
        gd.Vk.CreateImage(gd.Device, in info, null, out var image).ThrowOnError("vkCreateImage");
        Image = image;
        gd.SetName(image, name);
        gd.Vk.GetImageMemoryRequirements(gd.Device, image, out var requirements);
        _allocation = gd.Allocator.Allocate(requirements, MemoryPropertyFlags.DeviceLocalBit, linear: false);
        gd.Vk.BindImageMemory(gd.Device, image, _allocation.Memory, _allocation.Offset).ThrowOnError("vkBindImageMemory");

        var viewInfo = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = image,
            ViewType = cube ? ImageViewType.TypeCubeArray : ImageViewType.Type2DArray,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, mips, 0, layers),
        };
        gd.Vk.CreateImageView(gd.Device, in viewInfo, null, out var view).ThrowOnError("vkCreateImageView");
        View = view;
        gd.SetName(view, name + " view");

        // Every layer must be readable from the start: the descriptor covers the whole array.
        gd.SubmitAndWait(cmd => ImageCommands.Transition(gd.Vk, cmd, image, All,
            ImageLayout.Undefined, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.None, AccessFlags2.None, ReadStages, AccessFlags2.ShaderReadBit));
    }

    public ImageSubresourceRange All => new(ImageAspectFlags.ColorBit, 0, Mips, 0, Layers);

    public void Upload(Texture texture, int layer, uint size, bool reconstructNormal = false)
    {
        using var decoded = texture.CreateBlitSource((int)size, reconstructNormal);
        _gd.SubmitAndWait(cmd => BlitTexture(cmd, decoded ?? texture, layer, size));
    }

    /// <summary>Fills one layer with RGBA8 pixels of the array's own size and builds its mips.</summary>
    public void Upload(ReadOnlySpan<byte> rgba, int layer, uint size)
    {
        using var staging = new GpuBuffer(_gd, (ulong)rgba.Length, BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "Image array staging");
        staging.Write(rgba);
        var source = staging.Handle;
        _gd.SubmitAndWait(cmd =>
        {
            ImageCommands.Transition(Vk, cmd, Image, LayerRange(layer, 1), ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                ReadStages, AccessFlags2.None, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
            var copy = new BufferImageCopy
            {
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, (uint)layer, 1),
                ImageExtent = new Extent3D(size, size, 1),
            };
            Vk.CmdCopyBufferToImage(cmd, source, Image, ImageLayout.TransferDstOptimal, 1, in copy);
            GenerateMips(cmd, (uint)layer, 1, size);
        });
    }

    /// <summary>Scales a texture into one layer from the smallest mip that is still large enough, then builds the layer's mips.</summary>
    private void BlitTexture(CommandBuffer cmd, Texture source, int layer, uint size)
    {
        var level = 0u;
        while (level + 1 < source.MipLevels && Math.Max(source.Width, source.Height) >> (int)(level + 1) >= (int)size) level++;
        var sourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, level, 1, 0, 1);

        ImageCommands.Transition(Vk, cmd, Image, LayerRange(layer, 1), ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
            ReadStages, AccessFlags2.None, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
        ImageCommands.Transition(Vk, cmd, source.Image, sourceRange, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal,
            PipelineStageFlags2.FragmentShaderBit, AccessFlags2.None, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit);

        var blit = new ImageBlit
        {
            SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level, 0, 1),
            DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, (uint)layer, 1),
        };
        blit.SrcOffsets[1] = new Offset3D(Math.Max(1, source.Width >> (int)level), Math.Max(1, source.Height >> (int)level), 1);
        blit.DstOffsets[1] = new Offset3D((int)size, (int)size, 1);
        Vk.CmdBlitImage(cmd, source.Image, ImageLayout.TransferSrcOptimal, Image, ImageLayout.TransferDstOptimal,
            1, in blit, Filter.Linear);

        ImageCommands.Transition(Vk, cmd, source.Image, sourceRange, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit, PipelineStageFlags2.FragmentShaderBit, AccessFlags2.ShaderReadBit);
        GenerateMips(cmd, (uint)layer, 1, size);
    }

    public ImageSubresourceRange LayerRange(int firstLayer, uint layers) =>
        new(ImageAspectFlags.ColorBit, 0, Mips, (uint)firstLayer, layers);

    /// <summary>
    /// Fills mips 1 and up from mip 0 for the given layers by blitting, then leaves them all readable by fragment shaders.
    /// Every mip of those layers must be in transfer-destination layout with mip 0 written.
    /// </summary>
    public void GenerateMips(CommandBuffer cmd, uint firstLayer, uint layers, uint size)
    {
        ImageSubresourceRange Levels(uint first, uint count) => new(ImageAspectFlags.ColorBit, first, count, firstLayer, layers);

        var extent = (int)size;
        for (uint level = 1; level < Mips; level++)
        {
            ImageCommands.Transition(Vk, cmd, Image, Levels(level - 1, 1), ImageLayout.TransferDstOptimal, ImageLayout.TransferSrcOptimal,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit);
            var next = Math.Max(1, extent / 2);
            var blit = new ImageBlit
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level - 1, firstLayer, layers),
                DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level, firstLayer, layers),
            };
            blit.SrcOffsets[1] = new Offset3D(extent, extent, 1);
            blit.DstOffsets[1] = new Offset3D(next, next, 1);
            Vk.CmdBlitImage(cmd, Image, ImageLayout.TransferSrcOptimal, Image, ImageLayout.TransferDstOptimal,
                1, in blit, Filter.Linear);
            extent = next;
        }

        if (Mips > 1)
            ImageCommands.Transition(Vk, cmd, Image, Levels(0, Mips - 1), ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit, ReadStages, AccessFlags2.ShaderReadBit);
        ImageCommands.Transition(Vk, cmd, Image, Levels(Mips - 1, 1), ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit, ReadStages, AccessFlags2.ShaderReadBit);
    }

    public void Dispose()
    {
        var (gd, view, image, allocation) = (_gd, View, Image, _allocation);
        gd.DeferDestroy(() =>
        {
            gd.Vk.DestroyImageView(gd.Device, view, null);
            gd.Vk.DestroyImage(gd.Device, image, null);
            gd.Allocator.Free(allocation);
        });
    }
}
