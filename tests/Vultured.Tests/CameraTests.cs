using System.Numerics;

namespace Vultured.Tests;

public class CameraTests
{
    private static Vector3 Project(Camera camera, Vector3 world)
    {
        var clip = Vector4.Transform(new Vector4(world, 1), camera.ViewProjection(aspectRatio: 16f / 9f));
        return new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
    }

    [Fact]
    public void Default_orientation_looks_down_negative_z()
    {
        var camera = new Camera();
        Assert.Equal(-Vector3.UnitZ, camera.Forward, VectorComparer.Instance);
        Assert.Equal(Vector3.UnitX, camera.Right, VectorComparer.Instance);
    }

    [Fact]
    public void LookAt_puts_the_target_in_the_centre_of_the_screen()
    {
        var camera = new Camera { Position = new Vector3(3, 2, 4) };
        var target = new Vector3(-1, 0.5f, 0);
        camera.LookAt(target);

        var ndc = Project(camera, target);
        Assert.Equal(0f, ndc.X, 4);
        Assert.Equal(0f, ndc.Y, 4);
        Assert.InRange(ndc.Z, 0f, 1f);
    }

    [Fact]
    public void Points_above_the_view_axis_land_in_the_upper_half_of_vulkan_clip_space()
    {
        var camera = new Camera { Position = new Vector3(0, 0, 5) };
        // Vulkan's Y axis points down, so "up" on screen is negative Y.
        Assert.True(Project(camera, new Vector3(0, 1, 0)).Y < 0);
        Assert.True(Project(camera, new Vector3(1, 0, 0)).X > 0);
    }

    [Fact]
    public void Depth_runs_from_zero_at_the_near_plane_to_one_at_the_far_plane()
    {
        var camera = new Camera { Position = Vector3.Zero, Near = 0.5f, Far = 50f };
        Assert.Equal(0f, Project(camera, new Vector3(0, 0, -0.5f)).Z, 4);
        Assert.Equal(1f, Project(camera, new Vector3(0, 0, -50f)).Z, 4);
    }

    [Fact]
    public void Pitch_is_clamped_short_of_straight_up()
    {
        var camera = new Camera { Pitch = 10f };
        Assert.True(camera.Pitch < MathF.PI / 2);
        Assert.True(camera.Forward.Y < 1f);
    }
}

internal sealed class VectorComparer : IEqualityComparer<Vector3>
{
    public static VectorComparer Instance { get; } = new();
    public bool Equals(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-4f;
    public int GetHashCode(Vector3 v) => 0;
}
