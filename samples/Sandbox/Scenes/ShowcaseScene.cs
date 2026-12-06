using System.Numerics;
using Vultured;

/// <summary>The default scene: a tidy overview with a few PBR spheres, a spinning cube and its moon under sun and sky.</summary>
internal sealed class ShowcaseScene : DemoScene
{
    private Node _cube = null!;

    public override string Name => "showcase";
    public override string Description => "Panoramica: sfere PBR, un cubo che ruota con la sua luna, sole, cielo e nuvole.";

    protected override void OnLoad()
    {
        PlaceCamera(new Vector3(3.2f, 2.2f, 4.2f), new Vector3(0, 0.4f, 0));
        AddGround();

        // Plastic, gold and a mirror-like chrome ball in front of the cube.
        (Vector4 Color, float Metallic, float Roughness, float X)[] balls =
        [
            (new Vector4(0.9f, 0.15f, 0.1f, 1), 0f, 0.35f, -1.4f),
            (new Vector4(1f, 0.78f, 0.34f, 1), 1f, 0.3f, 0f),
            (new Vector4(0.95f, 0.95f, 0.95f, 1), 1f, 0.05f, 1.4f),
        ];
        foreach (var (color, metallic, roughness, x) in balls)
            Add("Ball", Shared.Sphere, Paint(color, metallic, roughness), new Vector3(x, 0.4f, 1.8f), new Vector3(0.8f));

        var checker = Own(Renderer.CreateMaterial(Shared.Checker, normalMap: Shared.Bumps));
        checker.Roughness = 0.35f;
        _cube = Add("Cube", Shared.Cube, checker, new Vector3(0, 0.5f, 0));
        // A child follows its parent: this sphere orbits with the spinning cube.
        var moon = _cube.Add(new Node("Moon") { Mesh = Shared.Sphere, Material = checker });
        moon.Transform.Position = new Vector3(1.3f, 0.2f, 0);
        moon.Transform.Scale = new Vector3(0.5f);

        Scene.PointLights.Add(new PointLight(new Vector3(-2.5f, 1.2f, 2.8f), new Vector3(0.2f, 0.5f, 1f) * 6f, Range: 6));
        Scene.PointLights.Add(new PointLight(new Vector3(2.5f, 1.0f, 2.2f), new Vector3(1f, 0.35f, 0.1f) * 6f, Range: 6));
    }

    public override void Update(float deltaSeconds) =>
        _cube.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)Time.Total);
}
