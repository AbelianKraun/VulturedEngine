using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private RayTracingSettings RayTracing => _settings.RayTracing;
    private bool _rayShadows;
    private bool _rayReflections;
    private Vector4 _rayShadowLights;
    private DdgiPass? _ddgi;
    private RayMaterialTable? _rayMaterials;
    private bool _ddgiRecorded;
    private bool _drawProbeDebug;
    private Pipeline _probeDebugPipeline;
    public bool SupportsRayMaterials => _gd.SupportsRayMaterials;
    private bool UseDdgi => SupportsRayMaterials && RayTracing.DiffuseGlobalIllumination
        && RayTracing.Probes is { IsValid: true };
    private bool UseRayReflections => SupportsRayMaterials && RayTracing.Reflections && RayTracing.ReflectionRoughness > 0;

    private Vector4 SelectRayShadowLights(ReadOnlySpan<PointLight> points, ReadOnlySpan<SpotLight> spots, ReadOnlySpan<RectLight> rects, int lightCount)
    {
        var (pointCount, spotCount) = (points.Length, spots.Length);
        Span<float> indices = stackalloc float[3];
        indices.Fill(-1);
        var count = 0;
        // The rays meet every object, so a light that only some cast shadows from keeps its shadow map.
        // Lights that ask for shadows come first, then the remaining spot and area lights.
        foreach (var slot in _localShadows.Slots)
        {
            if (count == indices.Length) break;
            if (!slot.Active || slot.ShadowChannels != LightChannels.All) continue;
            var index = slot.LightIndex + slot.Kind switch
            {
                ShadowLightKind.Spot => pointCount,
                ShadowLightKind.Area => pointCount + spotCount,
                _ => 0,
            };
            if (index < lightCount) indices[count++] = index;
        }
        for (var index = pointCount; count < indices.Length && index < lightCount; index++)
            if (!indices[..count].Contains(index)
                && (index < pointCount + spotCount ? spots[index - pointCount].ShadowChannels : rects[index - pointCount - spotCount].ShadowChannels) == LightChannels.All)
                indices[count++] = index;
        return new Vector4(indices[0], indices[1], indices[2], count);
    }

    private void BindRayScreenFallbacks(DescriptorSet set)
    {
        WriteImage(set, 23, _whiteTexture.Sampler, _whiteTexture.View);
        WriteImage(set, 24, _whiteTexture.Sampler, _whiteTexture.View);
        WriteImage(set, 28, _whiteTexture.Sampler, _whiteTexture.View);
    }

    private void RecordRayGeometry(CommandBuffer cmd, ReadOnlySpan<RenderItem> items)
    {
        if (!UseRayGeometry)
        {
            _rayGeometry?.Dispose();
            _rayGeometry = null;
            return;
        }

        _rayGeometry ??= new RayGeometry(_gd);
        _rayGeometry.Record(cmd, _frameIndex, items, _skinning, UseDdgi || UseRayReflections ? RayMaterials : null, Now, _profiler);
    }

    private RayMaterialTable RayMaterials => _rayMaterials ??= new RayMaterialTable(_gd, _whiteTexture);

    private void PrepareDdgi(DescriptorSet frameSet, ref FrameUniforms uniforms, bool allLayers = true)
    {
        _drawProbeDebug = false;
        if (!UseDdgi)
        {
            _ddgi?.Dispose();
            _ddgi = null;
        }
        if (allLayers && UseDdgi && RayTracing.Probes is { } grid)
        {
            if (_ddgi?.Grid != grid)
            {
                _ddgi?.Dispose();
                _ddgi = new DdgiPass(_gd, _frameLayout, RayMaterials.Layout, in grid);
            }
            var atlas = _ddgi.Output(_frameIndex);
            WriteImage(frameSet, 25, _ibl.Sampler, atlas.Irradiance.View);
            WriteImage(frameSet, 26, _ibl.Sampler, atlas.Distance.View);
            WriteImage(frameSet, 27, _sceneDepthSampler, atlas.State.View);
            uniforms.RayEffects.Y = 1;
            _drawProbeDebug = RayTracing.DebugProbes;
            uniforms.ProbeOriginSpacing = new Vector4(grid.Origin, grid.Spacing);
            uniforms.ProbeCountsDistance = new Vector4(grid.X, grid.Y, grid.Z, grid.RayDistance);
        }
        else
        {
            for (uint binding = 25; binding <= 27; binding++)
                WriteImage(frameSet, binding, _whiteTexture.Sampler, _whiteTexture.View);
        }
    }

    private void RecordDdgi(CommandBuffer cmd, DescriptorSet frameSet, bool enabled)
    {
        if (!enabled || _ddgiRecorded) return;
        _ddgi!.Record(cmd, _frameIndex, frameSet, _rayGeometry!.Top(_frameIndex),
            RayMaterials.Set(_frameIndex), _sceneDepthSampler, RayTracing, _profiler);
        _ddgiRecorded = true;
    }

    private void RecordProbeDebug(CommandBuffer cmd, DescriptorSet frameSet)
    {
        if (!_drawProbeDebug || _ddgi is not { } probes) return;
        if (_probeDebugPipeline.Handle == 0)
            _probeDebugPipeline = PipelineFactory.Create(_gd, _pipelineLayout, new PipelineOptions(
                "probe_debug.vert", "debug_line.frag", VertexInput.None, RenderTarget.HdrFormat, _samples,
                CompareOp.LessOrEqual, DepthWrite: false, Topology: PrimitiveTopology.LineList), "DDGI probe debug");
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _probeDebugPipeline);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in frameSet, 0, null);
        _vk.CmdDraw(cmd, 6, (uint)probes.Grid.Count, 0, 0);
    }

    private void ReleaseRayResources()
    {
        _rayGeometry?.Dispose();
        _rayGeometry = null;
        _ddgi?.Dispose();
        _ddgi = null;
        _rayMaterials?.Dispose();
        _rayMaterials = null;
    }
}
