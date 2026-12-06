using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class FogScene : DemoScene
{
    public override string Name => "fog";
    public override string Description => "Nebbia volumetrica con fasci di sole tra i pilastri e luci colorate.";

    protected override void OnLoad()
    {
        PlaceCamera(new(6, 3.1f, 9), new(-0.2f, 1.4f, -3));
        Scene.Lighting = Scene.Lighting with
        {
            SunDirection = Vector3.Normalize(new Vector3(0.65f, -0.25f, 1)),
            SunColor = new(2.1f, 1.45f, 0.96f),
            CloudCoverage = 0.2f,
        };
        AddGround(new(0.30f, 0.34f, 0.39f, 1), checkered: false).Transform.Scale = new(3, 1, 3);
        var concrete = Paint(new(0.29f, 0.31f, 0.37f, 1), roughness: 0.86f);
        var trim = Paint(new(0.16f, 0.19f, 0.23f, 1), 0.4f, 0.55f);
        for (var i = 0; i < 7; i++)
        {
            var x = (i - 3) * 2.3f;
            Add("Pillar", Shared.Cube, concrete, new(x, 2, -4.4f), new(0.65f, 4, 0.65f));
            Add("Plinth", Shared.Cube, trim, new(x, 0.15f, -4.4f), new(1, 0.3f, 1));
        }
        Add("Lintel", Shared.Cube, concrete, new(0, 4.12f, -4.4f), new(15, 0.35f, 0.75f));
        Add("Ceramic", Shared.Sphere, Paint(new(0.65f, 0.36f, 0.18f, 1), roughness: 0.3f), new(0, 0.7f, -0.6f), new(1.4f));
        Scene.SpotLights.Add(new SpotLight(new(-4, 3.5f, 1), Vector3.Normalize(new Vector3(1, -0.48f, -0.55f)),
            new Vector3(0.11f, 0.52f, 1) * 100, Range: 15, InnerAngle: 0.16f, OuterAngle: 0.28f));
        Scene.SpotLights.Add(new SpotLight(new(4, 3.8f, -2), Vector3.Normalize(new Vector3(-1, -0.54f, 0.3f)),
            new Vector3(1, 0.18f, 0.45f) * 110, Range: 14, InnerAngle: 0.15f, OuterAngle: 0.29f));
        Scene.PointLights.Add(new PointLight(new(-2, 0.8f, -2), new Vector3(0.29f, 0.75f, 1) * 8, Range: 7));
        Scene.PointLights.Add(new PointLight(new(2.4f, 0.65f, -2.5f), new Vector3(1, 0.45f, 0.1f) * 9, Range: 6));
        Scene.Rendering.Fog.Enabled = true;
        Scene.Rendering.Fog.Density = 0.046f;
        Scene.Rendering.Fog.SetVolumes([FogVolume.Box(new(0, 1.25f, -2), new(8, 2, 5), 0.018f)]);
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.V) Scene.Rendering.Fog.Enabled = !Scene.Rendering.Fog.Enabled;
    }

    public override void Update(float deltaSeconds) => DrawHint("V  Nebbia volumetrica    WASD + mouse  Esplora");
}
