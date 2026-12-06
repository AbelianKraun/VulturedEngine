using System.Numerics;

namespace Vultured.Tests;

public sealed class MirrorTests
{
    [Fact]
    public void ReflectionIsAnInvolutionAndTheCaptureKeepsFrontFaceWinding()
    {
        var world = Matrix4x4.CreateScale(2, 1, 3) * Matrix4x4.CreateRotationZ(0.42f)
            * Matrix4x4.CreateTranslation(1, 2, -3);
        Assert.True(PlanarReflection.TryPlane(world, out var plane));
        var reflection = Matrix4x4.CreateReflection(plane);
        var point = world.Translation + 2 * plane.Normal + Vector3.TransformNormal(Vector3.UnitX, world);
        var reflected = Vector3.Transform(point, reflection);
        Close(-Plane.DotCoordinate(plane, point), Plane.DotCoordinate(plane, reflected));
        Close(0, Vector3.Distance(Vector3.Transform(reflected, reflection), point));
        Close(0, Vector3.Distance(Vector3.Transform(world.Translation, reflection), world.Translation));
        Close(-1, reflection.GetDeterminant());

        var source = new Camera { Position = point, Yaw = 0.13f, Pitch = -0.5f };
        var camera = PlanarReflection.Reflect(source, plane);
        Close(0, Vector3.Distance(reflected, camera.Position));
        Close(0, Vector3.Distance(Vector3.TransformNormal(source.Forward, reflection), camera.Forward));
        Close(0, Vector3.Distance(Vector3.TransformNormal(source.Up, reflection), camera.Up));
        Close(1, camera.ViewMatrix.GetDeterminant());
        var sourceClip = Vector4.Transform(new Vector4(world.Translation, 1), source.ViewProjection(1.6f));
        var mirrorClip = Vector4.Transform(new Vector4(world.Translation, 1), camera.ViewProjection(1.6f));
        Close(-sourceClip.X / sourceClip.W, mirrorClip.X / mirrorClip.W);
        Close(sourceClip.Y / sourceClip.W, mirrorClip.Y / mirrorClip.W);
    }

    [Theory]
    [InlineData(ProjectionMode.Perspective)]
    [InlineData(ProjectionMode.Orthographic)]
    public void ObliqueProjectionClipsAtVulkanNearAndPreservesProjectedXY(ProjectionMode mode)
    {
        var camera = new Camera { Projection = mode, Far = 30 };
        var projection = camera.ProjectionMatrix(1.7f);
        var plane = Plane.Normalize(new Plane(0.25f, -0.30f, -1, -3));
        Assert.True(PlanarReflection.TryOblique(projection, plane, out var oblique));
        var on = new Vector3(1, 2, 0.25f - 0.6f - 3);
        var clip = Vector4.Transform(new Vector4(on, 1), oblique);
        Close(0, clip.Z);
        var original = Vector4.Transform(new Vector4(on, 1), projection);
        Assert.Equal((original.X, original.Y, original.W), (clip.X, clip.Y, clip.W));
        Assert.True(Vector4.Transform(new Vector4(on - 0.1f * plane.Normal, 1), oblique).Z < 0);
        var kept = Vector4.Transform(new Vector4(on + 0.1f * plane.Normal, 1), oblique);
        Assert.InRange(kept.Z / kept.W, 0.00001f, 1);
        Assert.True(Matrix4x4.Invert(projection, out var inverse));
        var far = new Vector4[4];
        var index = 0;
        foreach (var x in new[] { -1, 1 })
        foreach (var y in new[] { -1, 1 })
        {
            var corner = Vector4.Transform(new Vector4(x, y, 1, 1), inverse);
            far[index++] = Vector4.Transform(corner, oblique);
        }
        Close(1, far.Max(corner => corner.Z / corner.W));
    }

    [Fact]
    public void ScreenAreaRejectsAnOffscreenQuadAndClipsAtTheViewportEdge()
    {
        var box = new Aabb(new(-0.5f, 0, -0.5f), new(0.5f, 0, 0.5f));
        var toClip = Matrix4x4.CreateRotationX(MathF.PI / 2) * Matrix4x4.CreateTranslation(0, 0, 0.5f);
        Close(0.25f, PlanarReflection.ScreenArea(box, toClip));
        Close(0.125f, PlanarReflection.ScreenArea(box, toClip * Matrix4x4.CreateTranslation(1, 0, 0)));
        Close(0, PlanarReflection.ScreenArea(box, toClip * Matrix4x4.CreateTranslation(2, 0, 0)));
    }

    [Fact]
    public void BudgetUsesAreaThenDistanceAndSkipsInvisibleOrThrottledMirrors()
    {
        PlanarReflection.Candidate[] candidates =
        [
            new(0, 0.2f, 1, true), new(1, 0.3f, 10, true), new(2, 0.3f, 5, true),
            new(3, 0.9f, 0.5f, false), new(4, 0, 0.5f, true), new(5, 0.3f, 5, true),
        ];
        Assert.Equal([2, 5, 1], PlanarReflection.Select(candidates, 3));
        Assert.Empty(PlanarReflection.Select(candidates, 0));
    }

    [Fact]
    public void BehaviourChangesTheMirrorSeenByTheRendererAndTheSceneRoundTrips()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Wall"));
        using var scripts = new ScriptSession(scene, null!, null!, null);
        var script = scripts.Add(node, new ChangeMirror());
        var item = new RenderItem(null!, null!, Matrix4x4.Identity) { MotionKey = node };
        Assert.Same(node, item.MirrorNode);
        scripts.Update(new Time());
        Assert.Equal(0.25f, item.MirrorNode!.Mirror!.ResolutionScale);
        Assert.Equal([0], PlanarReflection.Select([new(0, 0.4f, 3, item.MirrorNode is not null)], scene.MirrorBudget));
        var copy = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(1, copy.MirrorBudget);
        Assert.Equal(node.Mirror, copy.Root.Find("Wall")!.Mirror);
        script.Disable();
        Assert.Null(item.MirrorNode);
        scripts.Remove(script);
        Assert.Null(node.Mirror);
    }

    private static void Close(float expected, float actual) =>
        Assert.InRange(MathF.Abs(expected - actual), 0, 0.0001f);

    private sealed class ChangeMirror : Behaviour
    {
        public override void Start() => Node.Mirror = new MirrorPlane();

        public override void Update(Time time)
        {
            Node.Mirror = Node.Mirror! with { ResolutionScale = 0.25f };
            Scene.MirrorBudget = 1;
        }

        public void Disable() => Node.Mirror = Node.Mirror! with { Enabled = false };
        public override void Stop() => Node.Mirror = null;
    }
}
