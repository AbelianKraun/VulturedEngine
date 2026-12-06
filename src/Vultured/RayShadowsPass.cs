using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

internal sealed unsafe class RayShadowsPass : IDisposable
{
    private readonly GraphicsDevice _gd;
    private readonly RayComputeSet _sets;
    private readonly Pipeline _trace, _filter;
    private readonly RenderTarget _raw;
    private readonly RenderTarget[] _history;
    private readonly Sampler _sampler;
    private Vector2 _previousRadius;
    private Vector4 _previousLights;
    private byte _previousMask;
    private bool _valid;
    private uint _seed;

    private readonly record struct Constants(Vector2 Radius, uint Seed, uint Mask, uint History, uint LightCount);

    public RayShadowsPass(GraphicsDevice gd, DescriptorSetLayout frameLayout, Extent2D extent, Sampler sampler)
    {
        _gd = gd;
        _sampler = sampler;
        _sets = new RayComputeSet(gd, frameLayout, 24, "RT shadow descriptors",
            DescriptorType.AccelerationStructureKhr, DescriptorType.CombinedImageSampler,
            DescriptorType.CombinedImageSampler, DescriptorType.CombinedImageSampler,
            DescriptorType.CombinedImageSampler, DescriptorType.CombinedImageSampler,
            DescriptorType.CombinedImageSampler, DescriptorType.StorageImage, DescriptorType.StorageImage);
        _trace = PipelineFactory.CreateCompute(gd, _sets.Layout, "ray_shadows.comp");
        _filter = PipelineFactory.CreateCompute(gd, _sets.Layout, "ray_shadow_filter.comp");
        _raw = RenderTarget.StorageColor(gd, extent, Format.R8G8B8A8Unorm, "RT shadow samples");
        _history = Enumerable.Range(0, Renderer.FramesInFlight).Select(i =>
            RenderTarget.StorageColor(gd, extent, Format.R8G8B8A8Unorm, $"RT shadow history {i}")).ToArray();
    }

    public ImageView Output(int slot) => _history[slot].View;
    public void Reset() => _valid = false;

    public void Record(CommandBuffer cmd, int slot, DescriptorSet frameSet, AccelerationStructureKHR top,
        ScreenSpacePasses screen, RayTracingSettings settings, Vector4 lights, GpuProfiler profiler)
    {
        var previous = 1 - slot;
        var radius = new Vector2(settings.SunRadius, settings.LocalLightRadius);
        var history = _valid && _previousRadius == radius && _previousLights == lights && _previousMask == settings.Mask;
        var constants = new Constants(radius, _seed++, settings.Mask, history ? 1u : 0u, (uint)lights.W);
        _previousRadius = radius;
        _previousLights = lights;
        _previousMask = settings.Mask;
        _valid = true;

        var depth = screen.Depth(slot);
        var previousDepth = screen.Depth(previous);
        _sets.Acceleration(slot, 0, top);
        _sets.Image(slot, 1, depth.View, _sampler);
        _sets.Image(slot, 2, screen.Surface.View, _sampler);
        _sets.Image(slot, 3, screen.Velocity.View, _sampler);
        _sets.Image(slot, 4, previousDepth.View, _sampler);
        _sets.Image(slot, 5, _raw.View, _sampler);
        _sets.Image(slot, 6, _history[previous].View, _sampler);
        _sets.Image(slot, 7, _raw.View);
        _sets.Image(slot, 8, _history[slot].View);
        previousDepth.BeginRead(cmd);
        _history[previous].BeginRead(cmd);
        var groupsX = (depth.Extent.Width + 7) / 8;
        var groupsY = (depth.Extent.Height + 7) / 8;
        var traceScope = profiler.Begin(cmd, "RT shadow trace");
        _raw.BeginStorageWrite(cmd);
        _sets.Dispatch(cmd, slot, frameSet, _trace, in constants, groupsX, groupsY);
        _raw.BeginRead(cmd);
        profiler.End(cmd, traceScope);

        var filterScope = profiler.Begin(cmd, "RT shadow denoise");
        _history[slot].BeginStorageWrite(cmd);
        _sets.Dispatch(cmd, slot, frameSet, _filter, in constants, groupsX, groupsY);
        _history[slot].BeginRead(cmd);
        profiler.End(cmd, filterScope);
    }

    public void Dispose()
    {
        _gd.DeferDestroy(() =>
        {
            _gd.Vk.DestroyPipeline(_gd.Device, _trace, null);
            _gd.Vk.DestroyPipeline(_gd.Device, _filter, null);
        });
        _sets.Dispose();
        _raw.Dispose();
        foreach (var image in _history) image.Dispose();
    }
}
