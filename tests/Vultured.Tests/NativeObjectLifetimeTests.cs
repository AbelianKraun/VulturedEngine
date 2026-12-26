using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>
/// Tests that read <see cref="PhysicsWorld.LiveNativeObjects"/>, a count for the whole process. They run alone, after every
/// other collection, so a physics world another test holds meanwhile cannot change the count.
/// </summary>
[Collection(ProcessMemoryCollection.Name)]
public class NativeObjectLifetimeTests
{
    [PhysXFact]
    public void Worlds_can_coexist_and_dispose_in_any_order()
    {
        var first = new PhysicsWorld();
        var second = new PhysicsWorld();
        first.CreateStatic(new ColliderShape.Sphere(1f), Vector3.Zero);
        first.Dispose();
        second.CreateDynamic(new ColliderShape.Sphere(1f), Vector3.Zero);
        second.Advance(0.1f);
        second.Dispose();
        second.Dispose();
        Assert.Equal(0, PhysicsWorld.LiveNativeObjects);
    }

    [PhysXFact]
    public void Destroyed_character_is_gone_and_the_world_still_disposes()
    {
        var before = PhysicsWorld.LiveNativeObjects;
        using (var world = new PhysicsWorld())
        {
            var first = world.CreateCharacter(footPosition: new Vector3(0, 1, 0));
            world.CreateCharacter(footPosition: new Vector3(3, 1, 0));
            first.Destroy();
            Assert.True(first.IsDestroyed);
            Assert.Throws<ObjectDisposedException>(() => first.Move(Vector3.Zero, 1f / 60f));
        }
        Assert.Equal(before, PhysicsWorld.LiveNativeObjects);
    }

    [PhysXFact]
    public void Nothing_native_outlives_the_shapes()
    {
        var before = PhysicsWorld.LiveNativeObjects;
        using (var world = new PhysicsWorld())
        {
            var materials = world.MaterialCount;
            var body = world.CreateCompound(default);
            for (var i = 0; i < 3; i++) body.AddCollider(new ColliderSettings { Name = $"{i}", Offset = new(i, 0, 0) });
            body.FindCollider("1")!.Destroy();
            Assert.Equal(materials + 2, world.MaterialCount);
            body.Destroy();
            Assert.Equal(materials, world.MaterialCount);
            Assert.Throws<ArgumentException>(() => world.CreateCompound(default).AddCollider(new ColliderSettings { Shape = BodyShape.None }));
            Assert.Throws<InvalidOperationException>(() => world.CreateCompound(default).AddCollider(new ColliderSettings { Shape = BodyShape.ConvexPieces }));
        }
        Assert.Equal(before, PhysicsWorld.LiveNativeObjects);
    }

    [PhysXFact]
    public void Destroying_joints_bodies_and_the_world_releases_every_native_object()
    {
        var before = PhysicsWorld.LiveNativeObjects;
        using (var world = new PhysicsWorld())
        {
            var a = PhysicsJointTests.Ball(world, new Vector3(0, 5, 0));
            var b = PhysicsJointTests.Ball(world, new Vector3(1, 5, 0));
            var c = PhysicsJointTests.Ball(world, new Vector3(2, 5, 0));
            var frames = JointFrames.FromWorld(a, b, new Vector3(0.5f, 5, 0));
            var first = world.CreateFixedJoint(a, b, frames);
            world.CreateRevoluteJoint(b, c, JointFrames.FromWorld(b, c, new Vector3(1.5f, 5, 0), Vector3.UnitZ));
            world.CreateSphericalJoint(null, a, JointFrames.FromWorld(null, a, a.Position));
            var withCollider = a.AddCollider(new ColliderShape.Box(Vector3.One), new Vector3(0, 1, 0), isTrigger: true);
            PhysicsJointTests.Run(world, 0.2f);

            first.Destroy();
            Assert.True(first.IsDestroyed);
            Assert.Equal(2, world.Joints.Count);
            first.Destroy(); // idempotent

            b.Destroy(); // takes the revolute joint with it
            Assert.Single(world.Joints);
            Assert.True(b.IsDestroyed);
            withCollider.Destroy();
            PhysicsJointTests.Run(world, 0.2f);
        }
        Assert.Equal(before, PhysicsWorld.LiveNativeObjects);
    }
}
