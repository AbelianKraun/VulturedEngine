using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>Indexed by the TLAS custom instance index. Textures are shared across hit records.</summary>
internal sealed unsafe class RayMaterialTable : IDisposable
{
    internal const int TextureCount = 64;
    internal const int MaxInstances = 65536;
    private readonly GraphicsDevice _gd;
    private readonly Texture _white;
    private readonly DescriptorPool _pool;
    private readonly DescriptorSet[] _sets = new DescriptorSet[Renderer.FramesInFlight];
    private readonly GpuBuffer?[] _buffers = new GpuBuffer[Renderer.FramesInFlight];
    private readonly List<RayMaterial> _materials = [];
    private readonly Dictionary<Texture, uint> _indices = [];
    private readonly DescriptorImageInfo[] _images = new DescriptorImageInfo[TextureCount];

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct RayMaterial(Vector4 Color, Vector4 EmissionMetallic, Vector4 Surface,
        uint Albedo, uint MetallicRoughness, uint Emissive, uint LightChannels, Vector4 Uv, Vector4 UvOffset, Vector4 Triplanar, ulong Vertices, ulong Indices);

    public DescriptorSetLayout Layout { get; }
    public DescriptorSet Set(int slot) => _sets[slot];

    public RayMaterialTable(GraphicsDevice gd, Texture white)
    {
        _gd = gd;
        _white = white;
        var bindings = stackalloc DescriptorSetLayoutBinding[]
        {
            new(0, DescriptorType.StorageBuffer, 1, ShaderStageFlags.ComputeBit),
            new(1, DescriptorType.CombinedImageSampler, TextureCount, ShaderStageFlags.ComputeBit),
        };
        var layoutInfo = new DescriptorSetLayoutCreateInfo(StructureType.DescriptorSetLayoutCreateInfo,
            bindingCount: 2, pBindings: bindings);
        gd.Vk.CreateDescriptorSetLayout(gd.Device, in layoutInfo, null, out var layout)
            .ThrowOnError("vkCreateDescriptorSetLayout (RT materials)");
        Layout = layout;
        gd.SetName(layout, "RT material table");
        var sizes = stackalloc DescriptorPoolSize[]
        {
            new(DescriptorType.StorageBuffer, Renderer.FramesInFlight),
            new(DescriptorType.CombinedImageSampler, Renderer.FramesInFlight * TextureCount),
        };
        var poolInfo = new DescriptorPoolCreateInfo(StructureType.DescriptorPoolCreateInfo,
            maxSets: Renderer.FramesInFlight, poolSizeCount: 2, pPoolSizes: sizes);
        gd.Vk.CreateDescriptorPool(gd.Device, in poolInfo, null, out _pool).ThrowOnError("vkCreateDescriptorPool (RT materials)");
        gd.SetName(_pool, "RT material table");
        var allocate = new DescriptorSetAllocateInfo(StructureType.DescriptorSetAllocateInfo,
            descriptorPool: _pool, descriptorSetCount: 1, pSetLayouts: &layout);
        for (var i = 0; i < _sets.Length; i++)
        {
            gd.Vk.AllocateDescriptorSets(gd.Device, in allocate, out _sets[i]).ThrowOnError("vkAllocateDescriptorSets (RT materials)");
            gd.SetName(_sets[i], $"RT material table {i}");
        }
    }

    public void Begin()
    {
        _materials.Clear();
        _indices.Clear();
        Array.Fill(_images, new DescriptorImageInfo(_white.Sampler, _white.View, ImageLayout.ShaderReadOnlyOptimal));
        _indices.Add(_white, 0);
    }

    public void Add(in RenderItem instance, in TextureMapping mapping, ulong vertices, ulong indices)
    {
        var material = instance.Material;
        var values = instance.Values;
        _materials.Add(new RayMaterial(values.BaseColor, new Vector4(values.EmissiveColor, values.Metallic),
            new Vector4(values.Roughness, material.Layers.DoubleSided ? 1f : 0f, 0, 0), Index(instance.Albedo),
            Index(instance.MetallicRoughnessMap), Index(instance.EmissiveMap), instance.LightChannels,
            mapping.Uv, mapping.Offset, mapping.Triplanar, vertices, indices));
    }

    private uint Index(Texture? texture)
    {
        if (texture is null) return 0;
        if (_indices.TryGetValue(texture, out var index)) return index;
        if (_indices.Count == TextureCount) return 0;
        index = (uint)_indices.Count;
        _indices.Add(texture, index);
        _images[index] = new DescriptorImageInfo(texture.Sampler, texture.StreamView, ImageLayout.ShaderReadOnlyOptimal);
        return index;
    }

    public void Upload(int slot)
    {
        var bytes = (ulong)Math.Max(1, _materials.Count) * (uint)sizeof(RayMaterial);
        ref var buffer = ref _buffers[slot];
        if (buffer is null || buffer.Size < bytes)
        {
            var old = buffer;
            buffer = new GpuBuffer(_gd, Math.Max(bytes, 2 * (old?.Size ?? 0)), BufferUsageFlags.StorageBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"RT hit records {slot}");
            old?.Dispose();
        }
        buffer.Write<RayMaterial>(CollectionsMarshal.AsSpan(_materials));
        var info = new DescriptorBufferInfo(buffer.Handle, 0, buffer.Size);
        fixed (DescriptorImageInfo* images = _images)
        {
            var writes = stackalloc WriteDescriptorSet[]
            {
                new(StructureType.WriteDescriptorSet, dstSet: _sets[slot], dstBinding: 0,
                    descriptorCount: 1, descriptorType: DescriptorType.StorageBuffer, pBufferInfo: &info),
                new(StructureType.WriteDescriptorSet, dstSet: _sets[slot], dstBinding: 1,
                    descriptorCount: TextureCount, descriptorType: DescriptorType.CombinedImageSampler, pImageInfo: images),
            };
            _gd.Vk.UpdateDescriptorSets(_gd.Device, 2, writes, 0, null);
        }
    }

    public void Dispose()
    {
        _gd.DeferDestroy(() =>
        {
            _gd.Vk.DestroyDescriptorPool(_gd.Device, _pool, null);
            _gd.Vk.DestroyDescriptorSetLayout(_gd.Device, Layout, null);
        });
        foreach (var buffer in _buffers) buffer?.Dispose();
    }
}
