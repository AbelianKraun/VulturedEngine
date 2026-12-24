using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>The images and settings of a terrain's layers on the GPU. They never change; the weights and patches do.</summary>
internal sealed unsafe class TerrainMaterial : IDisposable
{
    private readonly GraphicsDevice _gd;

    public SampledImageArray Colors { get; }
    /// <summary>One neutral slice when no layer has a normal, roughness or occlusion map.</summary>
    public SampledImageArray Details { get; }
    public Sampler Sampler { get; }
    public GpuBuffer Settings { get; }

    public TerrainMaterial(GraphicsDevice gd, IReadOnlyList<TerrainLayer> layers, TerrainOptions options)
    {
        _gd = gd;
        var side = TerrainLayerImages.Side(layers, options.LayerResolution);
        Colors = Create(layers.Select(layer => TerrainLayerImages.Color(layer, side)), layers.Count, side, Format.R8G8B8A8Srgb, "Terrain layer colours");
        var detailed = layers.Where(TerrainLayerImages.HasDetail).ToArray();
        Details = detailed.Length == 0
            ? Create([[128, 128, 255, 255]], 1, 1, Format.R8G8B8A8Unorm, "Terrain layer details")
            : Create(detailed.Select(layer => TerrainLayerImages.Detail(layer, side)), detailed.Length, side, Format.R8G8B8A8Unorm, "Terrain layer details");
        Settings = GpuBuffer.CreateWithData<Vector4>(gd, GpuTerrainLayer.Pack(layers, options), BufferUsageFlags.StorageBufferBit, "Terrain layer settings");

        // The sampling of an ordinary texture.
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Linear,
            AddressModeU = SamplerAddressMode.Repeat,
            AddressModeV = SamplerAddressMode.Repeat,
            AddressModeW = SamplerAddressMode.Repeat,
            AnisotropyEnable = gd.MaxAnisotropy > 1,
            MaxAnisotropy = gd.MaxAnisotropy,
            MaxLod = Vk.LodClampNone,
        };
        gd.Vk.CreateSampler(gd.Device, in info, null, out var sampler).ThrowOnError("vkCreateSampler");
        Sampler = sampler;
        gd.SetName(sampler, "Terrain layer sampler");
    }

    private SampledImageArray Create(IEnumerable<byte[]> slices, int count, int side, Format format, string name)
    {
        var array = new SampledImageArray(_gd, (uint)side, (uint)BitOperations.Log2((uint)side) + 1, (uint)count, format, cube: false, name);
        var index = 0;
        foreach (var pixels in slices) array.Upload(pixels, index++, (uint)side);
        return array;
    }

    public void Dispose()
    {
        Colors.Dispose();
        Details.Dispose();
        Settings.Dispose();
        var (gd, sampler) = (_gd, Sampler);
        gd.DeferDestroy(() => gd.Vk.DestroySampler(gd.Device, sampler, null));
    }
}
