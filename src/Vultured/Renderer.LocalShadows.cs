using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    /// <summary>Maximum point lights that can cast shadows at once.</summary>
    public const int MaxShadowedPointLights = LocalShadowMath.PointCapacity;

    /// <summary>Maximum spot and area lights that can cast shadows at once.</summary>
    public const int MaxShadowedSpotLights = LocalShadowMath.ConeCapacity;

    public int ShadowedPointLights => _localShadows.Points;
    public int PointShadowFacesDrawn { get; private set; }

    /// <summary>Spot and area lights with a shadow map in the last frame.</summary>
    public int ShadowedSpotLights => _localShadows.Cones;

    /// <summary>Spot and area shadow maps drawn in the last frame. Unchanged maps are kept and not counted.</summary>
    public int SpotShadowMapsDrawn { get; private set; }

    private const int LocalShadowPass = ShadowCascades.Count + MaxVisibleProjectors;
    private const uint LocalShadowBinding = 29;
    private const uint LocalShadowDepthBinding = 39;
    private const uint LightProfileBinding = 41;
    private uint _sunShadowChannels = LightChannels.All;

    /// <summary>Layout of ShadowTile in common.glsl (std140).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuShadowTile
    {
        public Matrix4x4 ViewProjection;
        /// <summary>Corner (xy) and size (z) in atlas UVs, and the layer (w).</summary>
        public Vector4 Rect;
    }

    [InlineArray(LocalShadowPlanner.TileCount)]
    internal struct GpuShadowTileArray
    {
        private GpuShadowTile _first;
    }

    [InlineArray(LocalShadowPlanner.SlotCount)]
    internal struct GpuShadowArray
    {
        private LocalShadowPlanner.GpuShadow _first;
    }

    private sealed class LocalShadowDraw
    {
        public Frustum View;
        public readonly List<RenderItem> Casters = [];
        public readonly List<DrawBatch<RenderItem>> Batches = [];
    }

    private readonly LocalShadowPlanner _localShadows = new();
    private readonly LocalShadowDraw[] _localShadowPasses =
        [.. Enumerable.Range(0, LocalShadowPlanner.TileCount).Select(_ => new LocalShadowDraw())];
    private readonly List<(RenderItem Item, BoundingSphere Bounds)> _shadowCandidates = [];
    private readonly List<ShadowCaster> _shadowStamps = [];
    private readonly List<(RenderItem Item, BoundingSphere Bounds)> _nearbyShadowCasters = [];
    private RenderTarget? _localShadowAtlas;

    private bool HasLocalShadows => _localShadows.Points + _localShadows.Cones > 0;

    private void PlanLocalShadows(ReadOnlySpan<PointLight> points, ReadOnlySpan<SpotLight> spots,
        ReadOnlySpan<RectLight> rects, Vector3 eye)
    {
        _localShadows.Plan(points, spots, rects, eye, _settings);
        // Two layers at least: a single one would get a 2D view, and the shaders sample an array.
        var layers = (uint)Math.Max(2, _localShadows.LayersUsed);
        if (!HasLocalShadows || (_localShadowAtlas is { } atlas && atlas.LayerViews.Length >= layers)) return;
        if (_localShadowAtlas is { } small) _gd.DeferDestroy(small.Dispose);
        _localShadowAtlas = RenderTarget.ShadowMap(_gd, ShadowAtlas.LayerSize, layers, "Local shadow atlas");
        _localShadows.Invalidate();
    }

    private void ReleaseLocalShadows()
    {
        _localShadows.Clear();
        _localShadowAtlas?.Dispose();
        _localShadowAtlas = null;
    }

    private void WriteLocalShadowAtlas(DescriptorSet set)
    {
        // The buffer changes when a light brings in a new profile, so it is bound again with the view's lights.
        WriteStorageBuffer(set, LightProfileBinding, _lightImages.Profiles);
        // The cascades provide a valid array view for frames with no local shadows.
        // A quality tier can replace the cascades' map, which also stands in for the projectors' until they have one.
        WriteImage(set, 1, _shadowSampler, _shadowMap.View);
        WriteImage(set, ProjectorShadowBinding, _shadowSampler, _shadowMap.View);
        var view = HasLocalShadows ? _localShadowAtlas!.View : _shadowMap.View;
        WriteImage(set, LocalShadowBinding, _shadowSampler, view);
        WriteImage(set, LocalShadowDepthBinding, _sceneDepthSampler, view);
    }

    private void PrepareLocalShadows(ref FrameUniforms uniforms, DescriptorSet set, ReadOnlySpan<RenderItem> items,
        bool terrainVisible)
    {
        WriteLocalShadowAtlas(set);
        if (!HasLocalShadows) return;

        uniforms.SoftShadows = _settings.SoftShadowQuality switch
        {
            SoftShadowQuality.Low => new Vector4(8, 16, 0, 0),
            SoftShadowQuality.High => new Vector4(32, 64, 0, 0),
            _ => new Vector4(16, 32, 0, 0),
        };
        _shadowCandidates.Clear();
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
            _shadowCandidates.Add((item.Shadow, bounds));
        }

        for (var slotIndex = 0; slotIndex < _localShadows.Slots.Length; slotIndex++)
        {
            var slot = _localShadows.Slots[slotIndex];
            if (!slot.Active) continue;
            uniforms.LocalShadows[slotIndex] = slot.Gpu;
            var cone = slot.TileCount == 1 ? new Frustum(slot.Views[0]) : (Frustum?)null;
            for (var i = 0; i < slot.TileCount; i++)
            {
                var tile = slot.Tiles[i];
                uniforms.ShadowTiles[slot.FirstTile + i] = new GpuShadowTile
                {
                    ViewProjection = slot.Views[i],
                    Rect = new Vector4(tile.X, tile.Y, tile.Size, tile.Layer * (float)ShadowAtlas.LayerSize) / ShadowAtlas.LayerSize,
                };
            }

            _shadowStamps.Clear();
            _nearbyShadowCasters.Clear();
            var animatedShader = false;
            foreach (var (item, bounds) in _shadowCandidates)
            {
                if ((item.LightChannels & slot.ShadowChannels) == 0 || !LocalShadowMath.Intersects(slot.Position, slot.Range, in bounds)) continue;
                // What moves outside a spot's cone leaves its map as it is.
                if (cone is { } view && !view.Intersects(bounds)) continue;
                _nearbyShadowCasters.Add((item, bounds));
                var material = item.Material;
                var masked = material.AlphaMode == AlphaMode.Mask;
                var values = masked ? item.Values : default;
                var mask = masked ? item.Albedo : null;
                animatedShader |= material is CustomMaterial || mask is RenderTexture;
                var relief = EffectiveDisplacement(material);
                var heightMap = relief.W == 3 ? material.HeightMap : null;
                animatedShader |= heightMap is RenderTexture;
                _shadowStamps.Add(new ShadowCaster(item.Mesh, item.Transform, item.Mesh.VertexVersion,
                    item.Skin, item.Skin?.Version ?? 0, item.Morph, item.Morph?.Version ?? 0, mask, (mask as DynamicTexture)?.Version ?? 0,
                    masked ? values.BaseColor.W : 0, masked ? values.AlphaCutoff : 0,
                    heightMap, (heightMap as DynamicTexture)?.Version ?? 0, relief.W == 3 ? relief : default,
                    masked || relief.W == 3 ? item.Mapping(Now) : default, item.Lod));
            }

            slot.DrawTerrain = terrainVisible && (slot.ShadowChannels & TerrainLayerMask) != 0 && _terrain.IntersectsLocalShadow(slot.Position, slot.Range);
            slot.Dirty = slot.Cache.Update(new LocalShadowProjection(slot.Views[0], slot.Resolution),
                slot.DrawTerrain ? Terrain : null, CollectionsMarshal.AsSpan(_shadowStamps), animatedShader);
            if (!slot.Dirty) continue;

            for (var i = 0; i < slot.TileCount; i++)
            {
                var pass = _localShadowPasses[slot.FirstTile + i];
                pass.View = new Frustum(slot.Views[i]);
                foreach (var (item, bounds) in _nearbyShadowCasters)
                    if (pass.View.Intersects(bounds)) pass.Casters.Add(item);
            }
        }
        _shadowCandidates.Clear();
        _shadowStamps.Clear();
        _nearbyShadowCasters.Clear();
    }

    private void RecordLocalShadows(CommandBuffer cmd)
    {
        if (!HasLocalShadows) return;
        if (_localShadows.Slots.Any(static slot => slot.Dirty))
        {
            _localShadowAtlas!.BeginWrite(cmd, keepContents: true);
            RecordLocalShadows(cmd, "Point shadows", _localShadows.Slots.AsSpan(0, MaxShadowedPointLights));
            RecordLocalShadows(cmd, "Spot and area shadows", _localShadows.Slots.AsSpan(MaxShadowedPointLights));
            _localShadowAtlas.BeginRead(cmd);
        }
    }

    private void RecordLocalShadows(CommandBuffer cmd, string name, ReadOnlySpan<LocalShadowPlanner.Slot> slots)
    {
        var scope = _profiler.Begin(cmd, name);
        foreach (var slot in slots)
        {
            if (!slot.Dirty) continue;
            for (var i = 0; i < slot.TileCount; i++)
            {
                var pass = _localShadowPasses[slot.FirstTile + i];
                var projection = LocalShadowPass + slot.FirstTile + i;
                var tile = slot.Tiles[i];
                BeginShadowFace(cmd, _localShadowAtlas!.LayerViews[tile.Layer],
                    new Rect2D(new Offset2D(tile.X, tile.Y), new Extent2D((uint)tile.Size, (uint)tile.Size)));
                DrawMeshBatches(cmd, pass.Batches, MeshPass.Shadow, _shadowPipeline, projection);
                DrawMeshBatches(cmd, pass.Batches, MeshPass.ShadowMask, _shadowMaskPipeline, projection);
                if (slot.DrawTerrain) _terrain.RecordLocalShadow(cmd, projection, in pass.View);
                _vk.CmdEndRendering(cmd);
                pass.Batches.Clear();
                if (slot.Kind == ShadowLightKind.Point) PointShadowFacesDrawn++;
                else SpotShadowMapsDrawn++;
            }
        }
        _profiler.End(cmd, scope);
    }
}
