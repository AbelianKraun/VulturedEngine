using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// Lights and cameras as nodes with components, driven only by a <see cref="Behaviour"/>: the script creates a point,
/// a spot and an area light and a second camera, then moves and recolours the lights through their nodes and
/// <c>App.GetLight</c> and switches the main camera by moving the Main flag from one Camera component to the other.
/// </summary>
internal sealed class EntitiesScene : DemoScene
{
    private SceneRuntime? _runtime;

    public override string Name => "entities";
    public override string Description =>
        "Luci e camere come nodi con componenti, pilotati da uno script: la lampada gira e cambia colore, lo spot segue un bersaglio. C cambia camera principale, L spegne la lampada.";

    protected override void OnLoad()
    {
        PlaceCamera(new Vector3(0.5f, 3.2f, 7.5f), new Vector3(0, 0.6f, 0));
        Scene.Lighting = Lighting.Default with
        {
            SkyZenith = new Vector3(0.02f, 0.03f, 0.07f),
            SkyHorizon = new Vector3(0.06f, 0.06f, 0.09f),
            GroundColor = new Vector3(0.02f),
            CloudCoverage = 0,
        };
        SetSun(new Vector3(0.4f, -0.8f, -0.45f), new Vector3(0.12f, 0.14f, 0.22f));
        AddGround(new Vector4(0.45f, 0.47f, 0.5f, 1));
        Add("Pillar", Shared.Cube, Paint(new Vector4(0.8f, 0.78f, 0.74f, 1), roughness: 0.7f), new Vector3(-1.6f, 1, -0.8f), new Vector3(0.6f, 2, 0.6f));
        Add("Ball", Shared.Sphere, Paint(new Vector4(0.9f, 0.9f, 0.92f, 1), roughness: 0.25f), new Vector3(1.2f, 0.5f, 0.2f));
        Add("Crate", Shared.Cube, Paint(new Vector4(0.55f, 0.4f, 0.26f, 1), roughness: 0.6f), new Vector3(0.1f, 0.4f, -1.9f), new Vector3(0.8f));
        Add("Target", Shared.Sphere, Paint(new Vector4(0.2f, 0.6f, 0.9f, 1), roughness: 0.4f), new Vector3(2.4f, 0.2f, -1.2f), new Vector3(0.4f));

        _runtime = new SceneRuntime(App, Scene);
        _runtime.App.AddBehaviour<LightsAndCamerasScript>(Scene.Root.Add(new Node("Lights and cameras")));
    }

    public override void Update(float deltaSeconds)
    {
        _runtime!.Update(Time);
        DrawHint($"C  Camera: {Scene.MainCameraNode?.Name}    L  Lampada {(Scene.Root.Find("Lamp")?.Visible == true ? "accesa" : "spenta")}");
    }

    protected override void OnUnload() => _runtime?.Dispose();
}

/// <summary>Creates the lights and the overhead camera, then animates them every frame. C and L act on the nodes.</summary>
internal sealed class LightsAndCamerasScript : KeyScript
{
    private Node _lamp = null!;
    private Node _spot = null!;
    private Node _target = null!;

    public override void Start()
    {
        _lamp = Scene.CreatePointLight("Lamp", new Vector3(0, 1.4f, 2.2f),
            new PointLightSettings { Color = new(1, 0.55f, 0.25f), Intensity = 7, Range = 6, CastShadows = true });
        _spot = Scene.CreateSpotLight("Spot", new Vector3(2.8f, 3.6f, 1.8f), new Vector3(-0.3f, -1, -0.8f),
            new SpotLightSettings { Color = new(0.45f, 0.7f, 1), Intensity = 45, Range = 9, InnerAngle = 0.22f, OuterAngle = 0.36f });
        Scene.CreateAreaLight("Panel", new Vector3(-3.2f, 1.1f, 0.6f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2),
            new AreaLightSettings { Color = new(1, 0.3f, 0.6f), Intensity = 6, Range = 8, Size = new(1.4f, 0.7f) });
        Scene.CreateCamera("Overhead camera", new Vector3(0.5f, 10, 1.5f), Vector3.Zero, new CameraSettings { FieldOfView = 0.9f });
        _target = Scene.Root.Find("Target")!;
    }

    public override void Update(Time time)
    {
        var t = (float)time.Total;
        // Moving the node moves the light; App.GetLight changes the colour and intensity stored in its component.
        _lamp.Transform.Position = new Vector3(2.2f * MathF.Sin(t * 0.8f), 1.4f, 2.2f * MathF.Cos(t * 0.8f));
        App.GetLight(_lamp)!.Color = SharedAssets.HueToRgb(t * 0.08f % 1) * 0.6f + new Vector3(0.4f);
        // Rotating the node aims the light: it shines along the node's local -Z.
        _target.Transform.Position = new Vector3(2.4f * MathF.Cos(t * 0.5f), 0.2f, -1.2f + MathF.Sin(t * 0.5f));
        _spot.LookAt(_target.Transform.Position);

        if (Pressed(Key.L)) _lamp.Visible = !_lamp.Visible;
        if (Pressed(Key.C)) SwitchMainCamera();
    }

    /// <summary>The main camera is the first node whose Camera has Main set: move the flag to the other camera.</summary>
    private void SwitchMainCamera()
    {
        var current = Scene.MainCameraNode!;
        var next = Scene.Root.Children.First(node => node.Components?.Camera is { Main: false });
        current.Components = current.Components! with { Camera = current.Components.Camera! with { Main = false } };
        next.Components = next.Components! with { Camera = next.Components.Camera! with { Main = true } };
    }
}
