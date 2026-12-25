using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// An image the renderer draws into. It remembers its current layout so passes can move it
/// between "being drawn to" and "being sampled" without the caller tracking the state.
/// </summary>
internal sealed unsafe class RenderTarget : IDisposable
{
    public const Format DepthFormat = Format.D32Sfloat;

    /// <summary>Floating-point colour, so lighting can exceed 1 before tone mapping.</summary>
    public const Format HdrFormat = Format.R16G16B16A16Sfloat;

    private const PipelineStageFlags2 DepthStages =
        PipelineStageFlags2.EarlyFragmentTestsBit | PipelineStageFlags2.LateFragmentTestsBit;

    private readonly GraphicsDevice _gd;
    private readonly GpuAllocation _allocation;
    private readonly uint _layers;
    private readonly bool _depthResolve;
    private readonly bool _sampledInVertex;
    private readonly bool _sampledInCompute;
    private readonly ImageLayout[] _layouts;

    public Image Image { get; }
    /// <summary>The whole image; an array view when the image has several layers.</summary>
    public ImageView View { get; }

    /// <summary>One 2D view per layer, so each can be rendered to on its own. Empty for a single-layer image.</summary>
    public ImageView[] LayerViews { get; } = [];
    public ImageView[] MipViews { get; } = [];
    public Extent2D Extent { get; }
    public bool IsDepth { get; }

    public static RenderTarget Depth(GraphicsDevice gd, Extent2D extent, SampleCountFlags samples, string name = "Depth") =>
        new(gd, extent, DepthFormat, samples, ImageUsageFlags.DepthStencilAttachmentBit |
            ImageUsageFlags.SampledBit | (samples == SampleCountFlags.Count1Bit ? ImageUsageFlags.TransferSrcBit : 0), name: name);

    public static RenderTarget DepthResolve(GraphicsDevice gd, Extent2D extent) =>
        new(gd, extent, DepthFormat, SampleCountFlags.Count1Bit, ImageUsageFlags.DepthStencilAttachmentBit |
            ImageUsageFlags.SampledBit, name: "Resolved scene depth", depthResolve: true);

    /// <summary>Depth image array that a later pass can sample, one layer per shadow cascade.</summary>
    public static RenderTarget ShadowMap(GraphicsDevice gd, uint size, uint layers, string name = "Shadow map") =>
        new(gd, new Extent2D(size, size), DepthFormat, SampleCountFlags.Count1Bit,
            ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit, layers, name);

    /// <summary>Multisampled colour that can be stored between passes before the final resolve.</summary>
    public static RenderTarget MultisampledColor(GraphicsDevice gd, Extent2D extent, Format format, SampleCountFlags samples, string name = "Multisampled colour") =>
        new(gd, extent, format, samples, ImageUsageFlags.ColorAttachmentBit, name: name);

    /// <summary>Single-sample colour that a later pass can sample.</summary>
    public static RenderTarget SampledColor(GraphicsDevice gd, Extent2D extent, Format format, string name = "Sampled colour", uint mipLevels = 1, bool copySource = false, bool sampledInCompute = false) =>
        new(gd, extent, format, SampleCountFlags.Count1Bit,
            ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit
            | (copySource ? ImageUsageFlags.TransferSrcBit : 0), name: name, mipLevels: mipLevels, sampledInCompute: sampledInCompute);

    /// <summary>A picture on its way to the CPU: copied into, drawn over and copied from.</summary>
    public static RenderTarget CaptureImage(GraphicsDevice gd, Extent2D extent, Format format) =>
        new(gd, extent, format, SampleCountFlags.Count1Bit,
            ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit, name: "Capture");

    public static RenderTarget StorageColor(GraphicsDevice gd, Extent2D extent, Format format, string name,
        bool sampledInVertex = false) =>
        new(gd, extent, format, SampleCountFlags.Count1Bit, ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit,
            name: name, sampledInCompute: true, sampledInVertex: sampledInVertex);

    public static RenderTarget Reflection(GraphicsDevice gd, Extent2D extent, uint mips) =>
        new(gd, extent, HdrFormat, SampleCountFlags.Count1Bit, ImageUsageFlags.ColorAttachmentBit
            | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit,
            name: "Planar reflection HDR", mipLevels: mips);

    public void ReadReflection(CommandBuffer cmd)
    {
        if (_layouts.Length == 1)
        {
            BeginRead(cmd);
            return;
        }
        var (stage, access) = Usage(_layouts[0]);
        ImageMips.Generate(_gd.Vk, cmd, Image, Extent.Width, Extent.Height, (uint)_layouts.Length, 1,
            _layouts[0], stage, access);
        Array.Fill(_layouts, ImageLayout.ShaderReadOnlyOptimal);
    }

    public static RenderTarget OpaqueSnapshot(GraphicsDevice gd, Extent2D extent, Format format, bool resolve, string name) =>
        new(gd, extent, format, SampleCountFlags.Count1Bit, ImageUsageFlags.SampledBit
            | (resolve && format == DepthFormat ? ImageUsageFlags.DepthStencilAttachmentBit
                : resolve ? ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferDstBit : ImageUsageFlags.TransferDstBit), name: name, depthResolve: resolve && format == DepthFormat);

    public static RenderTarget SampledDepth(GraphicsDevice gd, Extent2D extent, string name, bool sampledInVertex = false) =>
        new(gd, extent, DepthFormat, SampleCountFlags.Count1Bit,
            ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit, name: name, sampledInVertex: sampledInVertex);

    public static RenderTarget StorageArray(GraphicsDevice gd, uint size, uint layers, uint mipLevels, string name) =>
        new(gd, new Extent2D(size, size), HdrFormat, SampleCountFlags.Count1Bit,
            ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit,
            layers, name, mipLevels);

    private RenderTarget(GraphicsDevice gd, Extent2D extent, Format format, SampleCountFlags samples, ImageUsageFlags usage, uint layers = 1, string name = "Render target", uint mipLevels = 1, bool depthResolve = false, bool sampledInVertex = false, bool sampledInCompute = false)
    {
        _gd = gd;
        _layers = layers;
        _layouts = new ImageLayout[mipLevels];
        _depthResolve = depthResolve;
        _sampledInVertex = sampledInVertex;
        _sampledInCompute = sampledInCompute;
        Extent = extent;
        IsDepth = format == DepthFormat;
        var imageInfo = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = format,
            Extent = new Extent3D(extent.Width, extent.Height, 1),
            MipLevels = mipLevels,
            ArrayLayers = layers,
            Samples = samples,
            Tiling = ImageTiling.Optimal,
            Usage = usage,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined,
        };
        gd.Vk.CreateImage(gd.Device, in imageInfo, null, out var image).ThrowOnError("vkCreateImage");
        Image = image;
        gd.SetName(image, $"{name} {extent.Width}x{extent.Height}");

        gd.Vk.GetImageMemoryRequirements(gd.Device, image, out var requirements);
        _allocation = gd.Allocator.Allocate(requirements, MemoryPropertyFlags.DeviceLocalBit, linear: false);
        gd.Vk.BindImageMemory(gd.Device, image, _allocation.Memory, _allocation.Offset).ThrowOnError("vkBindImageMemory");

        var viewInfo = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = image,
            ViewType = layers > 1 ? ImageViewType.Type2DArray : ImageViewType.Type2D,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(AspectMask, 0, mipLevels, 0, layers),
        };
        gd.Vk.CreateImageView(gd.Device, in viewInfo, null, out var view).ThrowOnError("vkCreateImageView");
        View = view;
        gd.SetName(view, $"{name} view");
        var known = new ViewInfo(name, image, format, extent.Width, extent.Height, 1, samples, viewInfo.SubresourceRange);
        gd.Objects.Add(view, known);

        if (layers > 1)
        {
            LayerViews = new ImageView[layers];
            for (uint i = 0; i < layers; i++)
            {
                var layerInfo = viewInfo;
                layerInfo.ViewType = ImageViewType.Type2D;
                layerInfo.SubresourceRange = new ImageSubresourceRange(AspectMask, 0, 1, i, 1);
                gd.Vk.CreateImageView(gd.Device, in layerInfo, null, out LayerViews[i]).ThrowOnError("vkCreateImageView");
                gd.SetName(LayerViews[i], $"{name} layer {i} view");
                gd.Objects.Add(LayerViews[i], known with { Name = $"{name} {i}", Range = layerInfo.SubresourceRange });
            }
        }
        if (mipLevels > 1)
        {
            MipViews = new ImageView[mipLevels];
            for (uint mip = 0; mip < mipLevels; mip++)
            {
                viewInfo.SubresourceRange = new ImageSubresourceRange(AspectMask, mip, 1, 0, layers);
                gd.Vk.CreateImageView(gd.Device, in viewInfo, null, out MipViews[mip]).ThrowOnError("vkCreateImageView");
                gd.SetName(MipViews[mip], $"{name} mip {mip}");
                gd.Objects.Add(MipViews[mip], known with { Name = $"{name} mip {mip}", Range = viewInfo.SubresourceRange });
            }
        }
    }

    public Extent2D MipExtent(int mip) => new(
        ScreenSpaceMath.MipSize(Extent.Width, mip), ScreenSpaceMath.MipSize(Extent.Height, mip));

    public ImageView MipView(int mip) => MipViews.Length == 0 ? View : MipViews[mip];

    private ImageAspectFlags AspectMask => IsDepth ? ImageAspectFlags.DepthBit : ImageAspectFlags.ColorBit;

    private ImageSubresourceRange Range(int mip) => new(AspectMask, (uint)mip, 1, 0, _layers);

    /// <summary>Prepares the image to be drawn into.</summary>
    /// <param name="keepContents">False when the pass overwrites every pixel, which lets the GPU skip preserving them.</param>
    public void BeginWrite(CommandBuffer cmd, bool keepContents = false, int mip = 0, bool afterDepthResolve = false)
    {
        var (stage, access) = Usage(_layouts[mip]);
        if (afterDepthResolve)
        {
            stage |= PipelineStageFlags2.ColorAttachmentOutputBit;
            access |= AccessFlags2.ColorAttachmentReadBit;
        }
        var target = IsDepth ? ImageLayout.DepthAttachmentOptimal : ImageLayout.ColorAttachmentOptimal;
        var (targetStage, targetAccess) = Usage(target);
        if (keepContents)
            targetAccess |= IsDepth ? AccessFlags2.DepthStencilAttachmentReadBit : AccessFlags2.ColorAttachmentReadBit;
        ImageCommands.Transition(_gd.Vk, cmd, Image, Range(mip),
            keepContents ? _layouts[mip] : ImageLayout.Undefined, target, stage, access, targetStage, targetAccess);
        _layouts[mip] = target;
    }

    /// <summary>Prepares the image to be sampled by the shader stages that use it.</summary>
    public void BeginRead(CommandBuffer cmd, int mip = 0)
    {
        if (_layouts[mip] == ImageLayout.ShaderReadOnlyOptimal) return;
        var (stage, access) = Usage(_layouts[mip]);
        ImageCommands.Transition(_gd.Vk, cmd, Image, Range(mip), _layouts[mip], ImageLayout.ShaderReadOnlyOptimal,
            stage, access, Usage(ImageLayout.ShaderReadOnlyOptimal).Item1, AccessFlags2.ShaderReadBit);
        _layouts[mip] = ImageLayout.ShaderReadOnlyOptimal;
    }

    /// <summary>For a copy into it. What it held is lost.</summary>
    public void BeginCopyInto(CommandBuffer cmd) => BeginCopy(cmd, ImageLayout.Undefined, ImageLayout.TransferDstOptimal);

    public void BeginCopyFrom(CommandBuffer cmd) => BeginCopy(cmd, _layouts[0], ImageLayout.TransferSrcOptimal);

    private void BeginCopy(CommandBuffer cmd, ImageLayout from, ImageLayout to)
    {
        var (stage, access) = Usage(_layouts[0]);
        var (targetStage, targetAccess) = Usage(to);
        ImageCommands.Transition(_gd.Vk, cmd, Image, Range(0), from, to, stage, access, targetStage, targetAccess);
        _layouts[0] = to;
    }

    public void BeginStorageWrite(CommandBuffer cmd)
    {
        var (stage, access) = Usage(_layouts[0]);
        ImageCommands.Transition(_gd.Vk, cmd, Image, Range(0), _layouts[0], ImageLayout.General,
            stage, access, PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderStorageWriteBit);
        _layouts[0] = ImageLayout.General;
    }

    /// <summary>Preserves opaque depth for tests and, at one sample, fragment shader reads.</summary>
    public void BeginDepthTests(CommandBuffer cmd, bool resolved)
    {
        var (stage, access) = Usage(_layouts[0]);
        if (resolved) stage |= PipelineStageFlags2.ColorAttachmentOutputBit;
        var target = ImageLayout.DepthStencilReadOnlyOptimal;
        var (targetStage, targetAccess) = Usage(target);
        ImageCommands.Transition(_gd.Vk, cmd, Image, Range(0), _layouts[0], target, stage, access, targetStage, targetAccess);
        _layouts[0] = target;
    }

    /// <summary>Samples a copy of the composed window without requiring sampled swapchain images.</summary>
    public void CaptureColor(CommandBuffer cmd, Image source)
    {
        var vk = _gd.Vk;
        var (stage, access) = Usage(ImageLayout.ColorAttachmentOptimal);
        var (lastStage, lastAccess) = Usage(_layouts[0]);
        var range = Range(0);
        ImageCommands.Transition(vk, cmd, source, range, ImageLayout.ColorAttachmentOptimal, ImageLayout.TransferSrcOptimal,
            stage, access, PipelineStageFlags2.TransferBit, AccessFlags2.TransferReadBit);
        ImageCommands.Transition(vk, cmd, Image, range, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
            lastStage, lastAccess, PipelineStageFlags2.TransferBit, AccessFlags2.TransferWriteBit);
        var layer = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1);
        var copy = new ImageCopy(layer, default, layer, default, new Extent3D(Extent.Width, Extent.Height, 1));
        vk.CmdCopyImage(cmd, source, ImageLayout.TransferSrcOptimal, Image, ImageLayout.TransferDstOptimal, 1, in copy);
        ImageCommands.Transition(vk, cmd, source, range, ImageLayout.TransferSrcOptimal, ImageLayout.ColorAttachmentOptimal,
            PipelineStageFlags2.TransferBit, AccessFlags2.TransferReadBit, stage, access);
        _layouts[0] = ImageLayout.TransferDstOptimal;
        BeginRead(cmd);
    }

    /// <summary>Copies single-sample scene contents to an equally sized snapshot of the same format.</summary>
    public void CopyTo(CommandBuffer cmd, RenderTarget snapshot)
    {
        var (stage, access) = Usage(_layouts[0]);
        var (snapshotStage, snapshotAccess) = Usage(snapshot._layouts[0]);
        var vk = _gd.Vk;
        ImageCommands.Transition(vk, cmd, Image, Range(0), _layouts[0], ImageLayout.TransferSrcOptimal,
            stage, access, PipelineStageFlags2.TransferBit, AccessFlags2.TransferReadBit);
        ImageCommands.Transition(vk, cmd, snapshot.Image, snapshot.Range(0), ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
            snapshotStage, snapshotAccess, PipelineStageFlags2.TransferBit, AccessFlags2.TransferWriteBit);
        var layers = new ImageSubresourceLayers(AspectMask, 0, 0, 1);
        var region = new ImageCopy(layers, default, layers, default, new Extent3D(Extent.Width, Extent.Height, 1));
        vk.CmdCopyImage(cmd, Image, ImageLayout.TransferSrcOptimal, snapshot.Image, ImageLayout.TransferDstOptimal, 1, in region);
        _layouts[0] = ImageLayout.TransferSrcOptimal;
        snapshot._layouts[0] = ImageLayout.TransferDstOptimal;
    }

    /// <summary>The pipeline stage and access that last touched an image in the given layout.</summary>
    private (PipelineStageFlags2, AccessFlags2) Usage(ImageLayout layout) => layout switch
    {
        ImageLayout.ColorAttachmentOptimal =>
            (PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentReadBit | AccessFlags2.ColorAttachmentWriteBit),
        // Fixed-function depth resolve uses the color output stage and color attachment accesses.
        ImageLayout.DepthAttachmentOptimal when _depthResolve =>
            (PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit),
        ImageLayout.DepthAttachmentOptimal =>
            (DepthStages, AccessFlags2.DepthStencilAttachmentReadBit | AccessFlags2.DepthStencilAttachmentWriteBit),
        ImageLayout.DepthStencilReadOnlyOptimal => (DepthStages | PipelineStageFlags2.FragmentShaderBit,
            AccessFlags2.DepthStencilAttachmentReadBit | AccessFlags2.ShaderSampledReadBit),
        ImageLayout.ShaderReadOnlyOptimal =>
            (PipelineStageFlags2.FragmentShaderBit | (_sampledInVertex ? PipelineStageFlags2.VertexShaderBit : 0)
                | (IsDepth || _sampledInCompute ? PipelineStageFlags2.ComputeShaderBit : 0), AccessFlags2.ShaderReadBit),
        ImageLayout.General => (PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderStorageWriteBit),
        ImageLayout.TransferSrcOptimal => (PipelineStageFlags2.TransferBit, AccessFlags2.TransferReadBit),
        ImageLayout.TransferDstOptimal => (PipelineStageFlags2.TransferBit, AccessFlags2.TransferWriteBit),
        _ => (PipelineStageFlags2.None, AccessFlags2.None),
    };

    /// <summary>Frees the image once the GPU has finished the frames that may still use it.</summary>
    public void Dispose()
    {
        var (gd, layerViews, mipViews, view, image, allocation) = (_gd, LayerViews, MipViews, View, Image, _allocation);
        gd.DeferDestroy(() =>
        {
            foreach (var known in (ReadOnlySpan<ImageView>)[.. layerViews, .. mipViews, view]) gd.Objects.Remove(known);
            foreach (var layerView in layerViews) gd.Vk.DestroyImageView(gd.Device, layerView, null);
            foreach (var mipView in mipViews) gd.Vk.DestroyImageView(gd.Device, mipView, null);
            gd.Vk.DestroyImageView(gd.Device, view, null);
            gd.Vk.DestroyImage(gd.Device, image, null);
            gd.Allocator.Free(allocation);
        });
    }
}
