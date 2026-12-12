using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;
using Vultured.Physics;
using Vultured.Physics.Soft;
using Vultured.Ui;

namespace Vultured.Tests;

public sealed class AuthoredComponentTests
{
    [Fact]
    public void SettingsRoundTripAndCameraFollowsScriptedWorldPose()
    {
        var scene = new Scene();
        var camera = new CameraSettings { Projection = ProjectionMode.Orthographic, Viewport = new(0.5f, 0, 0.5f, 1) };
        var settings = new NodeComponents
        {
            Camera = camera, Animator = new AnimatorSettings { ClipIndex = 0, Speed = 0.5f },
            Cloth = new ClothSettings { Columns = 3, Rows = 4 }, SoftBody = new SoftBodySettings { Size = new(2, 1, 3) },
            Water = new WaterSettings { Shape = WaterShape.Circle, FlowRate = 1.5f }, Ripple = new RippleSettings { Interval = 0.2f },
            WorldText = new WorldTextSettings { Text = "A\nB", ShadowOffset = new(0.02f, 0.01f) },
        };
        scene.Root.Add(new Node("Camera") { Components = settings, Tag = "Overlay", LayerMask = 1u << 31 });
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        var node = Assert.Single(loaded.Root.Children);
        Assert.Equal(settings, node.Components);
        Assert.Equal("Overlay", node.Tag);
        Assert.Equal(1u << 31, node.LayerMask);
        var view = camera.CreateView();
        node.Transform.Position = new(1, 2, 3);
        node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        CameraSettings.Follow(view.Camera, node);
        Assert.Equal(node.Transform.Position, view.Camera.Position);
        Assert.True(Vector3.Distance(-Vector3.UnitX, view.Camera.Up) < 0.0001f);
        Assert.Equal(new Vector4(320, 0, 320, 480), view.Viewport.ToPixels(new Vector2(640, 480)));
        Assert.Throws<ArgumentOutOfRangeException>(() => (camera with { Viewport = new(0.9f, 0, 0.5f, 1) }).CreateView());
    }

    [Fact]
    public void BehaviourCreatesAndControlsAnimatorAndChangesPose()
    {
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Target"));
        var services = Services(scene);
        using var scripts = new ScriptSession(scene, null!, services, null);
        var script = scripts.Add(node, new AnimateScript());
        Assert.Equal(Vector3.UnitX, node.Transform.Position);
        Assert.Same(script.Animator, services.GetAnimator(node));
        Assert.True(scripts.Remove(script));
        Assert.Equal(Vector3.Zero, node.Transform.Position);
        Assert.Null(services.GetAnimator(node));
    }

    [Fact]
    public void BehaviourDrivesTheMeshRenderersAndAnimatorOfAnInstantiatedGltf()
    {
        var data = SkinnedGltfFixture.Import();
        var scene = new Scene();
        var group = scene.Root.Add(ModelHierarchy.CreateHierarchy(data, "ribbon.glb"));
        group.Components = new() { Animator = new AnimatorSettings { Asset = "ribbon.glb" } };
        var nodes = ModelHierarchy.Match(data, group);
        var skinned = nodes[Enumerable.Range(0, data.Nodes.Count).Single(id => data.Nodes[id].Skin >= 0)]!;
        var joint = nodes[data.Animations[0].Channels[0].TargetNode]!;
        var rest = joint.Transform.Rotation;
        var services = Services(scene);
        using var scripts = new ScriptSession(scene, null!, services, null);
        var script = scripts.Add(group, new GltfScript(data, skinned));

        Assert.Same(script.Animator, services.GetAnimator(group));
        Assert.NotNull(skinned.MeshRenderer!.Skin);
        Assert.Same(group, skinned.MeshRenderer.SkinSpace);
        Assert.NotEqual(rest, joint.Transform.Rotation);
        Assert.Equal("builtin:Default", skinned.Components!.MeshRenderer!.Material);
        Assert.Equal(0, group.Components.Animator.ClipIndex);

        Assert.True(scripts.Remove(script));
        Assert.Equal(rest, joint.Transform.Rotation);
        Assert.Null(skinned.MeshRenderer.Skin);
        Assert.Null(services.GetAnimator(group));
    }

    [Fact]
    public void BehaviourCanCheckCaptureModeAndRayMaterialSupportWithoutADesktop()
    {
        var scene = new Scene();
        scene.Rendering.RayTracing.Reflections = true;
        using var scripts = new ScriptSession(scene, null!, Services(scene), null);
        var script = scripts.Add(scene.Root, new PresentationCapabilitiesScript());
        Assert.False(script.IsDeterministic);
        Assert.False(scene.Rendering.RayTracing.Reflections);
    }

    [Fact]
    public void MeshWaterWithoutAMeshIsAPlanePlacedByTheNode()
    {
        var riverNode = new Node { Components = new() { Water = new WaterSettings { Shape = WaterShape.Mesh, Waves = WaterWaves.Flow, FlowRate = 2 } } };
        riverNode.Transform.Position = new(4, 2, 3);
        riverNode.Transform.Scale = new(6, 1, 2);
        var river = riverNode.Runtime.Water!;
        Assert.Equal(2, river.Settings.FlowRate);
        Assert.Equal(2, river.GetHeight(4, 3), 5);
        Assert.True(float.IsNaN(river.GetHeight(0, 0)));
        Assert.True(river.Splash(new Vector3(4.5f, 0, 3), 0.5f, 3));
        Assert.Single(river.PendingImpulses);
    }

    [Fact]
    public void ClothAndSoftBodyFactoriesDriveSimulation()
    {
        using var world = new SoftWorld();
        var node = new Node();
        node.Transform.Position = new(0, 4, 0);
        var cloth = world.Add(new ClothSettings { Columns = 3, Rows = 3, Pin = ClothPin.FirstRow }.Create(node));
        var jelly = world.Add(new SoftBodySettings().Create(node));
        var pinned = cloth.Positions[0];
        var dynamic = cloth.Positions[^1];
        var top = jelly.Positions[0].Y;
        world.Step(1f / 30);
        Assert.Equal(pinned, cloth.Positions[0]);
        Assert.True(cloth.Positions[^1].Y < dynamic.Y);
        Assert.True(jelly.Positions[0].Y < top);
        world.Remove(cloth);
        Assert.Same(jelly, Assert.Single(world.Objects));
    }

    [Fact]
    public void MatrixDefaultsAndPairEditsAreSymmetric()
    {
        var matrix = new CollisionMatrix();
        Assert.True(matrix.Allows(0, 31));
        matrix.Set(0, 31, false);
        Assert.False(matrix.Allows(31, 0));
        Assert.False(new CollisionMatrix(matrix.ToArray()).Allows(0, 31));
        var invalid = matrix.ToArray();
        invalid[0] = uint.MaxValue;
        Assert.Throws<ArgumentException>(() => new CollisionMatrix(invalid));
    }

    [PhysXFact]
    public void BehaviourCanRefilterExistingPairsAndLeaveQueryMasksIndependent()
    {
        using var world = new PhysicsWorld();
        var scene = new Scene();
        var floor = world.CreateStatic(new ColliderShape.Box(new Vector3(12, 1, 12)), new Vector3(0, -0.5f, 0));
        var ball = world.CreateDynamic(new ColliderShape.Sphere(0.5f), new Vector3(0, 2, 0));
        ball.Layer = 31;
        for (var i = 0; i < 100; i++) world.Advance(1f / 60);
        Assert.InRange(ball.Position.Y, 0.47f, 0.53f);
        using var scripts = new ScriptSession(scene, null!, Services(scene, world), null);
        scripts.Add(scene.Root, new MatrixScript());
        Assert.False(world.CanLayersCollide(31, 0));
        Assert.True(world.Raycast(new Ray(new Vector3(3, 5, 0), -Vector3.UnitY), 10, out var hit));
        Assert.Same(floor, hit.Body);
        for (var i = 0; i < 80; i++) world.Advance(1f / 60);
        Assert.True(ball.Position.Y < -1);
        world.SetLayerCollision(31, 0, true);
        ball.SetPose(new Vector3(0, 2, 0), Quaternion.Identity);
        ball.LinearVelocity = Vector3.Zero;
        for (var i = 0; i < 100; i++) world.Advance(1f / 60);
        Assert.InRange(ball.Position.Y, 0.47f, 0.53f);
    }

    [Fact]
    public void RuntimeWidgetLayoutUsesAuthoredAnchors()
    {
        var gui = new Gui(new MonospaceMetrics());
        var widgetNode = new Node("Panel");
        var settings = new UiWidgetSettings
        {
            Kind = WidgetKind.Panel, Width = 100, Height = 50, Horizontal = Align.End, Vertical = Align.Center,
            Margin = new Vector4(0, 0, 20, 0), Background = false,
        };
        var widget = SceneWidgets.Create(widgetNode, settings, _ => null);
        SceneWidgets.Attach(widgetNode, widget, gui.Root, new Dictionary<Node, Widget>());
        gui.Update(new GuiInput(), new Vector2(640, 480), 0);
        Assert.Equal(new Rect(520, 215, 100, 50), widget.Bounds);
        widget.HorizontalAlign = Align.Start;
        gui.Update(new GuiInput(), new Vector2(640, 480), 0);
        Assert.Equal(new Rect(0, 215, 100, 50), widget.Bounds);
    }

    /// <summary>
    /// The web sample's GUI station: Widget components built as both players build them, then changed by a script
    /// through <c>App.GetWidget</c>. The frosted panel asks for the blurred backdrop, the button counts a pointer click,
    /// and hiding the node hides its widgets.
    /// </summary>
    [Fact]
    public void ScriptDrivesComponentWidgetsThroughGetWidget()
    {
        var scene = new Scene();
        var panelNode = scene.Root.Add(new Node("GUI panel")
        {
            Components = new() { Widget = new() { Kind = WidgetKind.Panel, Width = 300, Horizontal = Align.End, Margin = new(0, 16, 16, 0) } },
        });
        var stackNode = panelNode.Add(new Node("GUI stack")
        {
            Components = new() { Widget = new() { Kind = WidgetKind.Stack, Horizontal = Align.Stretch, Margin = Vector4.Zero } },
        });
        var sliderNode = stackNode.Add(new Node("GUI slider")
        {
            Components = new() { Widget = new() { Kind = WidgetKind.Slider, Value = 0.5f, Horizontal = Align.Stretch, Margin = Vector4.Zero } },
        });
        var buttonNode = stackNode.Add(new Node("GUI button")
        {
            Components = new() { Widget = new() { Kind = WidgetKind.Button, Text = "Count", Horizontal = Align.Stretch, Margin = Vector4.Zero } },
        });
        var gui = new Gui(new MonospaceMetrics());
        var widgets = new Dictionary<Node, Widget>();
        foreach (var node in Scene.AuthoredNodes(scene.Root))
            if (node.Components?.Widget is { } settings) SceneWidgets.Attach(node, SceneWidgets.Create(node, settings, _ => null), gui.Root, widgets);
        var app = new AppServices(null!, scene, null!, () => null!, _ => null, _ => null, _ => null, _ => null,
            node => widgets.GetValueOrDefault(node), _ => { }, key => key, null!, null!, _ => null);
        var clicks = 0;
        using var session = new ScriptSession(scene, null!, app, null);
        session.Add(scene.Root, new WidgetScript(script =>
        {
            script.App.GetWidget<Panel>(panelNode)!.BackgroundBlur = true;
            script.App.GetWidget<Button>(buttonNode)!.Clicked += () => clicks++;
            script.App.GetWidget<Slider>(sliderNode)!.Value = 2;
            Assert.Null(script.App.GetWidget<Slider>(buttonNode));
        }));

        gui.Update(new GuiInput(), new Vector2(800, 600), 0);
        var panel = widgets[panelNode];
        Assert.Equal(new Rect(484, 16, 300, panel.Bounds.Height), panel.Bounds);
        Assert.Equal(1, ((Slider)widgets[sliderNode]).Value);
        var button = widgets[buttonNode].Bounds;
        gui.Update(new GuiInput().Click(button.Position + button.Size / 2), new Vector2(800, 600), 0);
        Assert.Equal(1, clicks);
        Assert.True(gui.WantsPointer, "The pointer rests on the panel.");
        var canvas = new RecordingCanvas();
        gui.Draw(canvas);
        Assert.Equal([(panel.Bounds.Position, panel.Bounds.Size)], canvas.Backdrops);

        panelNode.Visible = false;
        foreach (var (node, widget) in widgets) widget.Visible = node.VisibleInHierarchy;
        gui.Update(new GuiInput(), new Vector2(800, 600), 0);
        canvas = new RecordingCanvas();
        gui.Draw(canvas);
        Assert.Empty(canvas.Backdrops);
        Assert.Equal(0, canvas.Rects);
    }

    private sealed class WidgetScript(Action<Behaviour> start) : Behaviour
    {
        public override void Start() => start(this);
    }

    [Fact]
    public void EditorCanPatchComponentsAndDuplicateInternalCameraAndRippleReferences()
    {
        var scene = new Scene();
        var assets = new ProjectAssets(".");
        var group = scene.Root.Add(new Node("Group"));
        var river = group.Add(new Node("River"));
        var emitter = group.Add(new Node("Ripple"));
        var monitor = group.Add(new Node("Monitor") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" } } });
        var camera = group.Add(new Node("Camera"));
        ComponentEditing.Find("water").Set(river, new JsonObject { ["flowRate"] = 2f }, assets);
        ComponentEditing.Find("ripple").Set(emitter, new JsonObject { ["waterNode"] = river.Id.ToString() }, assets);
        ComponentEditing.Find("camera").Set(camera, new JsonObject
        {
            ["outputWidth"] = 320, ["outputHeight"] = 200, ["monitorNode"] = monitor.Id.ToString(),
        }, assets);
        var copy = NodeClipboard.Duplicate(scene, group.Id);
        Assert.Equal(copy.Find("River")!.Id.ToString(), copy.Find("Ripple")!.Components!.Ripple!.WaterNode);
        Assert.Equal(copy.Find("Monitor")!.Id.ToString(), copy.Find("Camera")!.Components!.Camera!.MonitorNode);
        ComponentEditing.Find("ripple").Remove(emitter);
        Assert.Null(emitter.Components);
        Assert.NotNull(copy.Find("Ripple")!.Components!.Ripple);
    }

    [Fact]
    public void ProjectLayerMetadataRoundTripsWithTheCollisionMatrix()
    {
        var matrix = new CollisionMatrix();
        matrix.Set(0, 2, false);
        var settings = new ProjectLayers(["Default", "", "Water"], ["Player"], matrix.ToArray());
        var loaded = JsonSerializer.Deserialize<ProjectLayers>(JsonSerializer.Serialize(settings, Workspace.Json), Workspace.Json)!;
        loaded.Validate();
        Assert.Equal("Water", loaded.NameOf(2));
        Assert.Equal("Layer 1", loaded.NameOf(1));
        Assert.Equal("Player", Assert.Single(loaded.Tags));
        Assert.False(loaded.Matrix().Allows(0, 2));
        Assert.Throws<ArgumentException>(() => (loaded with { Tags = ["Player", "player"] }).Validate());
    }

    private static AppServices Services(Scene scene, PhysicsWorld? world = null) =>
        new(null!, scene, null!, () => world!, _ => null, _ => null, _ => null, _ => null, _ => null,
            _ => { }, key => key, null!, null!, _ => null);

    private sealed class MatrixScript : Behaviour
    {
        public override void Start() => App.Physics.SetLayerCollision(0, 31, false);
    }

    private sealed class PresentationCapabilitiesScript : Behaviour
    {
        public bool IsDeterministic { get; private set; } = true;

        public override void Start()
        {
            IsDeterministic = App.IsDeterministic;
            Scene.Rendering.RayTracing.Reflections = App.SupportsRayMaterials;
        }
    }

    /// <summary>Binds the glTF's Animator from its settings, plays a clip and repaints the skinned part.</summary>
    private sealed class GltfScript(ImportedModel data, Node part) : Behaviour
    {
        public Animator Animator { get; private set; } = null!;

        public override void Start()
        {
            var settings = Node.Components!.Animator! with { ClipIndex = 0 };
            Node.Components = Node.Components with { Animator = settings };
            Animator = settings.Create(ModelInstance.Bind(data, Node));
            App.SetAnimator(Node, Animator);
            Animator.Advance(0.5f);
            var renderer = App.GetMeshRenderer(part)!;
            renderer.Settings = renderer.Settings with { Material = "builtin:Default" };
        }

        public override void Stop()
        {
            Animator.Select(-1);
            Animator.Model.Unbind();
            App.SetAnimator(Node, null);
        }
    }

    private sealed class AnimateScript : Behaviour
    {
        public Animator Animator { get; private set; } = null!;

        public override void Start()
        {
            var clip = new AnimationClip("Move", [new VectorChannel(0, AnimationPath.Translation,
                AnimationInterpolation.Linear, [0, 2], [Vector3.Zero, 2 * Vector3.UnitX])]);
            var model = new ModelInstance(Node, [clip], new Dictionary<int, Node> { [0] = Node }, []);
            Animator = new AnimatorSettings { ClipIndex = 0 }.Create(model);
            App.SetAnimator(Node, Animator);
            Animator.Advance(1);
        }

        public override void Stop()
        {
            Animator.Select(-1);
            App.SetAnimator(Node, null);
        }
    }
}
