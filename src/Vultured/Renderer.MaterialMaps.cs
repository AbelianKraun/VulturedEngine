using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private readonly Dictionary<(Material Material, MaterialMaps Maps), SwappedTextures> _swappedTextures = [];
    private readonly HashSet<(Material Material, MaterialMaps Maps)> _usedSwaps = [];

    /// <summary>Descriptor sets held for materials drawn with some of their textures swapped.</summary>
    internal int SwappedTextureSets => _swappedTextures.Count;

    /// <summary>
    /// Gives each item with swapped textures a descriptor set that holds them next to its material's others. Items with
    /// the same material and the same textures share one. A monitor material keeps showing its view, and a texture that
    /// was disposed leaves the material's in place.
    /// </summary>
    internal void PrepareMaterialMaps(List<RenderItem> items)
    {
        _usedSwaps.Clear();
        foreach (ref var item in CollectionsMarshal.AsSpan(items))
        {
            if (_streamedSlots.Count > 0) RefreshStreamed(item.Material.Root);
            if (item.Swapped is not { } swapped || item.Material.ViewImage is not null || !CanBind(swapped.Maps)) continue;
            var key = (item.Material.Root, swapped.Maps);
            _swappedTextures.TryGetValue(key, out var textures);
            if (textures is null || textures.Version != key.Root.TextureVersion + Revisions(swapped.Maps))
            {
                if (textures is not null) ReleaseSet(textures.Set);
                _swappedTextures[key] = textures = new(CreateSwappedSet(key.Root, swapped.Maps), key.Root.TextureVersion + Revisions(swapped.Maps));
            }
            _usedSwaps.Add(key);
            item = item with { Textures = textures };
        }
        if (_swappedTextures.Count == _usedSwaps.Count) return;
        foreach (var stale in _swappedTextures.Keys.Where(key => !_usedSwaps.Contains(key)).ToArray())
        {
            ReleaseSet(_swappedTextures[stale].Set);
            _swappedTextures.Remove(stale);
        }
    }

    private bool CanBind(in MaterialMaps maps)
    {
        return Live(maps.Albedo) && Live(maps.Normal) && Live(maps.MetallicRoughness) && Live(maps.Occlusion)
            && Live(maps.Emissive) && Live(maps.Height) && Live(maps.ToonRamp) && Live(maps.ClearCoatNormal);

        bool Live(Texture? texture) => texture is null || texture.CanBind(_gd);
    }

    private DescriptorSet CreateSwappedSet(Material material, in MaterialMaps maps)
    {
        var set = AllocateSet(_materialLayout);
        CopyMaterialTextures(material.DescriptorSet, set);
        Write(MaterialProperties.Albedo, 0, maps.Albedo, _whiteTexture, maps);
        Write(MaterialProperties.NormalMap, 1, maps.Normal, _flatNormalMap, maps);
        Write(MaterialProperties.MetallicRoughnessMap, 2, maps.MetallicRoughness, _whiteTexture, maps);
        Write(MaterialProperties.OcclusionMap, 3, maps.Occlusion, _whiteTexture, maps);
        Write(MaterialProperties.EmissiveMap, 4, maps.Emissive, _whiteTexture, maps);
        Write(MaterialProperties.ClearCoatNormalMap, 7, maps.ClearCoatNormal, _whiteTexture, maps);
        if (maps.Replaces(MaterialProperties.ToonRamp)) WriteToonRamp(set, maps.ToonRamp);
        if (maps.Replaces(MaterialProperties.HeightMap)) WriteHeightMap(set, maps.Height);
        return set;

        void Write(MaterialProperties map, uint binding, Texture? texture, Texture neutral, in MaterialMaps maps)
        {
            if (maps.Replaces(map)) WriteImage(set, binding, (texture ?? neutral).Sampler, (texture ?? neutral).StreamView);
        }
    }
}
