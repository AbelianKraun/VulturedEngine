using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private const ShaderStageFlags FogLightStages = ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit;
    private readonly VolumetricFogPass _fog;

    private VolumetricFogSettings Fog => _settings.Fog;

    private System.Numerics.Vector4 PrepareFog(Camera camera, in FrameUniforms uniforms) =>
        _fog.Prepare(_frameIndex, Fog, in uniforms.ViewProjection, camera.Near, camera.Far, uniforms.CloudWind.Z, _weather?.Current);

    private VolumetricFogPass CreateFog()
    {
        var fog = new VolumetricFogPass(_gd, _frameLayout, FramesInFlight);
        foreach (var frame in _frames)
            WriteImage(frame.DescriptorSet, 19, fog.Sampler, fog.View);
        return fog;
    }
}
