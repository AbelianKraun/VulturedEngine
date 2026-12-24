using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    /// <summary>The water around the camera of the view whose uniforms were built last.</summary>
    private UnderwaterView _underwater;

    private GpuUnderwater PrepareUnderwater(Camera camera, Extent2D extent)
    {
        _underwater = default;
        if (_water is not { Active: true } water) return default;
        _underwater = UnderwaterView.Of(water.Bodies, camera, (float)extent.Width / extent.Height);
        return _underwater.Pack(water.Bodies, camera.Position);
    }

    /// <summary>Fogs, dims and tints the finished picture of a camera in the water. The scene pass stored its depth for this.</summary>
    private void RecordUnderwater(CommandBuffer cmd, DescriptorSet frameSet, RenderTarget hdr, RenderTarget depth, RenderTarget? resolvedDepth,
        Camera camera)
    {
        if (_underwater.Body is null || _water is not { Active: true } water) return;
        var scope = _profiler.Begin(cmd, "Underwater view");
        if (resolvedDepth is null) depth.BeginDepthTests(cmd, resolved: false);
        else resolvedDepth.BeginRead(cmd);
        water.RecordUnderwater(cmd, frameSet, OpaqueInputs, hdr, camera, _underwater);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in frameSet, 0, null);
        _profiler.End(cmd, scope);
    }
}
