using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private RenderTarget? _cloudShadowTarget;
    private Pipeline _cloudShadowPipeline;
    private CloudShadowMap? _cloudShadow;
    private Lighting _cloudShadowLighting;
    private Vector3 _cloudShadowCenter;
    private bool _cloudShadowRecorded;

    private void BeginCloudShadows(in Lighting environment, Vector3 camera)
    {
        (_cloudShadow, _cloudShadowLighting, _cloudShadowCenter, _cloudShadowRecorded) = (null, environment, camera, false);
    }

    /// <summary>One map serves every view, mirror and probe of the frame.</summary>
    private void PrepareCloudShadows(ref FrameUniforms uniforms, DescriptorSet set)
    {
        _cloudShadow ??= _skybox is not null ? default(CloudShadowMap)
            : CloudShadowMap.Create(in _cloudShadowLighting, uniforms.CloudShape, uniforms.WeatherDrift.Z, -uniforms.SunDirection.AsVector3(),
                _weather is null ? 1 : _weatherState.SunIntensity, _cloudShadowCenter);
        (uniforms.CloudShadow, uniforms.CloudShadowSun) = _cloudShadow.Value;
        if (uniforms.CloudShadow.X > 0)
            _cloudShadowTarget ??= RenderTarget.SampledColor(_gd, new Extent2D(CloudShadowMap.Size, CloudShadowMap.Size), Format.R16Sfloat,
                "Cloud shadows", sampledInCompute: true);
        BindCloudShadows(set);
    }

    private void BindCloudShadows(DescriptorSet set)
    {
        if (_cloudShadow is { Map.X: > 0 }) WriteImage(set, 42, _cloudLinearSampler, _cloudShadowTarget!.View);
        else WriteImage(set, 42, _whiteTexture.Sampler, _whiteTexture.View);
    }

    /// <summary>Draws the map once a frame, with the frame set that is bound.</summary>
    private void RecordCloudShadows(CommandBuffer cmd)
    {
        if (_cloudShadowRecorded || _cloudShadow is not { Map.X: > 0 }) return;
        _cloudShadowRecorded = true;
        var target = _cloudShadowTarget!;
        if (_cloudShadowPipeline.Handle == 0)
            _cloudShadowPipeline = PipelineFactory.Create(_gd, _pipelineLayout,
                new PipelineOptions("fullscreen.vert", "cloud_shadow.frag", VertexInput.None, Format.R16Sfloat), "Cloud shadows");
        var scope = _profiler.Begin(cmd, "Cloud shadows");
        target.BeginWrite(cmd);
        SetViewport(cmd, target.Extent);
        var attachment = CloudAttachment(target);
        var rendering = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D(default, target.Extent),
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &attachment,
        };
        _vk.CmdBeginRendering(cmd, in rendering);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _cloudShadowPipeline);
        _vk.CmdDraw(cmd, 3, 1, 0, 0);
        _vk.CmdEndRendering(cmd);
        target.BeginRead(cmd);
        _profiler.End(cmd, scope);
    }

    private void DisposeCloudShadows()
    {
        _cloudShadowTarget?.Dispose();
        if (_cloudShadowPipeline.Handle != 0) _vk.DestroyPipeline(_gd.Device, _cloudShadowPipeline, null);
    }
}
