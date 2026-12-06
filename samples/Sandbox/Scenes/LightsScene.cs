using System.Numerics;
using Vultured;

/// <summary>Clustered shading at dusk: a grid of 100 small coloured point lights plus three spot lights from above.</summary>
internal sealed class LightsScene : DemoScene
{
    public override string Name => "lights";
    public override string Description => "Luci puntiformi e spot al tramonto: 100 luci colorate in griglia (clustered shading) e tre spot.";

    protected override void OnLoad()
    {
        PlaceCamera(new Vector3(4.5f, 4.2f, 9.5f), new Vector3(0, 0, 0.5f));
        // A low, dim sun and a dark sky, so the small lights carry the picture.
        Scene.Lighting = Lighting.Default with
        {
            SunDirection = new Vector3(-0.6f, -0.2f, 0.4f),
            SunColor = new Vector3(1f, 0.55f, 0.3f) * 0.6f,
            SkyZenith = new Vector3(0.02f, 0.03f, 0.08f),
            SkyHorizon = new Vector3(0.12f, 0.08f, 0.1f),
            GroundColor = new Vector3(0.02f),
        };
        AddGround();

        const int side = 10;
        const float spacing = 1.4f;
        for (var ix = 0; ix < side; ix++)
        for (var iz = 0; iz < side; iz++)
        {
            var hue = (ix * side + iz) / (float)(side * side);
            var position = new Vector3((ix - (side - 1) / 2f) * spacing, 0.25f, (iz - (side - 1) / 2f) * spacing);
            Scene.PointLights.Add(new PointLight(position, SharedAssets.HueToRgb(hue) * 0.7f, Range: 1.8f));
        }

        // Three props, each under its own spot.
        (Vector3 Position, Vector3 Target, Vector3 Color, Mesh Mesh, Vector3 Scale)[] spots =
        [
            (new Vector3(-3.5f, 3.4f, 1.6f), new Vector3(-2f, 0.3f, 0.6f), new Vector3(1f, 0.85f, 0.6f), Shared.Sphere, new Vector3(0.6f)),
            (new Vector3(1.5f, 3.6f, 2.2f), new Vector3(0f, 0.5f, 0f), new Vector3(0.5f, 0.7f, 1f), Shared.Cube, Vector3.One),
            (new Vector3(0.5f, 3.2f, 5.2f), new Vector3(0f, 0.35f, 2.6f), new Vector3(1f, 0.4f, 0.7f), Shared.Sphere, new Vector3(0.7f)),
        ];
        var white = Paint(new Vector4(0.85f, 0.85f, 0.85f, 1), roughness: 0.4f);
        foreach (var (position, target, color, mesh, scale) in spots)
        {
            Scene.SpotLights.Add(new SpotLight(position, target - position, color * 45f, Range: 8f, InnerAngle: 0.18f, OuterAngle: 0.4f));
            Add("Spot target", mesh, white, target with { Y = scale.Y / 2 }, scale);
        }
    }
}
