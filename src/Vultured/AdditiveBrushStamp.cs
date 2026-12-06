using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>Draws a round additive brush inside an active RenderTexture pass.</summary>
public sealed unsafe class AdditiveBrushStamp : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Push(Vector4 Brush, Vector4 Color, Vector2 Extent);

    private readonly GraphicsDevice _gd;
    private readonly PipelineLayout _layout;
    private readonly Pipeline _pipeline;
    private readonly bool _withDepth;
    private bool _disposed;

    /// <param name="withDepth">Match the depth attachment setting of the render textures used with this pipeline.</param>
    public AdditiveBrushStamp(GraphicsDevice gd, bool withDepth = false)
    {
        _gd = gd;
        _withDepth = withDepth;
        var range = new PushConstantRange(ShaderStageFlags.FragmentBit, 0, (uint)sizeof(Push));
        var info = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &range,
        };
        gd.Vk.CreatePipelineLayout(gd.Device, in info, null, out _layout).ThrowOnError("vkCreatePipelineLayout");
        gd.SetName(_layout, "Additive brush stamp layout");
        try
        {
            _pipeline = PipelineFactory.Create(gd, _layout, new PipelineOptions(
                "fullscreen.vert", "brush_stamp.frag", VertexInput.None, RenderTexture.AttachmentFormat,
                DepthCompare: withDepth ? CompareOp.Always : null, Blend: BlendMode.Additive), "Additive brush stamp");
        }
        catch
        {
            gd.Vk.DestroyPipelineLayout(gd.Device, _layout, null);
            throw;
        }
    }

    public void Draw(CommandBuffer cmd, RenderTexture target, Vector2 uv, PaintBrush brush)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(brush);
        if (!target.IsRenderingOn(_gd, cmd) || _withDepth != target.DepthFormat.HasValue)
            throw new InvalidOperationException("Begin a compatible render texture pass before drawing a stamp.");
        if (brush.BlendMode != PaintBlendMode.Additive)
            throw new ArgumentException("The GPU stamp requires an additive brush.", nameof(brush));

        var center = TexturePaint.UvToPixel(uv, target.Width, target.Height) + new Vector2(0.5f);
        var strength = brush.Opacity * brush.Color.W;
        var color = new Vector4(new Vector3(brush.Color.X, brush.Color.Y, brush.Color.Z) * strength, strength);
        var push = new Push(new Vector4(center, brush.Radius, brush.Hardness), color, new Vector2(target.Width, target.Height));
        var vk = _gd.Vk;
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _pipeline);
        vk.CmdPushConstants(cmd, _layout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(Push), &push);
        vk.CmdDraw(cmd, 3, 1, 0, 0);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var (gd, pipeline, layout) = (_gd, _pipeline, _layout);
        gd.DeferDestroy(() =>
        {
            gd.Vk.DestroyPipeline(gd.Device, pipeline, null);
            gd.Vk.DestroyPipelineLayout(gd.Device, layout, null);
        });
    }
}
