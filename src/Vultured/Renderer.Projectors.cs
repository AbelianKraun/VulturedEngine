using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

public readonly record struct ProjectorInstance(ProjectorProjection Optics, ProjectorSettings Settings, Texture? Image, uint LayerMask);

public sealed unsafe partial class Renderer
{
    public const int MaxVisibleProjectors = 4;
    private const uint ProjectorShadowSize = 512;
    private const uint ProjectorShadowBinding = 34;
    private const uint ProjectorImageBinding = 35;
    private const int ProjectorShadowPass = ShadowCascades.Count;

    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuProjector
    {
        public Matrix4x4 ViewProjection;
        public Vector4 PositionFar, ForwardOrthographic, ColorSoftness;
        public float Vignette;
        public uint ReceiveMask, CastShadows, VolumetricBeam;

        internal static GpuProjector Pack(in ProjectorInstance instance)
        {
            var settings = instance.Settings;
            return new GpuProjector
            {
                ViewProjection = instance.Optics.ViewProjection,
                PositionFar = new(instance.Optics.Position, settings.Far),
                ForwardOrthographic = new(instance.Optics.Forward, settings.Projection == ProjectionMode.Orthographic ? 1 : 0),
                ColorSoftness = new(Vector3.Max(settings.Color, Vector3.Zero) * settings.Intensity,
                    float.IsFinite(settings.EdgeSoftness) ? Math.Clamp(settings.EdgeSoftness, 0, 0.5f) : 0),
                Vignette = float.IsFinite(settings.Vignette) ? Math.Clamp(settings.Vignette, 0, 1) : 0,
                ReceiveMask = settings.ReceiveMask,
                CastShadows = settings.CastShadows ? 1u : 0u,
                VolumetricBeam = settings.VolumetricBeam ? 1u : 0u,
            };
        }
    }

    [InlineArray(MaxVisibleProjectors)]
    internal struct GpuProjectorArray
    {
        private GpuProjector _first;
    }

    private sealed class ProjectorShadow
    {
        public Frustum View;
        public readonly List<RenderItem> Casters = [];
        public readonly List<DrawBatch<RenderItem>> Batches = [];
    }

    private readonly List<ProjectorInstance> _projectorCandidates = [];
    private readonly ProjectorShadow[] _projectorShadows =
        [.. Enumerable.Range(0, MaxVisibleProjectors).Select(_ => new ProjectorShadow())];
    private readonly Texture?[] _projectorImages = new Texture?[MaxVisibleProjectors];

    private void BindProjectorFallbacks(DescriptorSet set)
    {
        WriteImage(set, ProjectorShadowBinding, _shadowSampler, _shadowMap.View);
        for (var i = 0u; i < MaxVisibleProjectors; i++)
            WriteImage(set, ProjectorImageBinding + i, _lightImages.Sampler, _whiteTexture.View);
    }

    private void ReleaseProjectorShadows()
    {
        _projectorCandidates.Clear();
        foreach (ref var frame in _frames.AsSpan())
        {
            frame.ProjectorAtlas?.Dispose();
            frame.ProjectorAtlas = null;
        }
    }

    private (int Visible, int ShadowMaps) PrepareProjectors(ref Frame frame, ref FrameUniforms uniforms,
        ReadOnlySpan<RenderItem> items, uint layers)
    {
        if (_projectorCandidates.Count == 0 && frame.ProjectorImages == 0) return default;
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var view = new Frustum(uniforms.ViewProjection);
        var fogEnabled = Fog.Enabled || _weatherState.FogDensity > 0;
        var count = 0;
        var shadowCount = 0;
        foreach (var candidate in _projectorCandidates)
        {
            if ((candidate.LayerMask & layers) == 0
                || ((candidate.Settings.ReceiveMask & layers) == 0 && !(fogEnabled && candidate.Settings.VolumetricBeam))
                || !float.IsFinite(candidate.Settings.Intensity) || !float.IsFinite(candidate.Settings.Color.LengthSquared())
                || (candidate.Image is { } image && !image.CanBind(_gd))
                || !view.Intersects(candidate.Optics.Bounds)) continue;
            uniforms.Projectors[count] = GpuProjector.Pack(in candidate);
            _projectorImages[count] = candidate.Image;
            if (candidate.Settings.CastShadows)
            {
                var pass = _projectorShadows[count];
                pass.View = new Frustum(candidate.Optics.ViewProjection);
                CollectProjectorCasters(pass, items);
                shadowCount++;
            }
            if (++count == MaxVisibleProjectors) break;
        }

        if (shadowCount > 0)
            frame.ProjectorAtlas ??= RenderTarget.ShadowMap(_gd, ProjectorShadowSize, MaxVisibleProjectors, "Projector shadow atlas");
        WriteImage(frame.DescriptorSet, ProjectorShadowBinding, _shadowSampler,
            shadowCount > 0 ? frame.ProjectorAtlas!.View : _shadowMap.View);
        for (var i = 0; i < Math.Max(count, frame.ProjectorImages); i++)
        {
            var source = i < count ? _projectorImages[i] ?? _whiteTexture : _whiteTexture;
            WriteImage(frame.DescriptorSet, ProjectorImageBinding + (uint)i, _lightImages.Sampler, source.View);
            _projectorImages[i] = null;
        }
        frame.ProjectorImages = count;
        uniforms.ProjectorView = new Vector4(count, BitConverter.UInt32BitsToSingle(TerrainLayerMask), 0, 0);
        if (count != 0) Timings.Lap("Projectors (CPU)", start);
        return (count, shadowCount);
    }

    private void CollectProjectorCasters(ProjectorShadow pass, ReadOnlySpan<RenderItem> items)
    {
        foreach (ref readonly var item in items)
        {
            if (item.Material.AlphaMode == AlphaMode.Blend
                || (UsesMaterialLayers(item.Material) && item.Material.Layers.Refracts)) continue;
            var bounds = item.WorldBounds;
            var relief = EffectiveDisplacement(item.Material);
            var padding = relief.W == 3 ? relief.X * Math.Max(relief.Y, 1 - relief.Y) : 0;
            if (item.Material is CustomMaterial custom) padding += Math.Max(0, custom.VertexBoundsPadding);
            if (pass.View.Intersects(bounds with { Radius = bounds.Radius + padding }))
                pass.Casters.Add(item.Shadow);
        }
    }

    private void RecordProjectorShadows(CommandBuffer cmd, in Frame frame, in FrameUniforms uniforms, bool terrainVisible)
    {
        if (Stats.ProjectorShadowMaps == 0) return;
        var scope = _profiler.Begin(cmd, "Projector shadows");
        var atlas = frame.ProjectorAtlas!;
        atlas.BeginWrite(cmd);
        for (var layer = 0; layer < (int)uniforms.ProjectorView.X; layer++)
        {
            if (uniforms.Projectors[layer].CastShadows == 0) continue;
            var pass = _projectorShadows[layer];
            var projection = ProjectorShadowPass + layer;
            BeginShadowFace(cmd, atlas.LayerViews[layer], new Rect2D(default, atlas.Extent));
            DrawMeshBatches(cmd, pass.Batches, MeshPass.Shadow, _shadowPipeline, projection);
            DrawMeshBatches(cmd, pass.Batches, MeshPass.ShadowMask, _shadowMaskPipeline, projection);
            if (terrainVisible) _terrain.RecordLocalShadow(cmd, projection, in pass.View);
            _vk.CmdEndRendering(cmd);
            pass.Batches.Clear();
        }
        atlas.BeginRead(cmd);
        _profiler.End(cmd, scope);
    }
}
