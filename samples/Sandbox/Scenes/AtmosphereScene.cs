using System.Numerics;
using Vultured;
using ImGuiNET;
using Silk.NET.Input;

/// <summary>
/// A plaza in a wide valley at sunset. The physical sky shows the sun, the stars and the moon as the clock turns, and
/// aerial perspective fades the hills. Volumetric fog fills a colonnade, where the low sun casts shafts between the
/// pillars and coloured lights glow; beside it a hut stands in a thick fog bank, and a <see cref="Behaviour"/> adds a
/// clearing volume over its room so the lamp inside lights clear air while the lane outside stays foggy.
/// </summary>
internal sealed class AtmosphereScene : DemoScene
{
    // The colonnade faces the setting sun (west, -X); the hut stands to its north.
    private static readonly Vector3 HutOrigin = new(3, 0, -13);
    private readonly TimeOfDay _clock = new() { Hour = 17.35, Latitude = 35, Speed = 0 };
    private SceneRuntime _runtime = null!;

    public override string Name => "atmosphere";
    public override string Description =>
        "Physical sky with sunset, stars, moon and aerial perspective; volumetric fog with sun shafts between pillars; a fog-clearing volume inside a hut.";

    protected override void OnLoad()
    {
        PlaceCamera(new Vector3(16, 3.6f, -7), new Vector3(-3, 2.4f, -3.5f));
        Scene.MainCamera.Far = 1500;
        Scene.Rendering.TimeOfDay = _clock;
        Scene.Lighting = Scene.Lighting with { CloudCoverage = 0.24f };
        LoadValley();
        LoadColonnade();
        LoadHut();

        var fog = Scene.Rendering.Fog;
        fog.Enabled = true;
        fog.Density = 0.0012f;
        fog.HeightFalloff = 0.08f;
        fog.NoiseStrength = 0.3f;
        fog.SetVolumes(
        [
            // Haze over the colonnade for the sun shafts, denser between the pillars.
            FogVolume.Box(new Vector3(3, 2.5f, 0), new Vector3(10, 4, 10), 0.042f),
            FogVolume.Box(new Vector3(-2, 1.25f, 0), new Vector3(5, 2, 8), 0.018f),
            // The fog bank around the hut.
            FogVolume.Box(HutOrigin + new Vector3(-3, 1.8f, 0), new Vector3(4.6f, 3.5f, 5.5f), 0.2f),
        ]);

        _runtime = Own(new SceneRuntime(App, Scene));
        _runtime.App.AddBehaviour<CumulusCloudControls>(Scene.Root.Add(new Node("Cloud profile controls")));
        _runtime.App.AddBehaviour<WindyFog>(Scene.Root.Add(new Node("Fog wind")));
        var clearing = _runtime.App.AddBehaviour<FogClearingScript>(Scene.Root.Add(new Node("Fog clearing")));
        // The hut's inside, slightly larger than the room so the soft edge sits at the walls and the doorway.
        clearing.Center = HutOrigin + new Vector3(-3, 1.5f, 0);
        clearing.HalfExtents = new Vector3(2.3f, 1.8f, 2.2f);
    }

    /// <summary>A flat floor ringed by forested hills that rise towards the horizon, far enough for aerial perspective.</summary>
    private void LoadValley()
    {
        const int samples = 257;
        const float span = 1024;
        const float spacing = span / (samples - 1);
        var heights = new float[samples * samples];
        for (var z = 0; z < samples; z++)
        for (var x = 0; x < samples; x++)
        {
            var wx = x * spacing - span / 2;
            var wz = z * spacing - span / 2;
            var rise = Math.Clamp((MathF.Sqrt(wx * wx + wz * wz) - 70) / 320, 0, 1);
            var hills = 62 + 26 * MathF.Sin(wx * 0.011f + 1.3f) * MathF.Cos(wz * 0.014f) + 12 * MathF.Sin(wx * 0.037f + wz * 0.029f);
            // Lower towards the west, so the setting sun stays above the ridge.
            var west = Math.Clamp(-wx / (MathF.Sqrt(wx * wx + wz * wz) + 1), 0, 1);
            heights[z * samples + x] = -0.25f + rise * rise * (3 - 2 * rise) * hills * (1 - 0.7f * west * west);
        }
        var field = new Heightfield(heights, samples, spacing, new Vector2(-span / 2));
        var terrain = Own(new Terrain(Device, field, new TerrainOptions { ChunkCells = 32, SplatResolution = 512 }));
        terrain.ScatterVegetation([VegetationMeshes.ConiferKind() with { MinHeight = 3, MinSpacing = 9 }]);
        Renderer.Terrain = terrain;
        AddGround(new Vector4(0.30f, 0.34f, 0.39f, 1), checkered: false).Transform.Scale = new Vector3(3, 1, 3);
    }

    /// <summary>Pillars across the sunlight with a blue and a magenta spot and two warm and cool point lights in the fog.</summary>
    private void LoadColonnade()
    {
        var concrete = Paint(new Vector4(0.29f, 0.31f, 0.37f, 1), roughness: 0.86f);
        var trim = Paint(new Vector4(0.16f, 0.19f, 0.23f, 1), 0.4f, 0.55f);
        for (var i = 0; i < 7; i++)
        {
            var z = (3 - i) * 2.3f;
            Add("Pillar", Shared.Cube, concrete, new Vector3(-4.4f, 2, z), new Vector3(0.65f, 4, 0.65f));
            Add("Plinth", Shared.Cube, trim, new Vector3(-4.4f, 0.15f, z), new Vector3(1, 0.3f, 1));
        }
        Add("Lintel", Shared.Cube, concrete, new Vector3(-4.4f, 4.12f, 0), new Vector3(0.75f, 0.35f, 15));
        Add("Ceramic", Shared.Sphere, Paint(new Vector4(0.65f, 0.36f, 0.18f, 1), roughness: 0.3f), new Vector3(-0.6f, 0.7f, 0), new Vector3(1.4f));
        AddSpotLight(new Vector3(1, 3.5f, 4), Vector3.Normalize(new Vector3(-0.55f, -0.48f, -1)),
            new Vector3(0.11f, 0.52f, 1) * 100, range: 15, innerAngle: 0.16f, outerAngle: 0.28f);
        AddSpotLight(new Vector3(-2, 3.8f, -4), Vector3.Normalize(new Vector3(0.3f, -0.54f, 1)),
            new Vector3(1, 0.18f, 0.45f) * 110, range: 14, innerAngle: 0.15f, outerAngle: 0.29f);
        AddPointLight(new Vector3(-2, 0.8f, 2), new Vector3(0.29f, 0.75f, 1) * 8, range: 7);
        AddPointLight(new Vector3(-2.5f, 0.65f, -2.4f), new Vector3(1, 0.45f, 0.1f) * 9, range: 6);
    }

    /// <summary>A plastered hut with its doorway towards the plaza, a lamp inside and one on the lane.</summary>
    private void LoadHut()
    {
        var plank = Paint(new Vector4(0.42f, 0.3f, 0.2f, 1), roughness: 0.8f);
        var plaster = Paint(new Vector4(0.72f, 0.68f, 0.6f, 1), roughness: 0.9f);
        // Back, side walls and roof; the front, towards +X, has a wide doorway.
        Hut("Back wall", plaster, new Vector3(-5, 1.5f, 0), new Vector3(0.2f, 3, 4.2f));
        Hut("Left wall", plaster, new Vector3(-3, 1.5f, 2), new Vector3(4, 3, 0.2f));
        Hut("Right wall", plaster, new Vector3(-3, 1.5f, -2), new Vector3(4, 3, 0.2f));
        Hut("Roof", plank, new Vector3(-3, 3.1f, 0), new Vector3(4.6f, 0.2f, 4.6f));
        Hut("Front left", plaster, new Vector3(-1.05f, 1.5f, 1.45f), new Vector3(0.2f, 3, 1.1f));
        Hut("Front right", plaster, new Vector3(-1.05f, 1.5f, -1.55f), new Vector3(0.2f, 3, 0.9f));
        Hut("Lintel", plaster, new Vector3(-1.05f, 2.7f, -0.05f), new Vector3(0.2f, 0.6f, 2.2f));
        Hut("Table", plank, new Vector3(-3.6f, 0.4f, 0.6f), new Vector3(0.9f, 0.8f, 1.6f));
        Add("Jar", Shared.Sphere, Paint(new Vector4(0.8f, 0.35f, 0.12f, 1), roughness: 0.25f), HutOrigin + new Vector3(-3.6f, 1.0f, 0.9f), new Vector3(0.4f));
        Hut("Crate", plank, new Vector3(-4.2f, 0.35f, -1.2f), new Vector3(0.7f));

        AddPointLight(HutOrigin + new Vector3(-3.2f, 2.6f, 0), new Vector3(1, 0.7f, 0.4f) * 7, range: 6, name: "Hut lamp");
        AddPointLight(HutOrigin + new Vector3(1.2f, 2.4f, 3.4f), new Vector3(0.5f, 0.7f, 1) * 6, range: 7, name: "Lane lamp");

        void Hut(string name, Material material, Vector3 position, Vector3 scale) =>
            Add(name, Shared.Cube, material, HutOrigin + position, scale);
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.LeftBracket) _clock.Hour -= 0.25;
        if (key == Key.RightBracket) _clock.Hour += 0.25;
        if (key == Key.N) _clock.Speed = _clock.Speed == 0 ? 2 : 0;
        if (key == Key.V) Scene.Rendering.Fog.Enabled = !Scene.Rendering.Fog.Enabled;
    }

    public override void Update(float deltaSeconds)
    {
        _runtime.Update(Time);
        if (App.ShowStats)
        {
            ImGui.SetNextWindowPos(new Vector2(330, 10), ImGuiCond.FirstUseEver);
            if (ImGui.Begin("Sky"))
            {
                var hour = (float)_clock.Hour;
                if (ImGui.SliderFloat("Solar time", ref hour, 0, 23.99f, "%.2f")) _clock.Hour = hour;
            }
            ImGui.End();
        }
        var script = _runtime.App.GetBehaviour<FogClearingScript>(Scene.Root.Find("Fog clearing")!)!;
        var clearing = script.Active ? $"on, clears {script.Clearing:P0}" : "off";
        DrawHint($"[ / ]  Solar time ({_clock.Hour:00.00})    N  Run the clock    V  Volumetric fog    C  Hut clearing ({clearing})    1–3  Clearing strength    G  Breeze    WASD + mouse  Explore");
    }
}

/// <summary>
/// Adds, changes and removes a <see cref="FogVolume.ClearBox"/> over the hut through <c>Scene.Rendering.Fog</c>, keeping
/// the scene's other volumes.
/// </summary>
internal sealed class FogClearingScript : KeyScript
{
    public Vector3 Center { get; set; }
    public Vector3 HalfExtents { get; set; } = Vector3.One;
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

/// <summary>Press U to change clouds without moving the camera or the sun.</summary>
internal sealed class CumulusCloudControls : KeyScript
{
    internal static void Toggle(Scene scene) =>
        scene.Lighting = scene.Lighting with { CumulusClouds = !scene.Lighting.CumulusClouds };

    public override void Update(Time time)
    {
        if (!Pressed(Key.U)) return;
        Toggle(Scene);
        Log.Info($"Atmosphere demo: cumulus clouds {(Scene.Lighting.CumulusClouds ? "on" : "off")}");
    }
}
