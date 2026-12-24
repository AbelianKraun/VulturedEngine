using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>What a <see cref="WorldCanvas"/> is drawn into and its material samples.</summary>
internal sealed unsafe class CanvasTexture : Texture
{
    private const PipelineStageFlags2 ColorStage = PipelineStageFlags2.ColorAttachmentOutputBit;
    private readonly ImageView _target;
    private bool _drawn;

    public CanvasTexture(GraphicsDevice gd, int width, int height, bool mipmaps = true)
        : base(gd, width, height, RgbaFormat(srgb: true), UploadUsage | ImageUsageFlags.ColorAttachmentBit,
            mipmaps ? new TextureSampling(Wrap: TextureWrap.Clamp) : ClampedLevel, $"World canvas {width}x{height}")
    {
        var info = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = Image,
            ViewType = ImageViewType.Type2D,
            Format = PixelFormat,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
        };
        gd.Vk.CreateImageView(gd.Device, in info, null, out _target).ThrowOnError("vkCreateImageView");
        gd.SetName(_target, "World canvas target");
    }

    /// <summary>Holds the blended picture of a canvas with a transparent background, before its colours are divided by the alpha.</summary>
    public CanvasTexture? Scratch { get; private set; }

    public CanvasTexture WithScratch() => Scratch ??= new(_gd, Width, Height, mipmaps: false);

    /// <summary>Starts a new picture, filled with a linear colour.</summary>
    public void Begin(CommandBuffer cmd, Vector4 clear)
    {
        var vk = _gd.Vk;
        var sampling = PipelineStageFlags2.AllGraphicsBit | PipelineStageFlags2.ComputeShaderBit;
        ImageCommands.Transition(vk, cmd, Image, new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
            ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal,
            _drawn ? sampling : PipelineStageFlags2.None, _drawn ? AccessFlags2.ShaderSampledReadBit : AccessFlags2.None,
            ColorStage, AccessFlags2.ColorAttachmentWriteBit | AccessFlags2.ColorAttachmentReadBit);
        var color = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = _target,
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { Color = new ClearColorValue(clear.X, clear.Y, clear.Z, clear.W) },
        };
        var area = new Rect2D(default, new Extent2D((uint)Width, (uint)Height));
        var rendering = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = area,
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &color,
        };
        vk.CmdBeginRendering(cmd, in rendering);
        var viewport = new Viewport(0, 0, Width, Height, 0, 1);
        vk.CmdSetViewport(cmd, 0, 1, in viewport);
        vk.CmdSetScissor(cmd, 0, 1, in area);
    }

    /// <summary>Ends the picture, fills the smaller levels and lets shaders read them all.</summary>
    public void End(CommandBuffer cmd)
    {
        var vk = _gd.Vk;
        var sampling = PipelineStageFlags2.AllGraphicsBit | PipelineStageFlags2.ComputeShaderBit;
        vk.CmdEndRendering(cmd);
        ImageCommands.Transition(vk, cmd, Image, new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
            ImageLayout.ColorAttachmentOptimal, ImageLayout.TransferDstOptimal,
            ColorStage, AccessFlags2.ColorAttachmentWriteBit, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit | AccessFlags2.TransferReadBit);
        if (MipLevels > 1)
            ImageCommands.Transition(vk, cmd, Image, new ImageSubresourceRange(ImageAspectFlags.ColorBit, 1, MipLevels - 1, 0, 1),
                ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                _drawn ? sampling : PipelineStageFlags2.None, _drawn ? AccessFlags2.ShaderSampledReadBit : AccessFlags2.None,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
        GenerateMips(cmd);
        _drawn = true;
    }

    public override void Dispose()
    {
        if (IsDisposed) return;
        Scratch?.Dispose();
        var (gd, target) = (_gd, _target);
        gd.DeferDestroy(() => gd.Vk.DestroyImageView(gd.Device, target, null));
        base.Dispose();
    }
}
