using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class AuthoredComponentsScene : DemoScene
{
    private SceneRuntime? _runtime;
    public override bool FreeCamera => Options.Frames is null;
    public override string Name => "authored-components";
    public override string Description => "Componenti serializzabili: camera su monitor, testo 3D, acqua corrente con increspature, stoffa e corpi deformabili.";

    protected override void OnLoad()
    {
        PlaceCamera(new(4.5f, 3.2f, 7.5f), new(0, 1.3f, 0.2f));
        AddGround(new(0.27f, 0.32f, 0.31f, 1), checkered: false);
        CreateNode("Ground collider", new(0, -0.52f, 0), new()
        {
            Body = new BodySettings { BoxSize = new(25, 1, 25) },
        });
        var sign = CreateNode("Title", new(0, 3.1f, -1.6f), new()
        {
            WorldText = new WorldTextSettings { Text = "COMPONENTI", Size = 0.4f, Alignment = TextAlign.Center },
        });
        var flow = Own(new Texture(Device, 2, 2,
            [125, 225, 0, 255, 139, 238, 0, 255, 130, 212, 0, 255, 111, 235, 0, 255], srgb: false));
        var river = CreateNode("River", new(0, 0.23f, 2.45f), new()
        {
            Water = new WaterSettings
            {
                Shape = WaterShape.Mesh, Waves = WaterWaves.Flow, FlowMap = "flow", NormalMap = "normal", Absorption = new(3.1f, 1.15f, 0.76f),
            },
        });
        river.Transform.Scale = new Vector3(8, 1, 2.5f);
        CreateNode("Ripple", new(0.3f, 0.02f, 2.35f), new()
        {
            Ripple = new RippleSettings { WaterNode = river.Id.ToString(), Radius = 0.65f, Interval = 0.75f, Strength = 3 },
        });
        var cloth = CreateNode("Flag", new(-2.2f, 2.55f, -0.8f), new()
        {
            Cloth = new ClothSettings { Width = 2.2f, Length = 1.15f, Pin = ClothPin.FirstRow, Color = new(0.95f, 0.36f, 0.13f, 1) },
        });
        cloth.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        Add("Flag rail", Shared.Cube, Paint(new(0.16f, 0.18f, 0.23f, 1)),
            new(-2.2f, 3.13f, -0.8f), new(2.4f, 0.055f, 0.055f));
        CreateNode("Jelly", new(0, 2.2f, -0.3f), new() { SoftBody = new SoftBodySettings() });

        var monitor = Add("Monitor", Shared.Cube, Paint(Vector4.One), new(2.2f, 1.45f, -1.2f), new(2, 1.2f, 0.1f));
        monitor.LayerMask = 2;
        CreateNode("Monitor camera", new(0, 1.35f, 4.6f), new()
        {
            Camera = new CameraSettings { LayerMask = 1, OutputWidth = 640, OutputHeight = 384, MonitorNode = monitor.Id.ToString() },
        });
        var ball = Add("Filtered ball", Shared.Sphere, Paint(new(1, 0.62f, 0.13f, 1)), new(0.9f, 2.7f, 0.8f), new(0.54f));
        ball.Tag = "Filtered";
        ball.Components = ball.Components! with { Body = new BodySettings { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Radius = 0.5f, Layer = 1 } };

        // The fixture as the editor instantiates a glTF: Mesh Renderers with glb: keys under a node whose Animator names the asset.
        var data = SkinnedGltfFixture.Import();
        var model = Own(Model.Create(Device, Renderer, data));
        var ribbon = Scene.Root.Add(ModelHierarchy.CreateHierarchy(data, "fixture"));
        ribbon.Name = "Animator";
        ribbon.Transform.Position = new(-1.3f, 0.02f, 0.1f);
        ribbon.Components = new() { Animator = new AnimatorSettings { Asset = "fixture", ClipIndex = 0 } };
        ResolveParts(ribbon, model);
        _runtime = new SceneRuntime(App, Scene, assets: new SceneRuntimeResources
        {
            ReadModel = key => key == "fixture" ? data : throw new FileNotFoundException(key),
            ResolveLinearTexture = key => key == "flow" ? flow : Shared.Bumps,
        });
        _runtime.App.AddBehaviour<ComponentControls>(sign);
    }

    private static void ResolveParts(Node node, Model model)
    {
        if (node.Components?.MeshRenderer?.Mesh is { } key && model.FindPart(key[(key.IndexOf('#') + 1)..])?.MeshRenderer is { } part)
        {
            node.MeshRenderer!.Mesh = part.Mesh;
            node.MeshRenderer.Material = part.Material;
        }
        foreach (var child in node.Children) ResolveParts(child, model);
    }

    private Node CreateNode(string name, Vector3 position, NodeComponents components)
    {
        var node = Scene.Root.Add(new Node(name) { Components = components });
        node.Transform.Position = position;
        return node;
    }

    public override void Update(float deltaSeconds)
    {
        _runtime!.Update(Time);
        DrawHint("C  Collisione del layer   R  Increspatura   V  Vento   P  Animazione");
    }

    protected override void OnUnload() => _runtime?.Dispose();
}

internal sealed class ComponentControls : KeyScript
{
    public override void Start()
    {
        App.SoftPhysics.Wind = new Vector3(0.7f, 0, 1.8f);
        // Simulated surfaces replace the mesh of the node's own Mesh Renderer instead of adding a child node.
        foreach (var (name, surface) in new[] { ("Flag", SimulatedSurface.Cloth), ("Jelly", SimulatedSurface.SoftBody) })
        {
            var node = Scene.Root.Find(name)!;
            if (App.GetMeshRenderer(node)?.DrivenBy != surface || node.Children.Count != 0)
                throw new InvalidOperationException($"'{name}' does not draw its {surface} through its own Mesh Renderer.");
        }
    }

    public override void Update(Vultured.Time time)
    {
        if (Pressed(Key.C))
        {
            var physics = App.Physics;
            physics.SetLayerCollision(0, 1, !physics.CanLayersCollide(0, 1));
            if (App.GetBody(Scene.Root.Find("Filtered ball")!) is { } ball)
            {
                ball.SetPose(new Vector3(0.9f, 2.7f, 0.8f), Quaternion.Identity);
                ball.LinearVelocity = Vector3.Zero;
            }
        }
        if (Pressed(Key.R))
        {
            var river = Scene.Root.Find("River")!;
            App.GetWater(river)?.Splash(new Vector3(0.3f, 0, 2.35f), 1, 5);
        }
        if (Pressed(Key.V)) App.SoftPhysics.Wind = App.SoftPhysics.Wind == Vector3.Zero ? new(0.7f, 0, 1.8f) : Vector3.Zero;
        if (Pressed(Key.P) && App.GetAnimator(Scene.Root.Find("Animator")!) is { } animator) animator.Playing = !animator.Playing;
    }
}
