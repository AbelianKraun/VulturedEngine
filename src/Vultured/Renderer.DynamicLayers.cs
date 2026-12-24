using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>The material descriptor set a node with Dynamic layers draws with: its material's maps plus the layer textures and buffer.</summary>
internal sealed record DynamicLayersDraw(DescriptorSet Set);

public sealed unsafe partial class Renderer
{
    private const uint LayerTextureBinding = LightmapUvsBindingSlot + 1;
    private const uint LayerPatternBinding = LayerTextureBinding + DynamicLayersSettings.MaxLayers;
    internal const uint LayerDataBinding = LayerPatternBinding + DynamicLayersSettings.MaxLayers;
    private const int LayerSamplerCount = 2 * DynamicLayersSettings.MaxLayers;
    private const int LayerParameterCount = 1 + 2 * DynamicLayersSettings.MaxLayers;
    private readonly GpuBuffer _emptyLayerData;
    private readonly Dictionary<DynamicLayerSurface, GpuLayers> _layerSurfaces = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<DynamicLayerSurface> _usedLayerSurfaces = new(ReferenceEqualityComparer.Instance);

    /// <summary>What the GPU needs for one <see cref="DynamicLayerSurface"/> besides its textures, rebuilt when its generation changes.</summary>
    private sealed class GpuLayers(int generation, GpuBuffer data, Mesh? mesh, Texture?[] patterns)
    {
        public int Generation { get; } = generation;
        public GpuBuffer Data { get; } = data;
        /// <summary>The unwrapped copy of the node's mesh, when the layers split its vertices.</summary>
        public Mesh? Mesh { get; } = mesh;
        /// <summary>The weights of the node's mesh on <see cref="Mesh"/>.</summary>
        public MorphState? Morph { get; } = mesh?.Morphs is { } morphs ? new(morphs) : null;
        public Texture?[] Patterns { get; } = patterns;
        public (object, int) Textures { get; set; }
        public DynamicLayersDraw? Draw { get; set; }
    }

    /// <summary>
    /// Gives each item with Dynamic layers the descriptor set that adds its layer textures (and the unwrapped mesh when
    /// the layers split vertices). The layer textures upload their changed rectangles themselves, as every
    /// <see cref="DynamicTexture"/> does. Custom and render-texture materials draw without layers.
    /// </summary>
    internal void PrepareDynamicLayers(List<RenderItem> items)
    {
        _usedLayerSurfaces.Clear();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.LayerSurface is not { } surface || item.Material is CustomMaterial || item.Material.ViewImage is not null) continue;
            _usedLayerSurfaces.Add(surface);
            if (_layerSurfaces.TryGetValue(surface, out var gpu) && gpu.Generation != surface.Generation)
            {
                DestroyLayers(gpu);
                _layerSurfaces.Remove(surface);
                gpu = null;
            }
            if (gpu is null) _layerSurfaces.Add(surface, gpu = CreateLayers(surface, item.BakeScene));
            if (gpu.Textures != item.TextureSource || gpu.Draw is null)
            {
                var set = AllocateSet(_materialLayout);
                CopyMaterialTextures(item.TextureSet, set);
                WriteLayerDescriptors(set, surface, gpu);
                if (gpu.Draw is { } old) ReleaseSet(old.Set);
                gpu.Draw = new(set);
                gpu.Textures = item.TextureSource;
            }
            items[i] = item with { Layers = gpu.Draw };
            if (gpu.Mesh is not { } unwrapped) continue;
            // The copy has vertices of its own, and no levels of detail refer to them.
            surface.Node.MeshRenderer?.DrawFull();
            items[i] = items[i] with { Mesh = unwrapped, Morph = item.Morph is { } morph ? gpu.Morph?.Follow(morph) : null, Lod = 0, ShadowLod = 0 };
        }
        if (_layerSurfaces.Count == _usedLayerSurfaces.Count) return;
        foreach (var stale in _layerSurfaces.Keys.Where(surface => !_usedLayerSurfaces.Contains(surface)).ToArray())
        {
            DestroyLayers(_layerSurfaces[stale]);
            _layerSurfaces.Remove(stale);
            ReleaseTextures(stale);
        }
    }

    private GpuLayers CreateLayers(DynamicLayerSurface surface, Scene? scene)
    {
        var texels = surface.Texels;
        var parameters = surface.ShaderParameters();
        var bytes = new byte[parameters.Length * 16 + Math.Max(1, texels.Uvs.Length) * 8];
        MemoryMarshal.AsBytes(parameters.AsSpan()).CopyTo(bytes);
        MemoryMarshal.AsBytes(texels.Uvs.AsSpan()).CopyTo(bytes.AsSpan(parameters.Length * 16));
        var data = GpuBuffer.CreateWithData<byte>(_gd, bytes, BufferUsageFlags.StorageBufferBit, $"Dynamic layers of '{surface.Node.Name}'");
        Mesh? mesh = null;
        try
        {
            if (texels.Remapped is { } remapped) mesh = Mesh.Create(_gd, remapped);
        }
        catch
        {
            data.Dispose();
            throw;
        }
        var patterns = new Texture?[DynamicLayersSettings.MaxLayers];
        var layers = surface.Settings.Layers;
        for (var i = 0; i < layers.Length; i++)
        {
            if (layers[i].Texture is not { } key) continue;
            try
            {
                patterns[i] = scene?.ResolveSceneTexture?.Invoke(key, false);
            }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                Log.Warning($"Dynamic layer '{layers[i].Name}' of '{surface.Node.Name}' draws without its texture '{key}': {e.Message}");
            }
        }
        return new GpuLayers(surface.Generation, data, mesh, patterns);
    }

    /// <summary>Writes the layer bindings of a material set: the surface's textures and buffer, or harmless defaults without one.</summary>
    private void WriteLayerDescriptors(DescriptorSet set, DynamicLayerSurface? surface, GpuLayers? gpu = null)
    {
        for (var i = 0; i < DynamicLayersSettings.MaxLayers; i++)
        {
            Texture layer = surface is not null && i < surface.Layers.Count && surface.Layers[i].Texture.CanBind(_gd)
                ? surface.Layers[i].Texture : _whiteTexture;
            WriteImage(set, LayerTextureBinding + (uint)i, layer.Sampler, layer.View);
            var pattern = gpu?.Patterns[i] is { } p && p.CanBind(_gd) ? p : _whiteTexture;
            WriteImage(set, LayerPatternBinding + (uint)i, pattern.Sampler, pattern.View);
        }
        var data = gpu?.Data ?? _emptyLayerData;
        var buffer = new DescriptorBufferInfo(data.Handle, 0, data.Size);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = LayerDataBinding,
            DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &buffer,
        };
        _vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
    }

    private void DestroyLayers(GpuLayers gpu)
    {
        if (gpu.Draw is { } draw) ReleaseSet(draw.Set);
        gpu.Data.Dispose();
        gpu.Mesh?.Dispose();
    }

    /// <summary>A surface no longer drawn gives back the GPU copies of its textures; they come back if it is drawn again.</summary>
    private static void ReleaseTextures(DynamicLayerSurface surface)
    {
        foreach (var layer in surface.Layers) layer.Texture.ReleaseGpu();
    }

    private void ReleaseLayerSurfaces()
    {
        foreach (var (surface, gpu) in _layerSurfaces)
        {
            DestroyLayers(gpu);
            ReleaseTextures(surface);
        }
        _layerSurfaces.Clear();
    }
}
