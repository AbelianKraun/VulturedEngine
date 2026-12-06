using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>Blurs a single-sample color image of the configured extent.</summary>
public sealed class BlurPass : IDisposable
{
    private const int Levels = 4;
    private readonly ImageFilter _filter;
    private readonly Pipeline _gaussian, _down, _up;
    private readonly RenderTarget _scratch, _output;
    private readonly RenderTarget[] _pyramid = new RenderTarget[Levels];
    private bool _disposed;

    public BlurPass(GraphicsDevice device, Extent2D extent, Format format = Format.R16G16B16A16Sfloat,
        int framesInFlight = Renderer.FramesInFlight)
    {
        ArgumentOutOfRangeException.ThrowIfZero(extent.Width);
        ArgumentOutOfRangeException.ThrowIfZero(extent.Height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(framesInFlight);

        _filter = new ImageFilter(device, Levels * 2, framesInFlight);
        _gaussian = _filter.CreatePipeline("image_blur.frag", format, 0, "Gaussian blur");
        _down = _filter.CreatePipeline("image_blur.frag", format, 1, "Dual Kawase downsample");
        _up = _filter.CreatePipeline("image_blur.frag", format, 2, "Dual Kawase upsample");
        _scratch = RenderTarget.SampledColor(device, extent, format, "Gaussian scratch");
        _output = RenderTarget.SampledColor(device, extent, format, "Blur result");
        for (var i = 0; i < Levels; i++)
        {
            var level = new Extent2D(Math.Max(1, extent.Width >> (i + 1)), Math.Max(1, extent.Height >> (i + 1)));
            _pyramid[i] = RenderTarget.SampledColor(device, level, format, $"Dual Kawase level {i}");
        }
    }

    /// <summary>The linear, clamp-to-edge sampler for the result.</summary>
    public Sampler Sampler => _filter.Linear;

    /// <summary>
    /// Records a blur outside a rendering scope. The source must be shader-readable and linearly filterable.
    /// Call once per frame slot after its fence signals, and read the returned view in the fragment stage.
    /// The output belongs to this pass and is overwritten by the next recording.
    /// </summary>
    public ImageView Record(CommandBuffer cmd, int frameSlot, ImageView source, float radius)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        radius = PostProcessMath.Clamp(radius, 0, 96, 0);
        if (radius == 0) return source;
        var draw = 0;
        if (radius <= 8)
        {
            Filter(_gaussian, source, _scratch, new Vector4(1, 0, radius, 0));
            Filter(_gaussian, _scratch.View, _output, new Vector4(0, 1, radius, 0));
        }
        else
        {
            var levels = Math.Clamp((int)MathF.Log2(radius) - 1, 1, Levels);
            var offset = radius / (3 * (1 << levels));
            for (var i = 0; i < levels; i++)
            {
                Filter(_down, source, _pyramid[i], new Vector4(0, 0, offset, 0));
                source = _pyramid[i].View;
            }
            for (var i = levels - 2; i >= 0; i--)
            {
                Filter(_up, source, _pyramid[i], new Vector4(0, 0, offset, 0));
                source = _pyramid[i].View;
            }
            Filter(_up, source, _output, new Vector4(0, 0, offset, 0));
        }
        return _output.View;

        void Filter(Pipeline pipeline, ImageView input, RenderTarget target, Vector4 values) =>
            _filter.Draw(cmd, frameSlot, draw++, pipeline, target, new(values), new ImageFilter.Input(input, Sampler));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _filter.Dispose();
        _scratch.Dispose();
        _output.Dispose();
        foreach (var level in _pyramid) level.Dispose();
    }
}
