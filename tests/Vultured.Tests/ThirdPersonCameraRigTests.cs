using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

public class ThirdPersonCameraRigTests
{
    [Fact]
    public void Orbits_with_yaw_pitch_and_a_camera_right_shoulder_offset()
    {
        var rig = new ThirdPersonCameraRig { Yaw = MathF.PI / 2, Pitch = MathF.PI / 6, Distance = 4, ShoulderOffset = 1 };
        var camera = new Camera();
        var pivot = new Vector3(1, 2, 3);
        rig.Update(camera, pivot, 0);
        Assert.Equal(1 - 2 * MathF.Sqrt(3), camera.Position.X, 0.001f);
        Assert.Equal(0, camera.Position.Y, 0.001f);
        Assert.Equal(4, camera.Position.Z, 0.001f);
    }

    [Fact]
    public void Follow_smoothing_is_frame_rate_independent_and_reset_snaps()
    {
        var first = new ThirdPersonCameraRig { FollowRate = 6, ReturnRate = 0 };
        var second = new ThirdPersonCameraRig { FollowRate = 6, ReturnRate = 0 };
        var cameraA = new Camera();
        var cameraB = new Camera();
        first.Update(cameraA, Vector3.Zero, 0);
        second.Update(cameraB, Vector3.Zero, 0);

        var target = new Vector3(5, 0, 0);
        first.Update(cameraA, target, 0.2f);
        second.Update(cameraB, target, 0.1f);
        second.Update(cameraB, target, 0.1f);
        Assert.InRange(Vector3.Distance(cameraA.Position, cameraB.Position), 0, 0.001f);
        Assert.InRange(cameraA.Position.X, 1, 5);

        first.Reset();
        first.Update(cameraA, target, 0);
        Assert.Equal(5 + first.ShoulderOffset, cameraA.Position.X, 0.001f);
    }
}

[Collection("Physics")]
public class ThirdPersonCameraCollisionTests
{
    [PhysXFact]
    public void Sphere_sweep_retracts_immediately_and_smoothly_extends_after_a_wall_is_removed()
    {
        using var world = new PhysicsWorld();
        var camera = new Camera();
        var rig = new ThirdPersonCameraRig { Distance = 5, CollisionRadius = 0.25f, ShoulderOffset = 0 };
        var pivot = new Vector3(0, 1.4f, 0);
        world.CreateCharacter(); // The controller's actor overlaps the pivot.
        var target = world.CreateStatic(new ColliderShape.Sphere(0.35f), pivot);
        rig.Update(camera, pivot, 0, world, target);
        Assert.Equal(5, camera.Position.Z, 0.001f);

        // The wall sits just to the side of the centre line, so a centre ray would miss it.
        var wall = world.CreateStatic(new ColliderShape.Box(new Vector3(0.5f, 3, 0.2f)), new Vector3(0.4f, 1.5f, 2));
        rig.Update(camera, pivot, 1f / 60f, world, target);
        Assert.InRange(camera.Position.Z, 1.5f, 1.8f);

        wall.Destroy();
        rig.Update(camera, pivot, 1f / 60f, world, target);
        Assert.InRange(camera.Position.Z, 1.8f, 3);
    }
}
