using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

internal sealed unsafe partial class WaterRenderer
{
    private Pipeline _underwaterPipeline, _underwaterOceanPipeline;

    /// <summary>
    /// Draws the water between the camera and the finished scene over <paramref name="hdr"/>.
    /// <paramref name="scene"/> holds a copy of that picture, and the frame's scene depth includes the water surface.
    /// </summary>
    public void RecordUnderwater(CommandBuffer cmd, DescriptorSet frame, OpaqueSceneInputs scene, RenderTarget hdr, Camera camera,
        UnderwaterView view)
    {
        if (view.Body is not { } body || !_surfaces.TryGetValue(body, out var surface)) return;
        var open = surface.Mesh is null;
        var fft = body.HasOceanWaves && body.Current.Preset == WaterPreset.Realistic && surface.Ocean is not null ? _fft : null;
        var layout = fft?.GraphicsLayout ?? _graphicsLayout;
        var pipeline = fft is null
            ? Ensure(ref _underwaterPipeline, layout, "underwater.frag")
            : Ensure(ref _underwaterOceanPipeline, layout, "underwater_ocean.frag");

        hdr.CopyTo(cmd, scene.Color);
        scene.Color.BeginRead(cmd);
        hdr.BeginWrite(cmd, keepContents: true);
        var color = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = hdr.MipView(0),
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.DontCare,
            StoreOp = AttachmentStoreOp.Store,
        };
        var rendering = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D(default, hdr.Extent),
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &color,
        };
        Vk.CmdBeginRendering(cmd, in rendering);
        var viewport = new Viewport(0, 0, hdr.Extent.Width, hdr.Extent.Height, 0, 1);
        Vk.CmdSetViewport(cmd, 0, 1, in viewport);
        Vk.CmdSetScissor(cmd, 0, 1, in rendering.RenderArea);
        Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline);
        var sets = stackalloc DescriptorSet[] { frame, scene.Set, surface.Sets[surface.Current], default };
        if (fft is not null) sets[3] = surface.Ocean!.Sample;
        Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, layout, 0, fft is null ? 3u : 4u, sets, 0, null);
        var constants = WaterSurfaceUniforms.For(body, open, WaterSurfaceUniforms.OceanPlacement(camera.Position, camera.Far).Center, view);
        Vk.CmdPushConstants(cmd, layout, SurfaceStages, 0, (uint)sizeof(WaterSurfaceUniforms), &constants);
        Vk.CmdDraw(cmd, 3, 1, 0, 0);
        Vk.CmdEndRendering(cmd);
    }

    private Pipeline Ensure(ref Pipeline pipeline, PipelineLayout layout, string shader)
    {
        if (pipeline.Handle == 0)
            pipeline = PipelineFactory.Create(_gd, layout,
                new PipelineOptions("fullscreen.vert", shader, VertexInput.None, RenderTarget.HdrFormat), "Underwater view");
        return pipeline;
    }

    private void DestroyUnderwater()
    {
        if (_underwaterPipeline.Handle != 0) Vk.DestroyPipeline(_gd.Device, _underwaterPipeline, null);
        if (_underwaterOceanPipeline.Handle != 0) Vk.DestroyPipeline(_gd.Device, _underwaterOceanPipeline, null);
    }
}
