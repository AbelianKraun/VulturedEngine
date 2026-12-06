using System.Numerics;
using Xunit;

namespace Vultured.Tests;

public sealed class BakingTests
{
    [Fact]
    public void NavigationRoutesAroundBoxAndRaycastHitsItsBoundary()
    {
        var floor = Box(new(0, -0.5f, 0), new(10, 1, 10));
        var obstacle = Box(new(0, 1, 0), new(2, 2, 3));
        var mesh = NavMeshBaker.Bake(floor.Triangles().Concat(obstacle.Triangles()), new(0.25f, 0.25f, 1.6f, 0.3f));
        Vector3 start = new(-3, 0, 0.33f), end = new(3, 0, 0.33f);
        var path = mesh.FindPath(start, end);
        Assert.True(path.Length >= 4);
        Assert.Contains(mesh.Contours, contour => contour.Length > 4);
        Assert.Equal(start, path[0]);
        Assert.Equal(end, path[^1]);
        Assert.All(path.Zip(path.Skip(1)), pair =>
        {
            for (var i = 0; i <= 20; i++)
            {
                var point = Vector3.Lerp(pair.First, pair.Second, i / 20f);
                Assert.False(MathF.Abs(point.X) < 1.24f && MathF.Abs(point.Z) < 1.74f);
            }
        });
        Assert.True(mesh.Raycast(start, end, out var hit));
        Assert.InRange(hit.Position.X, -1.51f, -1.24f);
        Assert.False(mesh.Raycast(start, new(-3, 0, -3), out _));

        var scene = new Scene();
        scene.Navigation.Mesh = mesh;
        var node = scene.Root.Add(new Node());
        node.Transform.Position = start;
        var agent = scene.Navigation.AddAgent(node);
        agent.Speed = 2;
        agent.Destination = end;
        for (var frame = 0; frame < 600; frame++) scene.Navigation.Update(scene.Root, 1f / 60);
        Assert.Equal(end, node.Transform.Position);
        Assert.False(agent.HasPath);
    }

    [Fact]
    public void NavigationFiltersCeilingsSteepFacesAndUnreachableSteps()
    {
        var floor = Box(new(0, -0.5f, 0), new(12, 1, 8));
        var roof = Box(new(-2, 1.15f, 0), new(2, 0.3f, 2));
        var ledge = Box(new(2, 0.5f, 0), new(2, 1, 2));
        var mesh = NavMeshBaker.Bake(new[] { floor, roof, ledge }.SelectMany(g => g.Triangles()),
            new(0.25f, 0, 1.7f, 0.25f));
        Assert.False(mesh.SampleNearest(new(-2, 0, 0), 0.05f, out _));
        Assert.True(mesh.SampleNearest(new(-2, 1.3f, 0), 0.05f, out _));
        Assert.Empty(mesh.FindPath(new(0, 0, 0), new(2, 1, 0), 0.1f));
        BakeTriangle steep = new(new(0, 0, 0), new(0, 0, 2), new(0.5f, 2, 0));
        Assert.Empty(NavMeshBaker.Bake([steep], new(0.25f, 0, 1, 1, 40)).Polygons);
    }

    [Fact]
    public void FunnelKeepsStraightPathAndTurnsAtCorner()
    {
        Vector3 start = new(0, 0, 0), end = new(4, 0, 0);
        NavPortal[] straight = [new(new(1, 0, 1), new(1, 0, -1)), new(new(2, 0, 1), new(2, 0, -1))];
        Assert.Equal([start, end], NavMesh.PullString(start, end, straight));
        var corner = new Vector3(2, 0, 1);
        NavPortal[] turn = [straight[0], new(new(2, 0, 3), corner), new(new(3, 0, 3), new(3, 0, 1))];
        Assert.Contains(corner, NavMesh.PullString(start, new(4, 0, 1.5f), turn));
    }

    [Fact]
    public void PvsHidesOnlyWhenWholeCameraCellAndTargetAreCovered()
    {
        var wall = Box(new(0, 1.5f, 0), new(4, 3, 0.4f), occluder: true);
        var hidden = Box(new(0, 1.25f, -3), Vector3.One);
        var protrudes = Box(new(5.5f, 1.25f, -0.75f), new(2, 1, 1));
        var pvs = OcclusionBaker.Bake([wall, hidden, protrudes], new(0.5f));
        Assert.False(pvs.IsVisible(hidden.Id, new(0, 1.25f, 1)));
        Assert.True(pvs.IsVisible(protrudes.Id, new(0, 1.25f, 1)));
        Assert.True(pvs.IsVisible(hidden.Id, new(0, 1.25f, -2)));
        Assert.True(pvs.IsVisible(hidden.Id, new(0, 1.25f, 100)));
        Assert.False(OcclusionBaker.FullyOccluded(new(new(-5, 1, 1), new(1, 2, 2)),
            new(new(0, 1, -3), new(1, 2, -2)), new(new(-2, 0, -0.2f), new(2, 3, 0.2f))));
    }

    [Fact]
    public void PackerSeparatesChartsAndPreservesAuthoredUv1Islands()
    {
        var a = Box(Vector3.Zero, Vector3.One);
        var b = Quad();
        var layout = LightmapUvPacker.Pack([a, b], 128, 12);
        Assert.Equal(13, layout.Charts.Length);
        for (var i = 0; i < layout.Charts.Length; i++)
        {
            var chart = layout.Charts[i];
            Assert.InRange(chart.X + chart.Width, 0, 128);
            Assert.InRange(chart.Y + chart.Height, 0, 128);
            foreach (var other in layout.Charts.Take(i))
                Assert.True(chart.X >= other.X + other.Width || other.X >= chart.X + chart.Width ||
                    chart.Y >= other.Y + other.Height || other.Y >= chart.Y + chart.Height);
        }
        var uv = layout.Bindings[1].CornerUvs;
        Assert.Equal(uv[0], uv[3]);
        Assert.Equal(uv[2], uv[4]);
    }

    [Fact]
    public void LightmapBakeIsDeterministicAndStoresHdrDirectAndSky()
    {
        var geometry = new BakeGeometry([], [Quad()], Lighting.Default with
        {
            SunDirection = -Vector3.UnitY, SunColor = new(8),
        }, [], [], []);
        var settings = new LightmapBakeSettings(32, 8, 8);
        var first = LightmapBaker.Bake(geometry, settings);
        var second = LightmapBaker.Bake(geometry, settings);
        Assert.Equal(first.RgbaHalf, second.RgbaHalf);
        Assert.Equal(first.Bindings[0].CornerUvs, second.Bindings[0].CornerUvs);
        Assert.Contains(first.RgbaHalf, value => (float)BitConverter.UInt16BitsToHalf(value) > 8 / MathF.PI);
        var skyOnly = LightmapBaker.Bake(geometry with { Lighting = geometry.Lighting with { SunColor = Vector3.Zero } }, settings);
        Assert.Contains(skyOnly.RgbaHalf, value => (float)BitConverter.UInt16BitsToHalf(value) is > 0 and < 1);
        using var stream = new MemoryStream();
        BakeAssets.Write(stream, first);
        stream.Position = 0;
        var loaded = BakeAssets.ReadLightmaps(stream);
        Assert.Equal(first.RgbaHalf, loaded.RgbaHalf);
        Assert.Equal(first.Bindings[0].CornerUvs, loaded.Bindings[0].CornerUvs);
    }

    [Fact]
    public void ScriptChangesAgentAndBakeStateAndSceneSerializesSettings()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node());
        scene.Navigation.Mesh = NavMeshBaker.Bake(Quad(4).Triangles(), new(0.25f, 0, 1));
        var wall = Box(new(0, 1.5f, 0), new(4, 3, 0.4f), true);
        var target = Box(new(0, 1.25f, -3), Vector3.One);
        scene.Occlusion = OcclusionBaker.Bake([wall, target], new(0.5f));
        scene.Lightmaps = new(16, [], []);
        Assert.NotNull(scene.ActiveLightmaps);
        Assert.False(scene.ActiveOcclusion!.IsVisible(target.Id, new(0, 1.25f, 1)));

        var script = new SwitchBakes { Scene = scene, Node = node };
        script.Start();
        scene.Navigation.Update(scene.Root, 0.5f);
        Assert.InRange(node.Transform.Position.X, 0.47f, 0.53f);
        script.Reverse();
        scene.Navigation.Update(scene.Root, 0.5f);
        Assert.InRange(node.Transform.Position.X, -0.51f, -0.49f);
        Assert.Null(scene.ActiveLightmaps);
        Assert.Null(scene.ActiveOcclusion);
        Assert.True(scene.Baking.ShowNavigation);
        script.Stop();
        Assert.Null(scene.Navigation.GetAgent(node));

        scene.Baking = scene.Baking with { NavigationAsset = "example.navmesh", LightmapAsset = "example.lightmap" };
        node.Components = new() { BakeStatic = true, NavAgent = new(Vector3.One, 3) };
        var restored = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(scene.Baking, restored.Baking);
        Assert.Equal(node.Components, restored.Root.Children[0].Components);
    }

    [Fact]
    public void NavMeshAndPvsRoundTrip()
    {
        var mesh = NavMeshBaker.Bake(Quad().Triangles(), new(0.25f, 0, 1));
        using var stream = new MemoryStream();
        BakeAssets.Write(stream, mesh);
        stream.Position = 0;
        var loaded = BakeAssets.ReadNavigation(stream);
        Assert.Equal(mesh.Polygons.Length, loaded.Polygons.Length);
        Assert.Equal(mesh.FindPath(Vector3.Zero, Vector3.One), loaded.FindPath(Vector3.Zero, Vector3.One));

        var wall = Box(new(0, 1.5f, 0), new(4, 3, 0.4f), true);
        var target = Box(new(0, 1.25f, -3), Vector3.One);
        var pvs = OcclusionBaker.Bake([wall, target], new(0.5f));
        using var bytes = new MemoryStream();
        BakeAssets.Write(bytes, pvs);
        bytes.Position = 0;
        Assert.False(BakeAssets.ReadOcclusion(bytes).IsVisible(target.Id, new(0, 1.25f, 1)));
    }

    private sealed class SwitchBakes : Behaviour
    {
        public override void Start()
        {
            Scene.Baking = Scene.Baking with { OcclusionEnabled = false, LightmapsEnabled = false, ShowNavigation = true };
            var agent = Scene.Navigation.AddAgent(Node);
            agent.Speed = 1;
            agent.Destination = Vector3.UnitX;
        }

        public void Reverse()
        {
            var agent = Scene.Navigation.GetAgent(Node)!;
            agent.Destination = -Vector3.UnitX;
            agent.Speed = 2;
        }

        public override void Stop() => Scene.Navigation.RemoveAgent(Node);
    }

    private static BakeMesh Box(Vector3 center, Vector3 size, bool occluder = false)
    {
        var data = MeshData.Cube();
        return new(Guid.NewGuid(), Matrix4x4.CreateScale(size) * Matrix4x4.CreateTranslation(center),
            [.. data.Vertices], [.. data.Indices], null, new(0.7f), Vector3.Zero, occluder, BakeMesh.Hash(data));
    }

    private static BakeMesh Quad(float halfSize = 1)
    {
        Vertex[] vertices =
        [
            new(new(-halfSize, 0, -halfSize), Vector3.UnitY, default, default),
            new(new(-halfSize, 0, halfSize), Vector3.UnitY, default, default),
            new(new(halfSize, 0, halfSize), Vector3.UnitY, default, default),
            new(new(halfSize, 0, -halfSize), Vector3.UnitY, default, default),
        ];
        return new(Guid.NewGuid(), Matrix4x4.Identity, vertices, [0, 1, 2, 0, 2, 3],
            [new(0, 0), new(0, 1), new(1, 1), new(1, 0)], Vector3.One, Vector3.Zero, false, 0);
    }
}

