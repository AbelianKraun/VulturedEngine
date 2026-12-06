using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    /// <summary>Maximum point lights that can cast shadows at once.</summary>
    public const int MaxShadowedPointLights = PointShadowMath.Capacity;

    public int ShadowedPointLights { get; private set; }
    public int PointShadowFacesDrawn { get; private set; }

    private const int PointShadowLayerCount = MaxShadowedPointLights * PointShadowMath.Faces;

    [InlineArray(PointShadowLayerCount)]
    internal struct PointShadowMatrices
    {
        private Matrix4x4 _first;
    }

    private sealed class PointShadowSlot
    {
        public int LightIndex = -1;
        public bool Active;
        public bool Dirty;
        public bool DrawTerrain;
        public int Resolution;
        public readonly PointShadowCache Cache = new();
    }

    private sealed class PointShadowFace
    {
        public Frustum View;
        public readonly List<RenderItem> Casters = [];
        public readonly List<DrawBatch<RenderItem>> Batches = [];
    }

    private readonly PointShadowSlot[] _pointShadowSlots = [.. Enumerable.Range(0, MaxShadowedPointLights).Select(_ => new PointShadowSlot())];
    private readonly PointShadowFace[] _pointShadowFaces = [.. Enumerable.Range(0, PointShadowLayerCount).Select(_ => new PointShadowFace())];
    private readonly Vector4[] _pointShadowLightData = new Vector4[MaxLights];
    private readonly List<(RenderItem Item, BoundingSphere Bounds)> _pointShadowCandidates = [];
    private readonly List<PointShadowCaster> _pointShadowStamps = [];
    private readonly List<(RenderItem Item, BoundingSphere Bounds)> _nearbyPointShadowCasters = [];
    private RenderTarget? _pointShadowAtlas;

    private void SelectPointShadows(ReadOnlySpan<PointLight> lights, Vector3 cameraPosition)
    {
        PointShadowFacesDrawn = 0;
        Span<int> selected = stackalloc int[MaxShadowedPointLights];
        var budget = Math.Clamp(_settings.PointShadowBudget, 0, MaxShadowedPointLights);
        var count = PointShadowMath.Select(lights, cameraPosition, _settings.PointShadowDistance, selected[..budget]);
        ShadowedPointLights = count;
        foreach (var slot in _pointShadowSlots)
        {
            slot.Active = selected[..count].Contains(slot.LightIndex);
            slot.Dirty = false;
        }

        Array.Clear(_pointShadowLightData);
        foreach (var index in selected[..count])
        {
            var slotIndex = Array.FindIndex(_pointShadowSlots, slot => slot.LightIndex == index);
            if (slotIndex < 0)
            {
                slotIndex = Array.FindIndex(_pointShadowSlots, static slot => slot.LightIndex < 0);
                if (slotIndex < 0) slotIndex = Array.FindIndex(_pointShadowSlots, static slot => !slot.Active);
                _pointShadowSlots[slotIndex].Cache.Clear();
            }
            var slot = _pointShadowSlots[slotIndex];
            ref readonly var light = ref lights[index];
            slot.LightIndex = index;
            slot.Active = true;
            slot.Resolution = PointShadowMath.Resolution(light.ShadowResolution);
            var bias = float.IsFinite(light.ShadowBias) ? Math.Clamp(light.ShadowBias, 0f, 10f) : 1f;
            _pointShadowLightData[index] = new Vector4(slotIndex + 1, slot.Resolution, bias, _settings.PointShadowDistance);
        }
        if (count > 0)
            _pointShadowAtlas ??= RenderTarget.ShadowMap(_gd, PointShadowMath.MaxResolution, PointShadowLayerCount, "Point shadow atlas");
    }

    private void ReleasePointShadows()
    {
        foreach (var slot in _pointShadowSlots)
        {
            slot.LightIndex = -1;
            slot.Cache.Clear();
        }
        _pointShadowAtlas?.Dispose();
        _pointShadowAtlas = null;
    }

    private void WritePointShadowAtlas(DescriptorSet set) =>
        WriteImage(set, 29, _shadowSampler, ShadowedPointLights > 0 ? _pointShadowAtlas!.View : _shadowMap.View);

    private void PreparePointShadows(ref FrameUniforms uniforms, DescriptorSet set, ReadOnlySpan<PointLight> lights,
        ReadOnlySpan<RenderItem> items, bool terrainVisible)
    {
        // The cascades provide a valid array view for frames with no point shadows.
        WritePointShadowAtlas(set);
        if (ShadowedPointLights == 0) return;

        _pointShadowCandidates.Clear();
        foreach (ref readonly var item in items)
        {
            if (item.Material.AlphaMode == AlphaMode.Blend
                || (UsesMaterialLayers(item.Material) && item.Material.Layers.Refracts)) continue;
            var bounds = item.WorldBounds;
            if (item.Material is CustomMaterial custom)
                bounds = bounds with { Radius = bounds.Radius + Math.Max(0, custom.VertexBoundsPadding) };
            var relief = EffectiveDisplacement(item.Material);
            if (relief.W == 3)
                bounds = bounds with { Radius = bounds.Radius + relief.X * Math.Max(relief.Y, 1 - relief.Y) };
            _pointShadowCandidates.Add((item, bounds));
        }

        for (var slotIndex = 0; slotIndex < _pointShadowSlots.Length; slotIndex++)
        {
            var slot = _pointShadowSlots[slotIndex];
            if (!slot.Active) continue;
            ref readonly var light = ref lights[slot.LightIndex];
            var firstLayer = slotIndex * PointShadowMath.Faces;
            for (var face = 0; face < PointShadowMath.Faces; face++)
            {
                var layer = firstLayer + face;
                var matrix = PointShadowMath.FaceMatrix(light.Position, light.Range, face);
                uniforms.PointShadowViewProjection[layer] = matrix;
            }

            _pointShadowStamps.Clear();
            _nearbyPointShadowCasters.Clear();
            var animatedShader = false;
            foreach (var (item, bounds) in _pointShadowCandidates)
            {
                if (!PointShadowMath.Intersects(light.Position, light.Range, in bounds)) continue;
                _nearbyPointShadowCasters.Add((item, bounds));
                var material = item.Material;
                var masked = material.AlphaMode == AlphaMode.Mask;
                var mask = masked ? material.Albedo : null;
                animatedShader |= material is CustomMaterial || mask is RenderTexture;
                var relief = EffectiveDisplacement(material);
                var heightMap = relief.W == 3 ? material.HeightMap : null;
                animatedShader |= heightMap is RenderTexture;
                _pointShadowStamps.Add(new PointShadowCaster(item.Mesh, item.Transform, item.Mesh.VertexVersion,
                    item.Skin, item.Skin?.Version ?? 0, mask, (mask as DynamicTexture)?.Version ?? 0,
                    masked ? material.BaseColor.W : 0, masked ? material.AlphaCutoff : 0,
                    heightMap, (heightMap as DynamicTexture)?.Version ?? 0, relief.W == 3 ? relief : default));
            }

            slot.DrawTerrain = terrainVisible && _terrain.IntersectsPointShadow(light.Position, light.Range);
            slot.Dirty = slot.Cache.Update(new PointShadowProjection(light.Position, light.Range, slot.Resolution),
                slot.DrawTerrain ? Terrain : null, CollectionsMarshal.AsSpan(_pointShadowStamps), animatedShader);
            if (!slot.Dirty) continue;

            for (var face = 0; face < PointShadowMath.Faces; face++)
            {
                var layer = firstLayer + face;
                var pass = _pointShadowFaces[layer];
                pass.View = new Frustum(uniforms.PointShadowViewProjection[layer]);
                foreach (var (item, bounds) in _nearbyPointShadowCasters)
                    if (pass.View.Intersects(bounds)) pass.Casters.Add(item);
            }
        }
        _pointShadowCandidates.Clear();
        _pointShadowStamps.Clear();
        _nearbyPointShadowCasters.Clear();
    }

    private void RecordPointShadows(CommandBuffer cmd)
    {
        if (ShadowedPointLights == 0) return;
        var scope = _profiler.Begin(cmd, "Point shadows");
        var atlas = _pointShadowAtlas!;
        if (_pointShadowSlots.Any(static slot => slot.Dirty))
        {
            atlas.BeginWrite(cmd, keepContents: true);
            for (var i = 0; i < _pointShadowSlots.Length; i++)
            {
                var slot = _pointShadowSlots[i];
                if (!slot.Dirty) continue;
                var extent = new Extent2D((uint)slot.Resolution, (uint)slot.Resolution);
                for (var face = 0; face < PointShadowMath.Faces; face++)
                {
                    var layer = i * PointShadowMath.Faces + face;
                    var pass = _pointShadowFaces[layer];
                    var projection = ShadowCascades.Count + layer;
                    BeginShadowFace(cmd, atlas.LayerViews[layer], extent);
                    DrawMeshBatches(cmd, pass.Batches, MeshPass.Shadow, _shadowPipeline, projection);
                    DrawMeshBatches(cmd, pass.Batches, MeshPass.ShadowMask, _shadowMaskPipeline, projection);
                    if (slot.DrawTerrain) _terrain.RecordPointShadow(cmd, projection, in pass.View);
                    _vk.CmdEndRendering(cmd);
                    pass.Batches.Clear();
                    PointShadowFacesDrawn++;
                }
            }
            atlas.BeginRead(cmd);
        }
        _profiler.End(cmd, scope);
    }
}
