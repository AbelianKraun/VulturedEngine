using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private const int DecalArraySize = 128;
    private const int DecalArrayLayers = 128;
    private const uint DecalDataBinding = 30, DecalTilesBinding = 31, DecalAlbedoBinding = 32, DecalNormalBinding = 33;

    private readonly DecalBatcher _decals = new();
    private readonly LayerCache<Texture> _decalAlbedoLayers = new(DecalArrayLayers);
    private readonly LayerCache<Texture> _decalNormalLayers = new(DecalArrayLayers);
    private readonly SampledImageArray _decalAlbedo, _decalNormals;
    private readonly GpuBuffer _emptyDecalBuffer;
    private readonly Func<Texture?, bool, int> _decalLayer;
    private bool _warnedDecalTextures;

    private SampledImageArray CreateDecalArray(Format format, string name) =>
        new(_gd, DecalArraySize, (uint)BitOperations.Log2(DecalArraySize) + 1, DecalArrayLayers, format, cube: false, name);

    private GpuBuffer CreateDecalBuffer(ulong size, string name) =>
        new(_gd, size, BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, name);

    private void BindDecalDescriptors(DescriptorSet set)
    {
        WriteStorageBuffer(set, DecalDataBinding, _emptyDecalBuffer);
        WriteStorageBuffer(set, DecalTilesBinding, _emptyDecalBuffer);
        WriteImage(set, DecalAlbedoBinding, _lightImages.Sampler, _decalAlbedo.View);
        WriteImage(set, DecalNormalBinding, _lightImages.Sampler, _decalNormals.View);
    }

    private void BeginDecals(ReadOnlySpan<DecalInstance> decals)
    {
        _decalAlbedoLayers.BeginFrame();
        _decalNormalLayers.BeginFrame();
        _decals.Begin(decals);
    }

    private int PrepareDecals(ref Frame frame, ref FrameUniforms uniforms, Vector3 camera, uint layers)
    {
        if (!_decals.HasCandidates) return 0;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var count = _decals.Prepare(uniforms.ViewProjection, camera, layers, yUp: false, _decalLayer);
        if (count > 0)
        {
            var visible = _decals.Visible;
            var words = _decals.TileWords;
            EnsureDecalBuffer(ref frame.Decals, frame.DescriptorSet, DecalDataBinding,
                (ulong)(count * sizeof(DecalBatcher.GpuDecal)), "Visible decals");
            EnsureDecalBuffer(ref frame.DecalTiles, frame.DescriptorSet, DecalTilesBinding,
                (ulong)(words.Length * sizeof(uint)), "Decal screen tiles");
            frame.Decals!.Write(visible);
            frame.DecalTiles!.Write(words);
            uniforms.DecalView = new Vector4(count, BitConverter.UInt32BitsToSingle(TerrainLayerMask), 0, 0);
        }
        Timings.Lap("Decals (CPU)", start);
        return count;
    }

    private int DecalLayer(Texture? texture, bool normal)
    {
        if (texture is null) return -1;
        var (cache, array) = normal ? (_decalNormalLayers, _decalNormals) : (_decalAlbedoLayers, _decalAlbedo);
        var layer = cache.Acquire(texture, out var assigned);
        if (layer >= 0)
        {
            if (assigned) array.Upload(texture, layer, DecalArraySize, reconstructNormal: normal);
            return layer;
        }
        if (!_warnedDecalTextures) Log.Warning($"Decals exceeded {DecalArrayLayers} distinct textures of one type in a frame.");
        _warnedDecalTextures = true;
        return -2;
    }

    private void EnsureDecalBuffer(ref GpuBuffer? buffer, DescriptorSet set, uint binding, ulong size, string name)
    {
        if (buffer is not null && buffer.Size >= size) return;
        buffer?.Dispose();
        buffer = CreateDecalBuffer(BitOperations.RoundUpToPowerOf2(size), name);
        WriteStorageBuffer(set, binding, buffer);
    }
}
