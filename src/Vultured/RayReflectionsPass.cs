using Silk.NET.Vulkan;

namespace Vultured;

internal sealed unsafe class RayReflectionsPass : IDisposable
{
    private readonly GraphicsDevice _gd;
    private readonly RayComputeSet _sets;
    private readonly Pipeline _trace;
    private readonly RenderTarget _result;

    private readonly record struct Constants(float RoughnessCutoff, float MaximumDistance, uint Mask);
    public ImageView Output => _result.View;

    public RayReflectionsPass(GraphicsDevice gd, DescriptorSetLayout frameLayout, DescriptorSetLayout materials, Extent2D extent)
    {
        _gd = gd;
        _sets = new RayComputeSet(gd, frameLayout, materials, 12, "RT reflection descriptors",
            DescriptorType.AccelerationStructureKhr, DescriptorType.CombinedImageSampler,
            DescriptorType.CombinedImageSampler, DescriptorType.StorageImage);
        _trace = PipelineFactory.CreateCompute(gd, _sets.Layout, "ray_reflections.comp");
        _result = RenderTarget.StorageColor(gd, extent, RenderTarget.HdrFormat, "RT reflection radiance");
    }

    public void Record(CommandBuffer cmd, int slot, DescriptorSet frameSet, AccelerationStructureKHR top,
        DescriptorSet materials, ScreenSpacePasses screen, RayTracingSettings settings, GpuProfiler profiler)
    {
        var constants = new Constants(settings.ReflectionRoughness, settings.ReflectionDistance, settings.Mask);
        var scope = profiler.Begin(cmd, "RT reflection trace and shade");
        _sets.Acceleration(slot, 0, top);
        _sets.Image(slot, 1, screen.Depth(slot).View, screen.NearestSampler);
        _sets.Image(slot, 2, screen.Surface.View, screen.NearestSampler);
        _sets.Image(slot, 3, _result.View);
        _result.BeginStorageWrite(cmd);
        _sets.Dispatch(cmd, slot, frameSet, _trace, in constants,
            (_result.Extent.Width + 7) / 8, (_result.Extent.Height + 7) / 8, materials: materials);
        _result.BeginRead(cmd);
        profiler.End(cmd, scope);
    }

    public void Dispose()
    {
        _result.Dispose();
        _sets.Dispose();
        _gd.DeferDestroy(() => _gd.Vk.DestroyPipeline(_gd.Device, _trace, null));
    }
}
