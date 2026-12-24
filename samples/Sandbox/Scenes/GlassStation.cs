using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// The crossing glass station of the materials scene, built and driven from a Behaviour. Three panes cross on one axis, a
/// long pane has balls on both sides of it, and a hologram drawn by a shader asset cuts through a pane beside a refracting
/// ball. Sorted by their centres they cannot blend in the right order; O averages their layers per pixel instead, by
/// setting the scene's <see cref="SceneRendering.Transparency"/>, and goes back.
/// </summary>
internal sealed class GlassStationScript : KeyScript
{
    private Mesh _cube = null!, _sphere = null!;

    public bool Weighted => Scene.Rendering.Transparency == TransparencyMode.WeightedBlended;

    public override void Start()
    {
        _cube = App.CreateMesh(MeshData.Cube());
        _sphere = App.CreateMesh(MeshData.Sphere());
        Vector4 red = new(0.95f, 0.12f, 0.1f, 0.5f), green = new(0.1f, 0.8f, 0.2f, 0.5f), blue = new(0.1f, 0.25f, 0.95f, 0.5f);

        // Every pane is in front of the other two on one half and behind them on the other.
        var paint = new[] { red, green, blue };
        for (var index = 0; index < paint.Length; index++)
            Place($"Crossing pane {index + 1}", _cube, Glass(paint[index]), new(-3.4f, 1.3f, 0), new(2.6f, 2, 0.04f))
                .Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (index * 60 + 20) * MathF.PI / 180);

        // The centre of the long pane is farther from the camera than the balls behind its near end.
        Place("Long pane", _cube, Glass(new(1, 0.7f, 0.1f, 0.5f)), new(0.4f, 1, 0), new(0.04f, 1.8f, 6))
            .Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f);
        var ball = Glass(blue);
        foreach (var position in (ReadOnlySpan<Vector3>)[new(0.2f, 0.7f, 1.8f), new(2.1f, 0.7f, 1.8f), new(-1, 1.3f, -0.8f), new(1.1f, 1.3f, -0.8f)])
            Place("Glass ball", _sphere, ball, position, new(0.9f));

        var hologram = App.CreateShaderMaterial("Shaders/hologram.shader.glsl", Vector4.One);
        hologram.AlphaMode = AlphaMode.Blend;
        Place("Hologram", _sphere, hologram, new(4, 1.3f, -0.6f), new(1.7f));
        Place("Hologram pane", _cube, Glass(red), new(4, 1.2f, -0.6f), new(2.2f, 1.8f, 0.04f));

        var refracting = App.CreateMaterial(new(0.9f, 0.97f, 1, 1));
        refracting.Roughness = 0.05f;
        refracting.Layers = new() { Transmission = 1, Thickness = 0.6f, IndexOfRefraction = 1.45f };
        Place("Refracting ball", _sphere, refracting, new(3.2f, 0.6f, 1.6f), new(1.1f));
    }

    public override void Update(Time time)
    {
        if (!Pressed(Key.O)) return;
        Scene.Rendering.Transparency = Weighted ? TransparencyMode.Sorted : TransparencyMode.WeightedBlended;
        Log.Info($"Glass demo: Behaviour set Transparency to {Scene.Rendering.Transparency}.");
    }

    private Material Glass(Vector4 color)
    {
        var glass = App.CreateMaterial(color);
        glass.Roughness = 0.15f;
        glass.AlphaMode = AlphaMode.Blend;
        return glass;
    }

    private Node Place(string name, Mesh mesh, Material material, Vector3 position, Vector3 scale)
    {
        var node = Node.Add(new Node(name, mesh, material));
        node.Transform.Position = position;
        node.Transform.Scale = scale;
        return node;
    }
}
