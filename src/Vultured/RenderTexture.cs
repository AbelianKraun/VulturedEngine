using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>A single-sample, linear RGBA8 color attachment that can also be sampled as a texture.</summary>
public sealed unsafe class RenderTexture : Texture
{
    public const Format AttachmentFormat = Format.R8G8B8A8Unorm;
    private const PipelineStageFlags2 ColorStage = PipelineStageFlags2.ColorAttachmentOutputBit;
    private const AccessFlags2 ColorAccess = AccessFlags2.ColorAttachmentReadBit | AccessFlags2.ColorAttachmentWriteBit;

    private readonly RenderTarget? _depth;
    private CommandBuffer _active;
    private bool _initialized;

    public Extent2D Extent => new((uint)Width, (uint)Height);
    public Format? DepthFormat => _depth is null ? null : RenderTarget.DepthFormat;

    public RenderTexture(GraphicsDevice gd, int width, int height, bool withDepth = false, string? name = null)
        : base(gd, width, height, AttachmentFormat, ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit,
            mipmapped: false, SamplerAddressMode.ClampToEdge, name ?? $"Render texture {width}x{height}")
    {
        try
        {
            if (withDepth)
                _depth = RenderTarget.Depth(gd, Extent, SampleCountFlags.Count1Bit, $"{name ?? "Render texture"} depth");
            gd.QueueTextureUpdate(Initialize);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void Initialize(CommandBuffer cmd, int frameIndex)
    {
        if (IsDisposed || _initialized) return;
        BeginRendering(cmd);
        EndRendering(cmd);
    }

    /// <summary>
    /// Begins dynamic rendering on the graphics queue and sets a viewport and scissor covering the texture.
    /// The color is preserved unless a clear is requested. Its initial value is transparent black.
    /// Depth, when present, is cleared on every pass.
    /// </summary>
    public void BeginRendering(CommandBuffer cmd, Vector4? clearColor = null, float clearDepth = 1)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (_active.Handle != 0) throw new InvalidOperationException("The render texture already has an active pass.");
        if (_depth is not null && (!float.IsFinite(clearDepth) || clearDepth < 0 || clearDepth > 1))
            throw new ArgumentOutOfRangeException(nameof(clearDepth));
        var vk = _gd.Vk;
        ImageCommands.Transition(vk, cmd, Image, new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
            _initialized ? ImageLayout.ShaderReadOnlyOptimal : ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal,
            _initialized ? PipelineStageFlags2.AllGraphicsBit | PipelineStageFlags2.ComputeShaderBit : PipelineStageFlags2.None,
            _initialized ? AccessFlags2.ShaderSampledReadBit | ColorAccess : AccessFlags2.None,
            ColorStage, ColorAccess);

        var clear = clearColor ?? Vector4.Zero;
        var color = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = View,
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = clearColor.HasValue || !_initialized ? AttachmentLoadOp.Clear : AttachmentLoadOp.Load,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue { Color = new ClearColorValue(clear.X, clear.Y, clear.Z, clear.W) },
        };
        var depth = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageLayout = ImageLayout.DepthAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.DontCare,
            ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(clearDepth, 0) },
        };
        if (_depth is not null)
        {
            _depth.BeginWrite(cmd);
            depth.ImageView = _depth.View;
        }

        var area = new Rect2D(default, Extent);
        var rendering = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = area,
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &color,
            PDepthAttachment = _depth is null ? null : &depth,
        };
        vk.CmdBeginRendering(cmd, in rendering);
        var viewport = new Viewport(0, 0, Width, Height, 0, 1);
        vk.CmdSetViewport(cmd, 0, 1, in viewport);
        vk.CmdSetScissor(cmd, 0, 1, in area);
        _active = cmd;
    }

    /// <summary>Ends rendering and makes color writes available to graphics and compute shaders.</summary>
    public void EndRendering(CommandBuffer cmd)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (!IsRenderingOn(_gd, cmd)) throw new InvalidOperationException("No active pass on this command buffer.");
        _gd.Vk.CmdEndRendering(cmd);
        ImageCommands.Transition(_gd.Vk, cmd, Image, new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
            ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal,
            ColorStage, ColorAccess, PipelineStageFlags2.AllGraphicsBit | PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderSampledReadBit);
        _initialized = true;
        _active = default;
    }

    internal bool IsRenderingOn(GraphicsDevice gd, CommandBuffer cmd) =>
        gd == _gd && _active.Handle != 0 && _active.Handle == cmd.Handle;

    public override void Dispose()
    {
        if (IsDisposed) return;
        if (_active.Handle != 0) throw new InvalidOperationException("End the render pass before disposing its texture.");
        _depth?.Dispose();
        base.Dispose();
    }
}
