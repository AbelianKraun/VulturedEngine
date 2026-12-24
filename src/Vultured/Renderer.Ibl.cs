using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

// Image-based lighting: owns the IblMaps, the optional HDR skybox and their descriptors.
public sealed unsafe partial class Renderer
{
    private IblMaps _ibl = null!;
    private EnvironmentMap? _skybox;
    private DescriptorSet _skyboxSet; // Material-layout set; binding 0 holds the equirect image.
    private Pipeline _skyboxPipeline;
    /// <summary>The drawn scene's own settings, which <see cref="_settings"/> are what the player's quality leaves of.</summary>
    private SceneRendering? _sceneSettings;
    private readonly ulong[] _frameIblViews = new ulong[FramesInFlight];

    /// <summary>Takes the settings of the scene about to be drawn, and its <see cref="SceneRendering.Skybox"/>.</summary>
    private void UseSettings(SceneRendering settings)
    {
        _settings = Options.Reduce(settings);
        if (!ReferenceEquals(settings, _sceneSettings))
        {
            _sceneSettings = settings;
            // What the passes keep from frame to frame belongs to the previous scene.
            _fog.RestartHistory();
            _cloudHistory.Restart();
            ResetScreenSpaceHistory();
            // Otherwise the sky of the last scene would light this one until its maps are due, ten seconds under steady clouds.
            _ibl.Invalidate();
        }
        var value = settings.Skybox;
        if (ReferenceEquals(value, _skybox)) return;
        _vk.DeviceWaitIdle(_gd.Device); // The descriptor set below may be in use by frames in flight.
        _skybox = value;
        if (value is not null)
        {
            if (_skyboxSet.Handle == 0) _skyboxSet = AllocateSet(_materialLayout);
            WriteImage(_skyboxSet, 0, value.Sampler, value.View);
            if (_skyboxPipeline.Handle == 0)
                _skyboxPipeline = PipelineFactory.Create(_gd, _pipelineLayout, new PipelineOptions(
                    "sky.vert", "sky_hdr.frag", VertexInput.None, RenderTarget.HdrFormat, _samples, CompareOp.LessOrEqual));
        }
        _ibl.Invalidate();
    }

    private void CreateIbl()
    {
        _probeMaps = new ReflectionProbeMaps(_gd);
        _ibl = new IblMaps(_gd, _pipelineLayout, PushIblParameters, CreateConvolutionInput);
        foreach (var frame in _frames)
            WriteIblImages(frame.DescriptorSet, _ibl.PrefilteredView, _ibl.IrradianceView);
    }

    private void WriteIblImages(DescriptorSet set, ImageView prefiltered, ImageView irradiance)
    {
        WriteImage(set, 7, _ibl.Sampler, prefiltered);
        WriteImage(set, 8, _ibl.Sampler, irradiance);
        WriteImage(set, 9, _ibl.Sampler, _ibl.BrdfView);
        WriteImage(set, ReflectionProbeBinding, _ibl.Sampler, _probeMaps.View);
    }

    /// <summary>The IBL shaders read the cube face from the shadow cascade field and the roughness from surface.y.</summary>
    private DescriptorSet CreateConvolutionInput(Sampler sampler, ImageView view)
    {
        var set = AllocateSet(_materialLayout);
        WriteImage(set, 0, sampler, view);
        return set;
    }

    private void PushIblParameters(CommandBuffer cmd, int face, float roughness)
    {
        var constants = new ObjectConstants { Surface = new Vector4(0, roughness, 0, 0), ShadowCascade = face };
        _vk.CmdPushConstants(cmd, _pipelineLayout, AllStages, 0, BaseObjectPushBytes, &constants);
    }

    private void PrepareIbl(in FrameLighting lighting)
    {
        var parameters = _atmosphereParameters;
        IblMaps.AtmosphereSample? sample = parameters.View.Y > 0
            ? new(parameters.Sun.AsVector3(), parameters.Moon, parameters.View.X) : null;
        _ibl.Prepare(in lighting, sample, _skybox is null ? null : _skyboxSet, Now);
        var prefiltered = _ibl.PrefilteredView;
        if (_frameIblViews[_frameIndex] == prefiltered.Handle) return;

        // DrawFrame has already waited for this frame slot's previous descriptor users.
        var set = _frames[_frameIndex].DescriptorSet;
        WriteImage(set, 7, _ibl.Sampler, prefiltered);
        WriteImage(set, 8, _ibl.Sampler, _ibl.IrradianceView);
        _frameIblViews[_frameIndex] = prefiltered.Handle;
    }

    private void RecordIbl(CommandBuffer cmd)
    {
        _ibl.RecordBrdf(cmd, _needsSheen);
        _ibl.Record(cmd);
    }

    private void DrawSky(CommandBuffer cmd, bool filteredClouds)
    {
        var hdr = _skybox is not null;
        var set = hdr ? _skyboxSet : _cloudSets[_cloudWriteIndex ^ 1];
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 1, 1, in set, 0, null);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, hdr ? _skyboxPipeline : filteredClouds ? _skyPipeline : _viewSkyPipeline);
        _vk.CmdDraw(cmd, 3, 1, 0, 0);
    }

    private void DisposeIbl()
    {
        DisposeReflectionProbes();
        _ibl.Dispose();
        if (_skyboxPipeline.Handle != 0) _vk.DestroyPipeline(_gd.Device, _skyboxPipeline, null);
    }
}
