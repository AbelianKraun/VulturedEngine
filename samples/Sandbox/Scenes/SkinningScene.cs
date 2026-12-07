using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class SkinningScene : DemoScene
{
    private Model _opaque = null!;
    private Model _masked = null!;
    private AnimationClip _clip = null!;
    private float _elapsed;
    private bool _paused;

    public override string Name => "skinning";
    public override string Description => "Skinning GPU con due pose, materiale opaco e ritaglio alpha, entrambe con ombra.";

    protected override void OnLoad()
    {
        PlaceCamera(new(0.4f, 2.45f, 5.15f), new(0, 0.95f, 0));
        Scene.Lighting = Scene.Lighting with { SunDirection = new(0.9f, -1, -0.75f) };
        AddGround(new(0.34f, 0.42f, 0.49f, 1), checkered: false);
        var data = SkinnedGltfFixture.Import();
        _opaque = Own(Model.Create(Device, Renderer, data));
        _masked = Own(Model.Create(Device, Renderer, data));
        _clip = data.Animations[0];
        _opaque.Root.Transform.Position = new(-1.1f, 0.08f, 0);
        _masked.Root.Transform.Position = new(1.1f, 0.08f, 0);
        _opaque.FindNode("Ribbon")!.MeshRenderer!.Material = Paint(new(0.08f, 0.47f, 0.92f, 1), roughness: 0.35f);

        var pixels = new byte[32 * 32 * 4];
        for (var y = 0; y < 32; y++)
        for (var x = 0; x < 32; x++)
        {
            var i = (y * 32 + x) * 4;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = 255;
            pixels[i + 3] = ((x / 8 + y / 8) % 2 == 0) ? (byte)255 : (byte)0;
        }
        var cutout = Own(new Texture(Device, 32, 32, pixels, name: "Skinning cutout"));
        var mask = Paint(new(0.96f, 0.42f, 0.12f, 1), roughness: 0.4f, albedo: cutout);
        mask.AlphaMode = AlphaMode.Mask;
        mask.AlphaCutoff = 0.5f;
        _masked.FindNode("Ribbon")!.MeshRenderer!.Material = mask;
        Scene.Root.Add(_opaque.Root);
        Scene.Root.Add(_masked.Root);
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.P) _paused = !_paused;
    }

    public override void Update(float deltaSeconds)
    {
        if (!_paused) _elapsed += deltaSeconds;
        _opaque.SampleAnimation(_clip, BendTime(_elapsed), loop: false);
        _masked.SampleAnimation(_clip, BendTime(_elapsed + 0.65f), loop: false);
        DrawWorldLabel("Opaque", new(-1.1f, 2.35f, 0));
        DrawWorldLabel("Alpha cutout", new(1.1f, 2.35f, 0));
        DrawHint($"P  {(_paused ? "resume" : "pause")}    Both ribbons cast shadows");
    }

    private static float BendTime(float seconds) => (1 - MathF.Cos(seconds * 2.4f)) * 0.5f;
}
