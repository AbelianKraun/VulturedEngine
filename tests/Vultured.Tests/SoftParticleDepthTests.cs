using System.Numerics;

namespace Vultured.Tests;

public class SoftParticleDepthTests
{
    [Theory]
    [InlineData(0.25f)]
    [InlineData(1f)]
    [InlineData(10f)]
    [InlineData(80f)]
    public void Linear_depth_recovers_camera_space_distance(float distance)
    {
        var camera = new Camera { Position = Vector3.Zero, Near = 0.25f, Far = 80f };
        var clip = Vector4.Transform(new Vector4(0, 0, -distance, 1), camera.ViewProjection(1));
        var depth = SoftParticleDepth.Linearize(clip.Z / clip.W, camera.Near, camera.Far);
        Assert.Equal(distance, depth, 3);
    }

    [Theory]
    [InlineData(3f, 4f, 2f, 0f)]
    [InlineData(4f, 4f, 2f, 0f)]
    [InlineData(5f, 4f, 2f, 0.5f)]
    [InlineData(6f, 4f, 2f, 1f)]
    [InlineData(7f, 4f, 2f, 1f)]
    [InlineData(4f, 4f, 0f, 1f)]
    [InlineData(4f, 4f, -1f, 1f)]
    public void Fade_tracks_distance_from_geometry(float scene, float particle, float softness, float expected)
    {
        Assert.Equal(expected, SoftParticleDepth.Fade(scene, particle, softness));
    }
}
