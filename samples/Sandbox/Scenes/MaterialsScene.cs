using System.Numerics;
using Vultured;

/// <summary>
/// Materials and meshes: a metallic-roughness grid of spheres, a normal-mapped cube, glass, the round primitives,
/// a squashed sphere for the normal matrix and the glTF pyramid from the asset manager.
/// </summary>
internal class MaterialsScene : DemoScene
{
    public override string Name => "materials";
    public override string Description =>
        "Materiali PBR: griglia metallo/rugosità, normal map, vetro, primitive, sfera deformata e piramide glTF.";

    protected override void OnLoad()
    {
        PlaceCamera(new Vector3(3.2f, 2.2f, 4.2f), new Vector3(0, 0.4f, 0));
        AddGround();

        // A row of spheres going from matte to mirror-like, plastic in front and metal behind.
        for (var i = 0; i < 5; i++)
        foreach (var metallic in (ReadOnlySpan<float>)[0f, 1f])
            Add($"Ball {i} m{metallic}", Shared.Sphere,
                Paint(new Vector4(0.95f, 0.7f, 0.3f, 1), metallic, 1f - i / 4f * 0.9f),
                new Vector3(-2f + i, 0.35f, 2.6f - metallic * 0.9f), new Vector3(0.7f));

        var bumpy = Own(Renderer.CreateMaterial(Shared.Checker, normalMap: Shared.Bumps));
        bumpy.Roughness = 0.35f;
        Add("Normal-mapped cube", Shared.Cube, bumpy, new Vector3(0, 0.5f, 0));

        // Two overlapping glass panes: they must blend in back-to-front order from any side.
        foreach (var (z, tint) in (ReadOnlySpan<(float, Vector4)>)
                 [(1.2f, new Vector4(0.2f, 0.8f, 0.4f, 0.45f)), (1.7f, new Vector4(0.9f, 0.3f, 0.8f, 0.45f))])
        {
            var glass = Paint(tint, roughness: 0.1f);
            glass.AlphaMode = AlphaMode.Blend;
            Add("Glass", Shared.Cube, glass, new Vector3(2.6f, 0.6f, z), new Vector3(1.2f, 1.2f, 0.05f));
        }

        // Squashed in Y and stretched in X: with the model matrix as normal matrix its shading would look flat;
        // with the inverse-transpose it stays smooth.
        Add("Stretched sphere", Shared.Sphere, Paint(new Vector4(0.3f, 0.6f, 0.95f, 1), roughness: 0.3f),
            new Vector3(0.5f, 0.3f, 1.15f), new Vector3(1.2f, 0.3f, 0.45f));

        // The round primitives in a row behind the cube, each resting on the ground.
        var primitives = new (string Name, MeshData Data, float Height, Vector4 Color, float Metallic, float Roughness, float X)[]
        {
            ("Cylinder", MeshData.Cylinder(), 1f, new Vector4(0.2f, 0.7f, 0.9f, 1), 0f, 0.4f, -1.5f),
            ("Cone", MeshData.Cone(), 1f, new Vector4(0.3f, 0.85f, 0.3f, 1), 0f, 0.6f, 0f),
            ("Capsule", MeshData.Capsule(radius: 0.3f, height: 1.2f), 1.2f, new Vector4(0.9f, 0.8f, 0.2f, 1), 1f, 0.3f, 1.5f),
        };
        foreach (var (name, data, height, color, metallic, roughness, x) in primitives)
            Add(name, Own(Mesh.Create(Device, data)), Paint(color, metallic, roughness), new Vector3(x, height / 2, -1.8f));

        // The pyramid comes from the asset cache; disposing the manager frees it with the scene.
        var assets = Own(new AssetManager(Device, Renderer));
        var pyramidPath = Path.Combine(AppContext.BaseDirectory, "Assets", "pyramid.gltf");
        var pyramid = Own(assets.AcquireModel(pyramidPath)).Asset;
        pyramid.Root.Transform.Position = new Vector3(-2f, 0, 0.6f);
        Scene.Root.Add(pyramid.Root);

        // The manager also resolves scene keys: a second gold tip built from "path#Tip".
        var tip = Scene.Root.Add(new Node("Resolved tip")
        {
            Mesh = assets.ResolveMesh(pyramidPath + "#Tip"),
            Material = assets.ResolveMaterial(pyramidPath + "#Tip"),
        });
        tip.Transform.Position = new Vector3(-3.2f, 0.2f, 0.6f);
        tip.Transform.Scale = new Vector3(0.35f);
    }
}
