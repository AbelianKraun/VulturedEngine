using Silk.NET.Vulkan;

namespace Vultured;

internal sealed unsafe class DdgiPass : IDisposable
{
    internal sealed record Atlas(RenderTarget Irradiance, RenderTarget Distance, RenderTarget State) : IDisposable
    {
        public void Dispose()
        {
            Irradiance.Dispose();
            Distance.Dispose();
            State.Dispose();
        }
    }

    private readonly GraphicsDevice _gd;
    private readonly RayComputeSet _sets;
    private readonly Pipeline _update;
    private readonly Atlas[] _atlas;
    private uint _seed;
    private bool _valid;
    private byte _previousMask;

    private readonly record struct Constants(float Hysteresis, uint Seed, uint Mask, uint History);
    public ProbeGrid Grid { get; }

    public DdgiPass(GraphicsDevice gd, DescriptorSetLayout frameLayout, DescriptorSetLayout materials, in ProbeGrid grid)
    {
        _gd = gd;
        Grid = grid;
        _sets = new RayComputeSet(gd, frameLayout, materials, 16, "DDGI descriptors",
            DescriptorType.AccelerationStructureKhr, DescriptorType.CombinedImageSampler,
            DescriptorType.CombinedImageSampler, DescriptorType.CombinedImageSampler,
            DescriptorType.StorageImage, DescriptorType.StorageImage, DescriptorType.StorageImage);
        _update = PipelineFactory.CreateCompute(gd, _sets.Layout, "ray_ddgi.comp");
        _atlas = Enumerable.Range(0, Renderer.FramesInFlight).Select(i =>
        {
            var extent = new Extent2D((uint)Grid.AtlasWidth, (uint)Grid.AtlasHeight);
            return new Atlas(
                RenderTarget.StorageColor(gd, extent, RenderTarget.HdrFormat, $"DDGI irradiance {i}"),
                RenderTarget.StorageColor(gd, extent, RenderTarget.HdrFormat, $"DDGI distance moments {i}"),
                RenderTarget.StorageColor(gd, new Extent2D((uint)Grid.X, (uint)(Grid.Y * Grid.Z)),
                    RenderTarget.HdrFormat, $"DDGI offset and classification {i}", sampledInVertex: true));
        }).ToArray();
    }

    public Atlas Output(int slot) => _atlas[slot];

    public void Record(CommandBuffer cmd, int slot, DescriptorSet frameSet, AccelerationStructureKHR top,
        DescriptorSet materials, Sampler sampler, RayTracingSettings settings, GpuProfiler profiler)
    {
        var current = _atlas[slot];
        var previous = _atlas[1 - slot];
        var constants = new Constants(settings.ProbeHysteresis, _seed++, settings.Mask,
            _valid && settings.Mask == _previousMask ? 1u : 0u);
        _previousMask = settings.Mask;
        _valid = true;
        _sets.Acceleration(slot, 0, top);
        _sets.Image(slot, 1, previous.Irradiance.View, sampler);
        _sets.Image(slot, 2, previous.Distance.View, sampler);
        _sets.Image(slot, 3, previous.State.View, sampler);
        _sets.Image(slot, 4, current.Irradiance.View);
        _sets.Image(slot, 5, current.Distance.View);
        _sets.Image(slot, 6, current.State.View);

        var scope = profiler.Begin(cmd, "DDGI probe trace and update");
        previous.Irradiance.BeginRead(cmd);
        previous.Distance.BeginRead(cmd);
        previous.State.BeginRead(cmd);
        current.Irradiance.BeginStorageWrite(cmd);
        current.Distance.BeginStorageWrite(cmd);
        current.State.BeginStorageWrite(cmd);
        _sets.Dispatch(cmd, slot, frameSet, _update, in constants, (uint)Grid.X, (uint)Grid.Y, (uint)Grid.Z, materials);
        current.Irradiance.BeginRead(cmd);
        current.Distance.BeginRead(cmd);
        current.State.BeginRead(cmd);
        profiler.End(cmd, scope);
    }

    public void Dispose()
    {
        foreach (var atlas in _atlas) atlas.Dispose();
        _sets.Dispose();
        _gd.DeferDestroy(() => _gd.Vk.DestroyPipeline(_gd.Device, _update, null));
    }
}
