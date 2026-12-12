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
    public void ScriptReplacesTheAnimatorAndTheSkinPaletteFollowsTheNewClipSettings()
    {
        var model = SkinnedGltfFixture.Import();
        var scene = new Scene();
        var group = scene.Root.Add(ModelHierarchy.CreateHierarchy(model, "fixture"));
        var nodes = ModelHierarchy.Match(model, group);
        var skinned = nodes[Enumerable.Range(0, model.Nodes.Count).Single(id => model.Nodes[id].Skin >= 0)]!;
        var joint = nodes[model.Animations[0].Channels[0].TargetNode]!;
        var authored = joint.Transform.Rotation;
        var services = new AppServices(null!, scene, null!, () => null!, _ => null, _ => null, _ => null, _ => null, _ => null,
            _ => { }, key => key, null!, null!, _ => null);
        var authoredAnimator = new AnimatorSettings { ClipIndex = -1 }.Create(ModelInstance.Bind(model, group));
        services.SetAnimator(group, authoredAnimator);
        var rest = skinned.MeshRenderer!.Skin!.JointMatrices.ToArray();
        Assert.All(rest, matrix => Assert.Equal(Matrix4x4.Identity, matrix));

        using var scripts = new ScriptSession(scene, null!, services, null);
        var script = scripts.Add(group, new ReplaceAnimator(model));
        var animator = services.GetAnimator(group)!;
        Assert.Same(script.Animator, animator);
        Assert.NotSame(authoredAnimator, animator);
        Assert.Equal((0, 0.25f, 2f, false), (animator.ClipIndex, animator.Position, animator.Speed, animator.Loop));
        Assert.Same(group, skinned.MeshRenderer.SkinSpace);

        // Half a second at speed 2 reaches the clip's end, where the tip joint bends about its pivot at Y = 1.
        animator.Advance(0.5f);
        Assert.Equal(1, animator.Position);
        var bent = skinned.MeshRenderer.Skin!.JointMatrices.ToArray();
        Assert.NotEqual(rest[1], bent[1]);
        Assert.NotEqual(authored, joint.Transform.Rotation);
        Assert.InRange(Vector3.Distance(Vector3.UnitY, Vector3.Transform(Vector3.UnitY, bent[1])), 0, 1e-5f);

        Assert.True(scripts.Remove(script));
        Assert.Null(services.GetAnimator(group));
        Assert.Equal(authored, joint.Transform.Rotation);
        Assert.Null(skinned.MeshRenderer.Skin);
    }

    /// <summary>Replaces the node's animator with one that starts the first clip a quarter in, at double speed, once.</summary>
    private sealed class ReplaceAnimator(ImportedModel model) : Behaviour
    {
        public Animator Animator { get; private set; } = null!;

        public override void Start()
        {
            App.GetAnimator(Node)?.Model.Unbind();
            Animator = new AnimatorSettings { ClipIndex = 0, StartTime = 0.25f, Speed = 2, Loop = false }
                .Create(ModelInstance.Bind(model, Node));
            App.SetAnimator(Node, Animator);
        }

        public override void Stop()
        {
            Animator.Select(-1);
            Animator.Model.Unbind();
            App.SetAnimator(Node, null);
        }
    }

    [Fact]
    public void ScriptAddsTargetViewsThatTheWebPlayerDrawsInDesktopOrder()
    {
        var scene = new Scene();
        scene.CreateCamera("Main Camera", Vector3.Zero, -Vector3.UnitZ, new CameraSettings { Main = true });
        var holder = scene.Root.Add(new Node());
        holder.Behaviours.Add(nameof(SecurityCameras));
        // A view texture needs a device on desktop; the web player's order only reads whether a view has one.
        var outputs = new[] { Output(), Output() };
        var script = new SecurityCameras(outputs);
        using var scripts = ScriptSession.FromCompiled(scene, null!, null!, name =>
            name == nameof(SecurityCameras) ? script : throw new InvalidOperationException(name));
        scripts.Start();
        scripts.Update(new Time());

        var ordered = new List<View>();
        WebSceneRendering.TargetViews(scene.Views, ordered);
        Assert.Equal([script.Minimap!, script.Monitor!], ordered);
        Assert.Same(outputs[1], ordered[0].Target);
        Assert.Equal(new Vector3(-5.5f, 4.2f, 4.5f), script.Monitor!.Camera.Position);

        // A view drawn into half its target: whole pixels, edges rounded as the desktop resolves them.
        script.Monitor.Viewport = new ViewportRect(0.5f, 0, 0.5f, 1);
        Assert.Equal((48, 0, 48, 54), script.Monitor.Viewport.PixelArea(96, 54));
        Assert.Equal((33, 18, 34, 18), new ViewportRect(1f / 3, 1f / 3, 1f / 3, 1f / 3).PixelArea(100, 54));

        scene.Views.Remove(script.Minimap!);
        WebSceneRendering.TargetViews(scene.Views, ordered);
        Assert.Equal([script.Monitor!], ordered);

        static ViewTexture Output() => (ViewTexture)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(ViewTexture));
    }

    [Theory]
    [InlineData(0, 0, 1, 1, 1280, 720)]
    [InlineData(0.5f, 0, 0.5f, 1, 333, 101)]
    [InlineData(0.1f, 0.25f, 0.3f, 0.5f, 97, 55)]
    public void ViewportPixelAreaMatchesTheDesktopResolve(float x, float y, float width, float height, int targetWidth, int targetHeight)
    {
        var viewport = new ViewportRect(x, y, width, height);
        var desktop = viewport.Resolve(new Silk.NET.Vulkan.Extent2D((uint)targetWidth, (uint)targetHeight));
        Assert.Equal(((int)desktop.Offset.X, (int)desktop.Offset.Y, (int)desktop.Extent.Width, (int)desktop.Extent.Height),
            viewport.PixelArea(targetWidth, targetHeight));
    }

    /// <summary>Adds a monitor view, a minimap view drawn first and a window view, then pans the monitor's camera.</summary>
    private sealed class SecurityCameras(ViewTexture[] outputs) : Behaviour
    {
        public View? Monitor { get; private set; }
        public View? Minimap { get; private set; }

        public override void Start()
        {
            Monitor = new View(new Camera()) { Target = outputs[0], Order = 2, LayerMask = 1 };
            Scene.Views.Add(Monitor);
            Scene.Views.Add(new View(new Camera()) { Order = -5 });
            Minimap = new View(new Camera { Projection = ProjectionMode.Orthographic }) { Target = outputs[1], Order = -1 };
            Scene.Views.Add(Minimap);
        }

        public override void Update(Time time)
        {
            Monitor!.Camera.Position = new(-5.5f, 4.2f, 4.5f);
            Monitor.Camera.LookAt(Vector3.Zero);
        }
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
