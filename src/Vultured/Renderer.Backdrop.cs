using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private RenderTarget? _backdropSource;
    private BlurPass? _backdropBlur;

    private ImageFilter.Input RecordBackdrop(CommandBuffer cmd, Image scene, Extent2D extent)
    {
        var radius = PostProcessMath.Clamp(PostProcessing.BackgroundBlurRadius, 0, 96, 0);
        if (Canvas?.WantsBackdrop != true || radius == 0) return default;
        var scope = _profiler.Begin(cmd, "GUI backdrop blur");
        if (_backdropSource is { } source && !source.Extent.Equals(extent)) ReleaseBackdrop();
        _backdropSource ??= RenderTarget.OpaqueSnapshot(_gd, extent, _swapchain.Format,
            resolve: false, "GUI backdrop snapshot");
        _backdropBlur ??= new BlurPass(_gd, extent, _swapchain.Format);
        _backdropSource.CaptureColor(cmd, scene);
        var view = _backdropBlur.Record(cmd, _frameIndex, _backdropSource.View, radius);
        _profiler.End(cmd, scope);
        return new ImageFilter.Input(view, _backdropBlur.Sampler);
    }

    private void ReleaseBackdrop()
    {
        _backdropSource?.Dispose();
        _backdropSource = null;
        if (_backdropBlur is { } blur) _gd.DeferDestroy(blur.Dispose);
        _backdropBlur = null;
    }
}
