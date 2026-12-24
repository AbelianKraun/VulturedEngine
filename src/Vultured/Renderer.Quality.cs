using Silk.NET.Vulkan;

namespace Vultured;

// What the player's quality tier changes beyond the scene settings it limits: the sizes of the picture, the sun's shadow
// map and the fog grid. A change of size waits for the frames in flight, like a resized window.
public sealed unsafe partial class Renderer
{
    private const int FullShadowMapSize = (int)ShadowMapSize;
    private Extent2D _pictureExtent;
    private FogDetail _fogDetail = FogDetail.Full;

    private QualityTier Tier => _settings.Tier;

    /// <summary>The size the 3D picture of the window is drawn at. The end of the post chain scales it to the window.</summary>
    public (int Width, int Height) PictureSize => ((int)_pictureExtent.Width, (int)_pictureExtent.Height);

    private void UseTier(Camera camera)
    {
        (_terrain.LodBias, _terrain.ShadowDistance) = (Tier.LodBias, Tier.ShadowDistance);
        var picture = Scaled(OutputExtent, camera);
        if (!picture.Equals(_pictureExtent))
        {
            _vk.DeviceWaitIdle(_gd.Device);
            _pictureExtent = picture;
            ResizePicture();
        }
        var side = (uint)Tier.SunShadowSize(FullShadowMapSize);
        if (side != _shadowMap.Extent.Width)
        {
            _vk.DeviceWaitIdle(_gd.Device);
            _shadowMap.Dispose();
            _shadowMap = RenderTarget.ShadowMap(_gd, side, ShadowCascades.Count);
        }
        if (Tier.Fog == _fogDetail) return;
        _vk.DeviceWaitIdle(_gd.Device);
        _fogDetail = Tier.Fog;
        _fog.Dispose();
        _fog = CreateFog();
        foreach (var targets in _viewTargets)
        {
            if (targets is null) continue;
            targets.Fog?.Dispose();
            targets.Fog = null;
        }
        foreach (var capture in _mirrors.Values)
        {
            capture.Fog?.Dispose();
            capture.Fog = null;
        }
        Fog.ResetHistory();
    }

    /// <summary>The size to draw a window area at. A pixel-perfect 2D camera counts its own pixels.</summary>
    private Extent2D Scaled(Extent2D area, Camera camera)
    {
        // A picture being taken has the detail it was asked for, whatever the tier draws the window at.
        if (camera.Flat?.Layout is not null || WindowShot is not null) return area;
        var (width, height) = Tier.PictureSize((int)area.Width, (int)area.Height);
        return new((uint)width, (uint)height);
    }

    private void ResizePicture()
    {
        DestroyCloudTargets();
        Fog.ResetHistory();
        DestroyRenderTargets();
        CreateRenderTargets();
        WriteSceneDepthDescriptors();
        CreateCloudTargets();
        _screenPasses?.Resize();
        _post.Resize(_pictureExtent);
    }
}
