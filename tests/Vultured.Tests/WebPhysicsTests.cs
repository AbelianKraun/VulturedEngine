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

    private sealed class MeshScript(Action<Behaviour> start, Action<Behaviour> update) : Behaviour
    {
        public override void Start() => start(this);
        public override void Update(Time time) => update(this);
    }

    [Fact]
    public void ScriptMeshColliderKeepsItsTrianglesUntilRebuilt()
    {
        var scene = new Scene();
        var owned = new List<IDisposable>();
        var physics = new WebPhysics(() => [scene]);
        Mesh floor = null!;
        var script = new MeshScript(start: s =>
        {
            floor = s.App.CreateMesh(MeshData.Plane(1), MeshUsage.Dynamic);
            s.Node.AddMeshRenderer(floor, null);
            s.Node.Components = s.Node.Components! with { Body = new BodySettings { Shape = BodyShape.TriangleMesh } };
        }, update: _ => floor.SetGeometry([.. MeshData.Plane(10).Vertices], [.. MeshData.Plane(10).Indices]))
        {
            App = RuntimeMeshTests.Services(scene, owned), Scene = scene, Node = scene.Root.Add(new Node("Floor")),
        };
        script.Start();
        var down = new Ray(new(3, 5, 0), -Vector3.UnitY);

        // The collider takes the triangles the node draws: a 1 m plane, which the ray beside it misses.
        Assert.Null(physics.Raycast(down));
        Assert.NotNull(physics.Raycast(new Ray(new(0.2f, 5, 0), -Vector3.UnitY)));
        script.Update(new Time());
        Assert.Equal(10, floor.LocalBox.Size.X, 4);
        Assert.Null(physics.Raycast(down)); // the collider waits for the rebuild, as on desktop

        Assert.True(physics.RebuildMeshCollider(script.Node));
        var hit = Assert.IsType<WebRaycastHit>(physics.Raycast(down));
        Assert.Same(script.Node, hit.Node);
        Assert.Equal(5, hit.Distance, 4);
        var character = scene.Root.Add(new Node { Components = new() { Character = new() } });
        character.Transform.Position = new(3, 1, 0);
        var controller = new WebCharacter(character, physics);
        for (var frame = 0; frame < 60; frame++) controller.Move(Vector3.Zero, 1f / 60);
        Assert.True(controller.Grounded, "The character stands on the rebuilt triangles.");
        Assert.Equal(0, character.Transform.Position.Y, 3);

        script.Node.MeshRenderer!.Mesh = null;
        Assert.False(physics.RebuildMeshCollider(script.Node));
        Assert.Null(physics.Raycast(down));
    }

    [Fact]
    public void A_character_stands_on_the_terrain_and_falls_into_a_hole()
    {
        var scene = new Scene();
        var field = new Heightfield([.. Enumerable.Range(0, 33 * 33).Select(i => i % 33 * 0.2f)], 33, 1, new(-16));
        var physics = new WebPhysics(() => [scene]) { Terrain = () => new(scene.Root, field, (x, _) => x > 0 ? "Stone" : null), Surfaces = { Resolve = _ => new SurfaceType { Tag = "Hard" } } };
        var down = new Ray(new(2, 10, 0), -Vector3.UnitY);
        var hit = Assert.IsType<WebRaycastHit>(physics.Raycast(down));
        Assert.Same(scene.Root, hit.Node);
        Assert.Equal(3.6f, hit.Point.Y, 3);
        Assert.Equal("Hard", hit.Surface?.Tag);
        Assert.Null(physics.Raycast(down, layers: 2));
        Assert.Empty(physics.OverlapSphere(hit.Point, 1)); // Its node is the whole scene, which a script must not take for a thing it hit.

        var player = scene.Root.Add(new Node { Components = new() { Character = new() } });
        player.Transform.Position = new(-4, 6, 0);
        var controller = new WebCharacter(player, physics);
        for (var frame = 0; frame < 120; frame++) controller.Move(Vector3.UnitX * 3, 1f / 60);
        Assert.True(controller.Grounded);
        Assert.InRange(player.Transform.Position.X, 1, 2.1f);
        Assert.Equal(field.GetHeight(player.Transform.Position.X, 0), player.Transform.Position.Y, 0.1f);

        field.Holes.Cut(new(player.Transform.Position.X, 0), 2);
        Assert.Null(physics.Raycast(down));
        for (var frame = 0; frame < 60; frame++) controller.Move(Vector3.Zero, 1f / 60);
        Assert.False(controller.Grounded);
        Assert.True(player.Transform.Position.Y < 0);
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
