using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

internal sealed class LensEffects : IDisposable
{
    private const Format VelocityFormat = Format.R16G16Sfloat;
    private readonly GraphicsDevice _gd;
    private readonly ImageFilter _filter;
    private readonly Extent2D _full;
    private readonly Pipeline _tileMax, _neighborMax, _reconstruct, _copy;
    private readonly Pipeline _near, _far, _composite;
    private readonly RenderTarget _result;
    private RenderTarget? _tiles, _neighbors, _nearField, _farField;

    internal LensEffects(GraphicsDevice gd, Extent2D extent)
    {
        _gd = gd;
        _full = extent;
        _filter = new ImageFilter(gd, 8, Renderer.FramesInFlight);
        _tileMax = _filter.CreatePipeline("motion_blur.frag", VelocityFormat, 0, "Motion TileMax");
        _neighborMax = _filter.CreatePipeline("motion_blur.frag", VelocityFormat, 1, "Motion NeighborMax");
        _reconstruct = _filter.CreatePipeline("motion_blur.frag", RenderTarget.HdrFormat, 2, "Motion reconstruction");
        _copy = _filter.CreatePipeline("motion_blur.frag", RenderTarget.HdrFormat, 3, "Lens effects resolve");
        _near = _filter.CreatePipeline("depth_of_field.frag", RenderTarget.HdrFormat, 0, "Near bokeh");
        _far = _filter.CreatePipeline("depth_of_field.frag", RenderTarget.HdrFormat, 1, "Far bokeh");
        _composite = _filter.CreatePipeline("depth_of_field.frag", RenderTarget.HdrFormat, 2, "Bokeh composite");
        _result = Color(extent, RenderTarget.HdrFormat, "Lens effects result");
    }

    internal static bool NeedsMotion(PostProcessSettings settings)
    {
        var exposure = PostProcessMath.ExposureParameters(settings, PostProcessMath.MotionReferenceSeconds);
        return settings.MotionBlur && exposure.X > 0 && exposure.Y > 0;
    }

    internal static bool NeedsDof(PostProcessSettings settings, Camera camera) =>
        settings.DepthOfField && camera.Projection == ProjectionMode.Perspective;

    internal void Record(CommandBuffer cmd, int frame, RenderTarget hdr, RenderTarget depth, RenderTarget surface,
        PostProcessSettings settings, Camera camera, float frameSeconds, GpuProfiler profiler)
    {
        hdr.BeginRead(cmd);
        var draw = 0;
        var projection = camera.ProjectionMatrix((float)_full.Width / _full.Height);
        var depthParameters = PostProcessMath.DepthParameters(in projection);
        if (NeedsMotion(settings))
        {
            var scope = profiler.Begin(cmd, "Motion blur");
            const uint tileSize = PostProcessMath.MotionTileSize;
            var extent = new Extent2D((_full.Width + tileSize - 1) / tileSize, (_full.Height + tileSize - 1) / tileSize);
            _tiles ??= Color(extent, VelocityFormat, "Motion TileMax");
            _neighbors ??= Color(extent, VelocityFormat, "Motion NeighborMax");
            var exposure = PostProcessMath.ExposureParameters(settings, frameSeconds);
            var parameters = new ImageFilter.Parameters(new Vector4(exposure, tileSize, 0), depthParameters);
            Draw(_tileMax, _tiles, parameters, Point(surface));
            Draw(_neighborMax, _neighbors, parameters, Point(_tiles));
            Draw(_reconstruct, _result, parameters, Linear(hdr), Point(surface), Point(depth), Point(_neighbors));
            Draw(_copy, hdr, default, Linear(_result));
            profiler.End(cmd, scope);
        }

        if (NeedsDof(settings, camera))
        {
            var scope = profiler.Begin(cmd, "Depth of field");
            var half = new Extent2D((_full.Width + 1) / 2, (_full.Height + 1) / 2);
            _nearField ??= Color(half, RenderTarget.HdrFormat, "Near bokeh");
            _farField ??= Color(half, RenderTarget.HdrFormat, "Far bokeh");
            var parameters = new ImageFilter.Parameters(new Vector4(settings.Autofocus ? 1 : 0, 0, 0, 0),
                depthParameters, PostProcessMath.Lens(settings, _full.Height));
            Draw(_near, _nearField, parameters, Linear(hdr), Point(depth));
            Draw(_far, _farField, parameters, Linear(hdr), Point(depth));
            Draw(_composite, _result, parameters, Linear(hdr), Point(depth), Linear(_nearField), Linear(_farField));
            Draw(_copy, hdr, default, Linear(_result));
            profiler.End(cmd, scope);
        }

        void Draw(Pipeline pipeline, RenderTarget target, ImageFilter.Parameters parameters, params ReadOnlySpan<ImageFilter.Input> inputs) =>
            _filter.Draw(cmd, frame, draw++, pipeline, target, parameters, inputs);
    }

    private ImageFilter.Input Point(RenderTarget target) => new(target.View, _filter.Nearest);
    private ImageFilter.Input Linear(RenderTarget target) => new(target.View, _filter.Linear);

    private RenderTarget Color(Extent2D extent, Format format, string name) =>
        RenderTarget.SampledColor(_gd, extent, format, name);

    public void Dispose()
    {
        _result.Dispose();
        _tiles?.Dispose();
        _neighbors?.Dispose();
        _nearField?.Dispose();
        _farField?.Dispose();
        _filter.Dispose();
    }
}
