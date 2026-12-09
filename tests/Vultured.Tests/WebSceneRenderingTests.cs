using System.Numerics;

namespace Vultured.Tests;

public sealed class WebSceneRenderingTests
{
    [Theory]
    [InlineData(ProjectionMode.Perspective)]
    [InlineData(ProjectionMode.Orthographic)]
    public void WebProjectionKeepsYUpAndZeroToOneDepth(ProjectionMode projection)
    {
        var camera = new Camera { Position = Vector3.Zero, Near = 0.1f, Far = 20, Projection = projection };
        var matrix = WebSceneRendering.ViewProjection(camera, 1.5f);
        var near = Vector4.Transform(new Vector4(0, 0, -camera.Near, 1), matrix);
        var far = Vector4.Transform(new Vector4(0, 0, -camera.Far, 1), matrix);
        var above = Vector4.Transform(new Vector4(0, 1, -3, 1), matrix);
        Assert.InRange(near.Z / near.W, -1e-6f, 1e-6f);
        Assert.InRange(far.Z / far.W, 1 - 1e-6f, 1 + 1e-6f);
        Assert.True(above.Y / above.W > 0);
    }

    [Fact]
    public void WebNormalStaysPerpendicularUnderMirroredNonUniformScale()
    {
        var world = Matrix4x4.CreateScale(-2, 0.5f, 3) * Matrix4x4.CreateRotationY(0.7f)
            * Matrix4x4.CreateTranslation(3, -1, 4);
        var tangent = Vector3.TransformNormal(new Vector3(1, 1, 0), world);
        var normal = Vector3.TransformNormal(new Vector3(-1, 1, 0), NormalMatrix.Compute(world));
        Assert.InRange(Vector3.Dot(tangent, normal), -1e-6f, 1e-6f);
        Assert.True(world.GetDeterminant() < 0);
    }

    [Fact]
    public void CompiledBehaviourChangesTheLiveWebFrame()
    {
        var scene = new Scene();
        scene.CreateCamera("Main Camera", Vector3.Zero, -Vector3.UnitZ, new CameraSettings { Main = true });
        var lamp = scene.CreatePointLight("Lamp", Vector3.Zero, new PointLightSettings());
        var parent = scene.Root.Add(new Node());
        parent.Transform.Scale = new(3, 1, 0.5f);
        var node = parent.Add(new Node { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" } } });
        node.Behaviours.Add(nameof(Move));
        using var scripts = ScriptSession.FromCompiled(scene, null!, null!, name =>
            name == nameof(Move) ? new Move() : throw new InvalidOperationException(name));
        scripts.Start();
        scripts.Update(new Time());

        var submitted = Assert.Single(WebSceneRendering.VisibleNodes(scene.Root), item => item.Components?.MeshRenderer?.Mesh is not null);
        Assert.Equal(new Vector3(3, 2, 1.5f), submitted.WorldMatrix.Translation);
        Assert.Equal(new Vector3(1f / 3, 1, 2), Vector3.TransformNormal(Vector3.One, NormalMatrix.Compute(submitted.WorldMatrix)));
        var lights = new LightGather();
        lights.Add(scene, sun: true);
        Assert.Equal(new Vector3(1, 2, 3), Assert.Single(lights.Points).Position);
        Assert.Equal(lamp.Transform.Position, lights.Points[0].Position);
        Assert.Equal(new Vector3(0, 2, 6), scene.MainCamera.Position);

        parent.Visible = false;
        Assert.DoesNotContain(node, WebSceneRendering.VisibleNodes(scene.Root));
    }

    [Theory]
    [InlineData(ProjectionMode.Perspective)]
    [InlineData(ProjectionMode.Orthographic)]
    public void ShadowProjectionContainsCameraFrustumWithinShadowDistance(ProjectionMode mode)
    {
        var camera = new Camera { Projection = mode, Position = new(3, 4, 6), Near = 0.1f, Far = 100 };
        camera.LookAt(Vector3.Zero);
        const float aspect = 16f / 9;
        var lighting = Lighting.Default with { ShadowDistance = 15 };
        var sun = WebSceneRendering.SunProjection(camera, aspect, lighting, -Vector3.UnitY, 1024);
        Assert.True(Matrix4x4.Invert(WebSceneRendering.ViewProjection(camera, aspect), out var inverse));
        foreach (var x in new[] { -1f, 1f })
        foreach (var y in new[] { -1f, 1f })
        {
            var a = Vector4.Transform(new Vector4(x, y, 0, 1), inverse);
            var b = Vector4.Transform(new Vector4(x, y, 1, 1), inverse);
            var near = a / a.W;
            var far = Vector4.Lerp(near, b / b.W, (lighting.ShadowDistance - camera.Near) / (camera.Far - camera.Near));
            foreach (var corner in new[] { near, far })
            {
                var clip = Vector4.Transform(corner, sun);
                Assert.InRange(clip.X, -1, 1);
                Assert.InRange(clip.Y, -1, 1);
                Assert.InRange(clip.Z, 0, 1);
            }
        }
        Assert.Equal(default, WebSceneRendering.SunProjection(camera, aspect, lighting with { ShadowDistance = 0 }, -Vector3.UnitY, 1024));
    }

    [Fact]
    public void PoseSkinsInTheAnimatorSpaceMovesTheSceneJointsAndResetsOnClipChange()
    {
        var model = SkinnedGltfFixture.Import();
        var group = ModelHierarchy.CreateHierarchy(model, "fixture");
        var joint = ModelHierarchy.Match(model, group)[model.Animations[0].Channels[0].TargetNode]!;
        var authored = joint.Transform.Rotation;
        var pose = new WebModelPose(model, group);
        var renderer = Assert.Single(pose.Skinned);
        Assert.StartsWith("glb:fixture#", renderer.Renderer.Components!.MeshRenderer!.Mesh);
        pose.Update(new() { ClipIndex = 0, Loop = false }, 0);
        var rest = pose.Palette(renderer.Skin);
        Assert.All(rest, matrix => Assert.Equal(Matrix4x4.Identity, matrix));
        pose.Update(new() { ClipIndex = 0, Loop = false }, 1);
        var bent = pose.Palette(renderer.Skin);
        Assert.NotEqual(rest[1], bent[1]);
        Assert.NotEqual(authored, joint.Transform.Rotation);
        var pivot = Vector3.Transform(Vector3.UnitY, bent[1]);
        Assert.InRange(Vector3.Distance(Vector3.UnitY, pivot), 0, 1e-5f);
        pose.Update(new() { ClipIndex = -1 }, 0);
        Assert.Equal(rest, pose.Palette(renderer.Skin));
        Assert.Equal(authored, joint.Transform.Rotation);
    }

    private sealed class Move : Behaviour
    {
        public override void Update(Time time)
        {
            Node.Transform.Position = new(1, 2, 3);
            Scene.MainCamera.Position = new(0, 2, 6);
            Scene.Root.Find("Lamp")!.Transform.Position = new(1, 2, 3);
        }
    }

}
