using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// The shader asset station of the materials scene, built and driven from a Behaviour. Three small shaders of
/// Assets/Shaders draw it: a dissolve, a scrolling hologram and a vertex wobble. Every ball of the dissolve row shares one
/// material and burns to its own amount, the second hologram is a material instance with another tint, and the capsules
/// take their wobble from one parent. E turns the hologram's lines off and stirs the parent wobble. Save one of the files
/// while the scene runs and it reloads.
/// </summary>
internal sealed class ShaderStationScript : KeyScript
{
    private const string Folder = "Shaders/";
    private const int Balls = 5;
    private readonly Node[] _balls = new Node[Balls];
    private Material _hologram = null!, _wobble = null!, _calm = null!;
    private Node _still = null!;

    public bool Changed { get; private set; }

    public override void Start()
    {
        var sphere = App.CreateMesh(MeshData.Sphere());
        var capsule = App.CreateMesh(MeshData.Capsule(radius: 0.4f, height: 1.7f));

        var dissolve = App.CreateShaderMaterial(Folder + "dissolve.shader.glsl", new(0.16f, 0.2f, 0.28f, 1));
        dissolve.AlphaMode = AlphaMode.Mask;
        dissolve.Metallic = 0.6f;
        for (var index = 0; index < Balls; index++)
        {
            _balls[index] = Place($"Dissolve {index + 1}", sphere, dissolve, new((index - (Balls - 1) / 2f) * 1.35f, 0.6f, 2.2f), 1.1f);
            App.SetShaderParameter(_balls[index], "glow", Vector4.Lerp(new(6, 1.2f, 0.1f, 1), new(0.2f, 1.4f, 6, 1), index / (Balls - 1f)));
        }

        _hologram = App.CreateShaderMaterial(Folder + "hologram.shader.glsl", Vector4.One);
        _hologram.AlphaMode = AlphaMode.Blend;
        _hologram.Parameters!.SetTexture("pattern", Cells());
        var red = App.CreateMaterialInstance(_hologram);
        red.Parameters!.SetColor("tint", new(1.6f, 0.25f, 0.12f, 1));
        Place("Hologram", sphere, _hologram, new(-3.6f, 1.2f, -0.4f), 1.9f);
        Place("Hologram instance", sphere, red, new(-1.3f, 1.2f, -0.4f), 1.9f);

        _wobble = App.CreateShaderMaterial(Folder + "wobble.shader.glsl", new(0.25f, 0.65f, 0.2f, 1));
        _wobble.Roughness = 0.25f;
        _calm = App.CreateMaterialInstance(_wobble);
        _calm.Parameters!.SetFloat("amplitude", 0.02f);
        Place("Wobble", capsule, _wobble, new(1.2f, 1, -0.4f), 1);
        Place("Calm wobble", capsule, _calm, new(2.7f, 1, -0.4f), 1);
        _still = Place("Sideways wobble", capsule, _wobble, new(4.2f, 1, -0.4f), 1);
        App.SetShaderParameter(_still, "direction", Vector3.UnitX);
    }

    public override void Update(Time time)
    {
        for (var index = 0; index < Balls; index++)
            App.SetShaderParameter(_balls[index], "amount", 0.42f + 0.22f * MathF.Sin((float)time.Total * 1.1f + index * 0.9f));
        if (!Pressed(Key.E)) return;
        Changed = !Changed;
        _hologram.Parameters!.SetToggle("scanLines", !Changed);
        _wobble.Parameters!.SetFloat("frequency", Changed ? 14 : 7);
        _wobble.Parameters.SetFloat("amplitude", Changed ? 0.13f : 0.08f);
        // The instance keeps its own amplitude and takes the new frequency; the node keeps its direction.
        Log.Info(FormattableString.Invariant($"Shader asset demo: lines {(Changed ? "off" : "on")}, instance {_calm.Parameters!.GetFloat("frequency"):0} waves of {_calm.Parameters.GetFloat("amplitude"):0.00}, node along {App.GetShaderParameter(_still, "direction")!.Value.Vector.X:0}."));
    }

    private Node Place(string name, Mesh mesh, Material material, Vector3 position, float size)
    {
        var node = Node.Add(new Node(name, mesh, material));
        node.Transform.Position = position;
        node.Transform.Scale = new(size);
        return node;
    }

    private Texture Cells()
    {
        const int size = 64;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
            pixels.AsSpan((y * size + x) * 4, 4).Fill(x % 16 == 0 || y % 16 == 0 ? (byte)90 : byte.MaxValue);
        return App.Own(new Texture(App.Graphics, size, size, pixels, srgb: false));
    }
}
