using Silk.NET.Vulkan;

namespace Vultured;

internal sealed unsafe class ShaderParameterBindings : IDisposable
{
    private readonly GraphicsDevice _gd;
    private readonly Texture _fallback;
    private readonly DescriptorPool _pool;
    private readonly GpuBuffer?[] _buffers = new GpuBuffer?[Renderer.FramesInFlight];
    private readonly DescriptorSet[] _sets = new DescriptorSet[Renderer.FramesInFlight];
    private readonly long?[] _versions = new long?[Renderer.FramesInFlight];
    private readonly Texture?[,] _written = new Texture?[Renderer.FramesInFlight, ShaderParameters.MaxTextures];
    public ShaderParameters Parameters { get; }
    /// <summary>The last frame the renderer drew with these values, by its own count.</summary>
    public long LastUsed { get; set; }
    /// <summary>False once a reloaded shader declares a block of another size.</summary>
    public bool Fits => (ulong)Parameters.Data.Length == _buffers[0]!.Size;

    public ShaderParameterBindings(GraphicsDevice gd, DescriptorSetLayout layout, ShaderParameters parameters, Texture fallback)
    {
        _gd = gd;
        _fallback = fallback;
        Parameters = parameters;
        var sizes = stackalloc DescriptorPoolSize[]
        {
            new(DescriptorType.UniformBuffer, Renderer.FramesInFlight),
            new(DescriptorType.CombinedImageSampler, Renderer.FramesInFlight * ShaderParameters.MaxTextures),
        };
        var pool = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = Renderer.FramesInFlight,
            PoolSizeCount = 2,
            PPoolSizes = sizes,
        };
        gd.Vk.CreateDescriptorPool(gd.Device, in pool, null, out _pool).ThrowOnError("Custom shader descriptor pool");
        gd.SetName(_pool, "Custom shader parameters");
        try
        {
            for (var i = 0; i < _sets.Length; i++)
            {
                var allocate = new DescriptorSetAllocateInfo
                {
                    SType = StructureType.DescriptorSetAllocateInfo,
                    DescriptorPool = _pool,
                    DescriptorSetCount = 1,
                    PSetLayouts = &layout,
                };
                gd.Vk.AllocateDescriptorSets(gd.Device, in allocate, out _sets[i]).ThrowOnError("Custom shader descriptor set");
                var buffer = _buffers[i] = new GpuBuffer(gd, (ulong)parameters.Data.Length, BufferUsageFlags.UniformBufferBit,
                    MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "Custom shader uniform buffer");
                var info = new DescriptorBufferInfo(buffer.Handle, 0, buffer.Size);
                var write = new WriteDescriptorSet
                {
                    SType = StructureType.WriteDescriptorSet,
                    DstSet = _sets[i],
                    DescriptorCount = 1,
                    DescriptorType = DescriptorType.UniformBuffer,
                    PBufferInfo = &info,
                };
                gd.Vk.UpdateDescriptorSets(gd.Device, 1, in write, 0, null);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Prepare(int frame)
    {
        if (_versions[frame] != Parameters.Version)
        {
            _buffers[frame]!.Write<byte>(Parameters.Data);
            _versions[frame] = Parameters.Version;
        }
        for (var i = 0; i < ShaderParameters.MaxTextures; i++)
        {
            var texture = Parameters.Textures[i] is { } set && set.CanBind(_gd) ? set : _fallback;
            if (ReferenceEquals(_written[frame, i], texture)) continue;
            WriteImage(_gd, _sets[frame], (uint)i + 1, texture.Sampler, texture.View);
            _written[frame, i] = texture;
        }
    }

    public DescriptorSet Set(int frame) => _sets[frame];

    internal static void WriteImage(GraphicsDevice gd, DescriptorSet set, uint binding, Sampler sampler, ImageView view)
    {
        var image = new DescriptorImageInfo(sampler, view, ImageLayout.ShaderReadOnlyOptimal);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = binding,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &image,
        };
        gd.Vk.UpdateDescriptorSets(gd.Device, 1, in write, 0, null);
    }

    public void Dispose()
    {
        _gd.DeferDestroy(() => _gd.Vk.DestroyDescriptorPool(_gd.Device, _pool, null));
        foreach (var buffer in _buffers) buffer?.Dispose();
    }
}
