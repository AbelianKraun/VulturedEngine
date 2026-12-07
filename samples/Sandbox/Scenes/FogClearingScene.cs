using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// A hut in thick fog. A <see cref="Behaviour"/> adds a clearing fog volume over the room, so the lamp inside lights a
/// clear interior while the lane outside stays foggy, with a little haze at the doorway where the volume fades out.
/// </summary>
internal sealed class FogClearingScene : DemoScene
{
    private SceneRuntime? _runtime;

    public override string Name => "fog-clearing";
    public override string Description =>
        "Volume che dirada la nebbia: dentro la capanna l'aria è limpida, fuori la nebbia resta fitta. C attiva o disattiva il volume, 1–3 ne cambiano l'intensità.";

    protected override void OnLoad()
    {
        PlaceCamera(new Vector3(1.4f, 1.7f, 3.4f), new Vector3(-0.2f, 1.2f, -3));
        // Dusk: a dim sky so the lamps carry the picture.
        Scene.Lighting = new Lighting(new Vector3(0.05f, 0.06f, 0.08f), new Vector3(0.1f, 0.11f, 0.13f), new Vector3(0.02f))
        {
            CloudCoverage = 0.8f,
        };
        SetSun(Vector3.Normalize(new Vector3(0.3f, -0.4f, -1)), new Vector3(0.12f, 0.14f, 0.2f));
        AddGround(new Vector4(0.24f, 0.25f, 0.24f, 1), checkered: false).Transform.Scale = new Vector3(3, 1, 3);

        var plank = Paint(new Vector4(0.42f, 0.3f, 0.2f, 1), roughness: 0.8f);
        var plaster = Paint(new Vector4(0.72f, 0.68f, 0.6f, 1), roughness: 0.9f);
        // Back, side walls and roof; the front has a wide doorway.
        Add("Back wall", Shared.Cube, plaster, new Vector3(0, 1.5f, -5), new Vector3(4.2f, 3, 0.2f));
        Add("Left wall", Shared.Cube, plaster, new Vector3(-2, 1.5f, -3), new Vector3(0.2f, 3, 4));
        Add("Right wall", Shared.Cube, plaster, new Vector3(2, 1.5f, -3), new Vector3(0.2f, 3, 4));
        Add("Roof", Shared.Cube, plank, new Vector3(0, 3.1f, -3), new Vector3(4.6f, 0.2f, 4.6f));
        Add("Front left", Shared.Cube, plaster, new Vector3(-1.45f, 1.5f, -1.05f), new Vector3(1.1f, 3, 0.2f));
        Add("Front right", Shared.Cube, plaster, new Vector3(1.55f, 1.5f, -1.05f), new Vector3(0.9f, 3, 0.2f));
        Add("Lintel", Shared.Cube, plaster, new Vector3(0.05f, 2.7f, -1.05f), new Vector3(2.2f, 0.6f, 0.2f));
        Add("Table", Shared.Cube, plank, new Vector3(-0.6f, 0.4f, -3.6f), new Vector3(1.6f, 0.8f, 0.9f));
        Add("Jar", Shared.Sphere, Paint(new Vector4(0.8f, 0.35f, 0.12f, 1), roughness: 0.25f), new Vector3(-0.9f, 1.0f, -3.6f), new Vector3(0.4f));
        Add("Crate", Shared.Cube, plank, new Vector3(1.2f, 0.35f, -4.2f), new Vector3(0.7f));

        AddPointLight(new Vector3(0, 2.6f, -3.2f), new Vector3(1, 0.7f, 0.4f) * 7, range: 6, name: "Hut lamp");
        AddPointLight(new Vector3(-3.4f, 2.4f, 1.2f), new Vector3(0.5f, 0.7f, 1) * 6, range: 7, name: "Lane lamp");

        var fog = Scene.Rendering.Fog;
        fog.Enabled = true;
        fog.Density = 0.2f;
        fog.HeightFalloff = 0.05f;
        fog.NoiseStrength = 0.3f;

        _runtime = Own(new SceneRuntime(App, Scene, assets: new SceneRuntimeResources
        {
            AssetPath = name => Path.Combine(AppContext.BaseDirectory, "Assets", name),
        }));
        _runtime.App.AddBehaviour<FogClearingScript>(Scene.Root.Add(new Node("Fog clearing")));
    }

    public override void Update(float deltaSeconds)
    {
        _runtime!.Update(Time);
        var script = _runtime.App.GetBehaviour<FogClearingScript>(Scene.Root.Find("Fog clearing")!)!;
        DrawHint(script.Active
            ? $"C  Volume attivo, dirada il {script.Clearing:P0}    1–3  Intensità"
            : "C  Volume spento: la nebbia entra nella capanna    1–3  Intensità");
    }
}

/// <summary>
/// Adds, changes and removes a <see cref="FogVolume.ClearBox"/> over the hut through <c>Scene.Rendering.Fog</c>, keeping
/// any volumes the scene already had.
/// </summary>
internal sealed class FogClearingScript : KeyScript
{
    // The hut's inside, slightly larger than the room so the soft edge sits at the walls and the doorway.
    private static readonly Vector3 Center = new(0, 1.5f, -3);
    private static readonly Vector3 HalfExtents = new(2.2f, 1.8f, 2.3f);

    public bool Active { get; private set; }
    public float Clearing { get; private set; } = 0.95f;

    public override void Start()
    {
        Set(active: true);
        var added = Scene.Rendering.Fog.Volumes[^1];
        Console.WriteLine(FormattableString.Invariant(
            $"Fog clearing demo: Behaviour added a {added.Blend} box clearing {added.Amount:0.00} of the fog."));
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.C)) Set(!Active);
        if (Pressed(Key.Number1)) SetClearing(0.5f);
        if (Pressed(Key.Number2)) SetClearing(0.8f);
        if (Pressed(Key.Number3)) SetClearing(0.95f);
    }

    private void SetClearing(float clearing)
    {
        Clearing = clearing;
        if (Active) Set(active: true);
    }

    private void Set(bool active)
    {
        Active = active;
        var fog = Scene.Rendering.Fog;
        var others = fog.Volumes.ToArray().Where(volume => volume.Blend != FogVolumeBlend.Clear || volume.Center != Center);
        fog.SetVolumes(active ? [.. others, FogVolume.ClearBox(Center, HalfExtents, Clearing)] : [.. others]);
    }
}
