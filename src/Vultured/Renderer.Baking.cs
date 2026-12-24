using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

internal sealed record BakedLightmapDraw(DescriptorSet Set);

public sealed unsafe partial class Renderer
{
    private const uint LightmapBindingSlot = HeightMapBinding + 1;
    private const uint LightmapUvsBindingSlot = LightmapBindingSlot + 1;
    private readonly GpuBuffer _emptyLightmapUvs;
    private readonly Dictionary<LightmapBake, GpuLightmap> _lightmapAtlases = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<LightmapBake> _usedLightmaps = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(Scene Scene, Guid Id), RenderItem> _occlusionNodes = [];
    private readonly HashSet<Scene> _occlusionScenes = [];
    private readonly HashSet<Node> _occludedNodes = [];
    private bool _hasOcclusion;

    private sealed class GpuLightmap(Texture atlas, LightmapBinding[] bindings)
    {
        public Texture Atlas { get; } = atlas;
        public Dictionary<Guid, LightmapBinding> Bindings { get; } = bindings.ToDictionary(binding => binding.Id);
        public Dictionary<Guid, GpuLightmapMesh> Meshes { get; } = [];
    }

    private sealed record GpuLightmapMesh(Mesh Source, Mesh Mesh, GpuBuffer Uvs)
    {
        public (object, int) Textures { get; set; }
        public BakedLightmapDraw? Draw { get; set; }
    }

    internal void PrepareBakes(Scene scene, IReadOnlyList<Scene> additive, List<RenderItem> items)
    {
        _hasOcclusion = scene.ActiveOcclusion is not null || additive.Any(s => s.ActiveOcclusion is not null);
        if (scene.ActiveLightmaps is null && !additive.Any(s => s.ActiveLightmaps is not null))
        {
            ReleaseLightmaps();
            return;
        }
        _usedLightmaps.Clear();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.BakeScene is not { ActiveLightmaps: { } bake }
                || item.MotionKey is not Node node || !BakeGeometry.IsStatic(node) || item.Mesh is not { Source: { } source, IsDynamic: false, Skin: null }
                || item.Material is not { AlphaMode: AlphaMode.Opaque, ShadingModel: ShadingModel.Lit, ViewImage: null }
                || item.Material is CustomMaterial || item.Material.Layers.Refracts || item.MirrorNode is not null || item.LayerSurface is not null
                || EffectiveDisplacement(item.Material).W != 0)
                continue;
            var id = BakeIds.Of(node);
            if (!_lightmapAtlases.TryGetValue(bake, out var gpu))
            {
                if (bake.Bindings.Length == 0) continue;
                gpu = new(Texture.FromHdrHalf(_gd, bake.Size, bake.Size, bake.RgbaHalf, "Baked lightmap atlas"), bake.Bindings);
                _lightmapAtlases.Add(bake, gpu);
            }
            _usedLightmaps.Add(bake);
            if (!gpu.Bindings.TryGetValue(id, out var binding) || binding.Transform != item.Transform
                || binding.CornerUvs.Length != source.Indices.Count || binding.CornerUvs.Length == 0
                || binding.GeometryHash != item.Mesh.BakeHash)
                continue;
            if (gpu.Meshes.TryGetValue(id, out var uploaded) && uploaded.Source != item.Mesh)
            {
                DestroyLightmapMesh(uploaded);
                gpu.Meshes.Remove(id);
                uploaded = null;
            }
            if (uploaded is null)
            {
                var vertices = source.Indices.Select(index => source.Vertices[(int)index]).ToArray();
                var indices = Enumerable.Range(0, vertices.Length).Select(index => (uint)index).ToArray();
                var mesh = new Mesh(_gd, vertices, indices);
                try
                {
                    var uvs = GpuBuffer.CreateWithData<Vector2>(_gd, binding.CornerUvs,
                        BufferUsageFlags.StorageBufferBit, "Baked lightmap UV1");
                    gpu.Meshes.Add(id, uploaded = new(item.Mesh, mesh, uvs));
                }
                catch
                {
                    mesh.Dispose();
                    throw;
                }
            }
            if (uploaded.Textures != item.TextureSource)
            {
                var set = AllocateSet(_materialLayout);
                CopyMaterialTextures(item.TextureSet, set);
                WriteLightmapDescriptors(set, gpu.Atlas, uploaded.Uvs);
                if (uploaded.Draw is { } old) ReleaseSet(old.Set);
                uploaded.Draw = new(set);
                uploaded.Textures = item.TextureSource;
            }
            // The copy has a vertex for each corner of the full mesh, which the levels do not refer to.
            node.MeshRenderer?.DrawFull();
            items[i] = item with { Mesh = uploaded.Mesh, Lightmap = uploaded.Draw, Lod = 0, ShadowLod = 0 };
        }
        foreach (var removed in _lightmapAtlases.Keys.Where(map => !_usedLightmaps.Contains(map)).ToArray())
        {
            DestroyLightmap(_lightmapAtlases[removed]);
            _lightmapAtlases.Remove(removed);
        }
    }

    /// <param name="except">Slots the caller writes: an image they held may be gone.</param>
    private void CopyMaterialTextures(DescriptorSet source, DescriptorSet destination, List<StreamedSlot>? except = null, uint first = 0)
    {
        var copies = stackalloc CopyDescriptorSet[(int)LightmapBindingSlot];
        uint count = 0;
        for (var i = first; i < LightmapBindingSlot; i++)
        {
            var written = false;
            foreach (var slot in except ?? []) written |= slot.Binding == i;
            if (written) continue;
            copies[count++] = new CopyDescriptorSet
            {
                SType = StructureType.CopyDescriptorSet, SrcSet = source, DstSet = destination,
                SrcBinding = i, DstBinding = i, DescriptorCount = 1,
            };
        }
        _vk.UpdateDescriptorSets(_gd.Device, 0, null, count, copies);
    }

    private void WriteLightmapDescriptors(DescriptorSet set, Texture atlas, GpuBuffer uvs)
    {
        WriteImage(set, LightmapBindingSlot, atlas.Sampler, atlas.View);
        var buffer = new DescriptorBufferInfo(uvs.Handle, 0, uvs.Size);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet, DstSet = set, DstBinding = LightmapUvsBindingSlot,
            DescriptorCount = 1, DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = &buffer,
        };
        _vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
    }

    private void ReleaseLightmaps()
    {
        foreach (var atlas in _lightmapAtlases.Values) DestroyLightmap(atlas);
        _lightmapAtlases.Clear();
        _usedLightmaps.Clear();
    }

    private void DestroyLightmap(GpuLightmap atlas)
    {
        foreach (var mesh in atlas.Meshes.Values) DestroyLightmapMesh(mesh);
        atlas.Atlas.Dispose();
    }

    private void DestroyLightmapMesh(GpuLightmapMesh mesh)
    {
        if (mesh.Draw is { } draw) ReleaseSet(draw.Set);
        mesh.Mesh.Dispose();
        mesh.Uvs.Dispose();
    }

    private void FindOccluded(ReadOnlySpan<RenderItem> items, Camera camera, bool perspective)
    {
        _occludedNodes.Clear();
        _occlusionNodes.Clear();
        _occlusionScenes.Clear();
        if (!perspective || !_hasOcclusion) return;
        var forward = camera.Forward;
        var absoluteForward = Vector3.Abs(forward);
        foreach (var item in items)
        {
            if (item.BakeScene is not { ActiveOcclusion: { } pvs } scene
                || pvs.Cells.Length == 0 || item.MotionKey is not Node node || !BakeGeometry.IsStatic(node)
                || item.Material.AlphaMode != AlphaMode.Opaque || item.Material is CustomMaterial
                || item.Material.Layers.Refracts || item.MirrorNode is not null || EffectiveDisplacement(item.Material).W != 0)
                continue;
            _occlusionScenes.Add(scene);
            _occlusionNodes[(scene, BakeIds.Of(node))] = item;
        }
        foreach (var scene in _occlusionScenes)
        foreach (var entry in scene.Occlusion!.HiddenFrom(camera.Position))
        {
            var blocker = scene.Occlusion.Objects[entry.Blocker];
            if (!Matches(scene, blocker, out var wall) || wall.Components?.BakeOccluder != true
                || Vector3.Dot(blocker.Bounds.Center - camera.Position, forward)
                    - Vector3.Dot(blocker.Bounds.Extents, absoluteForward) <= camera.Near)
                continue;
            if (Matches(scene, scene.Occlusion.Objects[entry.Target], out var target)) _occludedNodes.Add(target);
        }

        bool Matches(Scene scene, OcclusionObject baked, out Node node)
        {
            if (_occlusionNodes.TryGetValue((scene, baked.Id), out var item) && item.MotionKey is Node live
                && item.Transform == baked.Transform && live.MeshRenderer?.Mesh?.BakeHash == baked.GeometryHash
                && live.MeshRenderer is { Mesh: { IsDynamic: false, Skin: null }, DrivenBy: null })
            {
                node = live;
                return true;
            }
            node = null!;
            return false;
        }
    }
}

