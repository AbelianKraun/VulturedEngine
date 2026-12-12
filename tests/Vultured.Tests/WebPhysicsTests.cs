using System.Numerics;

namespace Vultured.Tests;

public sealed class WebPhysicsTests
{
    [Theory]
    [InlineData(BodyShape.Box)]
    [InlineData(BodyShape.Sphere)]
    [InlineData(BodyShape.Capsule)]
    [InlineData(BodyShape.TriangleMesh)]
    public void RayAndOverlapFollowTransformedAuthoredCollider(BodyShape shape)
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node
        {
            Components = new() { MeshRenderer = new() { Mesh = "cube" }, Body = new() { Shape = shape, Offset = new(0, 0.2f, 0), Layer = 3 } },
        });
        node.Transform.Scale = new(-1, 2, 3);
        node.Transform.Position = new(1, 0, 2);
        var data = MeshData.Cube();
        var physics = new WebPhysics(() => [scene], _ => data);
        var ray = new Ray(new(1, 0.4f, 8), new(0, 0, -4));

        Assert.Null(physics.Raycast(ray, layers: 1u << 2));
        Assert.Null(physics.Raycast(ray, maxDistance: 4.49f));
        var hit = Assert.IsType<WebRaycastHit>(physics.Raycast(ray, layers: 1u << 3));
        Assert.Same(node, hit.Node);
        Assert.Equal(4.5f, hit.Distance, 4);
        Assert.InRange(Vector3.Distance(Vector3.UnitZ, hit.Normal), 0, 1e-5f);
        Assert.Equal(shape == BodyShape.TriangleMesh, hit.UV.HasValue);
        Assert.Same(node, Assert.Single(physics.OverlapSphere(hit.Point, 0.05f)));
        Assert.Empty(physics.OverlapSphere(hit.Point + Vector3.UnitZ * 0.5f, 0.05f));

        var config = node.Components!;
        node.Components = config with { Body = config.Body! with { IsTrigger = true } };
        Assert.Null(physics.Raycast(ray));
        Assert.NotNull(physics.Raycast(ray, includeTriggers: true));
        Assert.Empty(physics.OverlapSphere(hit.Point, 0.05f));
        scene.Root.Remove(node);
        Assert.Null(physics.Raycast(ray, includeTriggers: true));
    }

    [Fact]
    public void CharacterLandsAndStopsAtWallWithoutPhysX()
    {
        var scene = new Scene();
        var floor = scene.Root.Add(new Node
        {
            Components = new() { Body = new() { BoxSize = new(20, 1, 20), Offset = new(0, -0.5f, 0) } },
        });
        var wall = scene.Root.Add(new Node { Components = new() { Body = new() { BoxSize = new(1, 3, 4) } } });
        wall.Transform.Position = new(2, 1.5f, 0);
        var player = scene.Root.Add(new Node { Components = new() { Character = new() } });
        player.Transform.Position = new(0, 1, 0);
        var controller = new WebCharacter(player, new(() => [scene], _ => null));
        for (var frame = 0; frame < 60; frame++) controller.Move(Vector3.UnitX * 4, 1f / 60);
        Assert.True(controller.Grounded);
        Assert.InRange(player.Transform.Position.X, 1, 1.16f);
        Assert.Equal(0, player.Transform.Position.Y, 4);
        controller.Move(Vector3.Zero, 1f / 60, jump: true);
        Assert.False(controller.Grounded);
        Assert.True(player.Transform.Position.Y > 0);
        scene.Root.Remove(floor);
        scene.Root.Remove(wall);
        for (var frame = 0; frame < 60; frame++) controller.Move(Vector3.Zero, 1f / 60);
        Assert.True(player.Transform.Position.Y < 0);
    }

    [Fact]
    public void CharacterClimbsACurbWithinItsStepOffset()
    {
        var scene = new Scene();
        scene.Root.Add(new Node { Components = new() { Body = new() { BoxSize = new(20, 1, 20), Offset = new(0, -0.5f, 0) } } });
        var curb = scene.Root.Add(new Node { Components = new() { Body = new() { BoxSize = new(4, 0.15f, 4) } } });
        curb.Transform.Position = new(3, 0.075f, 0);
        var player = scene.Root.Add(new Node { Components = new() { Character = new() { Radius = 0.3f, StepOffset = 0.35f } } });
        var controller = new WebCharacter(player, new(() => [scene], _ => null));
        for (var frame = 0; frame < 60; frame++) controller.Move(Vector3.UnitX * 2.3f, 1f / 60);
        Assert.True(controller.Grounded);
        Assert.InRange(player.Transform.Position.X, 1.5f, 2.4f);
        Assert.Equal(0.15f, player.Transform.Position.Y, 3);

        player.Components = player.Components! with { Character = player.Components.Character! with { StepOffset = 0.1f } };
        var low = new WebCharacter(player, new(() => [scene], _ => null));
        player.Transform.Position = Vector3.Zero;
        for (var frame = 0; frame < 60; frame++) low.Move(Vector3.UnitX * 2.3f, 1f / 60);
        Assert.InRange(player.Transform.Position.X, 0.6f, 0.9f);
        Assert.InRange(player.Transform.Position.Y, 0, 0.1f);
    }

    [Fact]
    public void CrouchedCharacterCannotStandUnderALowCeilingUntilItWalksOut()
    {
        var scene = new Scene();
        scene.Root.Add(new Node { Components = new() { Body = new() { BoxSize = new(20, 1, 20), Offset = new(0, -0.5f, 0) } } });
        // The underside is at 1.3 m: above the default crouch of a 1.8 m capsule (1.14 m), below its standing height.
        var ceiling = scene.Root.Add(new Node { Components = new() { Body = new() } });
        ceiling.Transform.Position = new(0, 1.4f, 0);
        ceiling.Transform.Scale = new(2, 0.2f, 2);
        var player = scene.Root.Add(new Node { Components = new() { Character = new() } });
        var controller = new WebCharacter(player, new(() => [scene], _ => null));
        controller.Move(Vector3.Zero, 1f / 60);
        var foot = player.Transform.Position;

        controller.Crouch();
        Assert.True(controller.Crouching);
        Assert.Equal(1.14f, controller.Height, 4);
        Assert.False(controller.TryStand());
        Assert.True(controller.Crouching);
        Assert.Equal(foot, player.Transform.Position);

        for (var frame = 0; frame < 60; frame++) controller.Move(Vector3.UnitX * 3, 1f / 60);
        Assert.True(controller.Grounded);
        Assert.True(player.Transform.Position.X > 1.35f, $"The crouched capsule walks out from under the ceiling ({player.Transform.Position.X}).");
        Assert.True(controller.TryStand());
        Assert.False(controller.Crouching);
        Assert.Equal(1.8f, controller.Height);
        Assert.Equal(0, player.Transform.Position.Y, 4);

        // Standing, the same capsule cannot walk back under the ceiling; crouched, it can.
        for (var frame = 0; frame < 60; frame++) controller.Move(-Vector3.UnitX * 3, 1f / 60);
        Assert.True(player.Transform.Position.X > 1.3f, $"The standing capsule stops at the ceiling ({player.Transform.Position.X}).");
        controller.Crouch();
        for (var frame = 0; frame < 30; frame++) controller.Move(-Vector3.UnitX * 3, 1f / 60);
        Assert.True(player.Transform.Position.X < 0.5f);
    }
}
