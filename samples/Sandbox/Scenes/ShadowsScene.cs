using System.Numerics;
using Vultured;

/// <summary>
/// Sun shadows on a plain grey floor: an alpha-tested fence whose shadow shows its holes, a thin panel, objects at
/// several heights and a ring of pillars that reaches into the far cascades. Nothing moves, so
/// <c>--shadow-shimmer &lt;metres&gt;</c> (tools/shadow-shimmer-test.ps1) can nudge the still camera sideways and
/// compare shots: only shadow edges may change.
/// </summary>
internal sealed class ShadowsScene : DemoScene
{
    private Vector3 _start;

    public override string Name => "shadows";
    public override string Description =>
        "Ombre del sole a cascate: recinzione alpha-tested, pannello sottile, oggetti a varie altezze, anello di pilastri. Tutto fermo.";

    public override bool FreeCamera => Options.ShimmerOffset is null;

    protected override void OnLoad()
    {
        PlaceCamera(new Vector3(3.2f, 2.2f, 4.2f), new Vector3(0, 0.4f, 0));
        _start = Scene.MainCamera.Position;
        Add("Ground", Shared.Ground, Paint(new Vector4(0.6f, 0.6f, 0.6f, 1), roughness: 0.9f), Vector3.Zero);

        AddAlphaTestedFence();
        Add("Shimmer panel", Shared.Cube, Paint(new Vector4(0.8f, 0.2f, 0.2f, 1)),
            new Vector3(0.8f, 0.9f, 1.2f), new Vector3(1.2f, 0.05f, 0.8f));

        var stone = Paint(new Vector4(0.75f, 0.72f, 0.65f, 1), roughness: 0.7f);
        Add("Low cube", Shared.Cube, stone, new Vector3(-1.2f, 0.25f, 0.4f), new Vector3(0.5f));
        Add("Raised sphere", Shared.Sphere, stone, new Vector3(-0.2f, 1.4f, -0.8f), new Vector3(0.6f));
        Add("Column", Shared.Cube, stone, new Vector3(1.6f, 1.5f, -1.6f), new Vector3(0.3f, 3f, 0.3f));

        // A ring of pillars around the start: far ones fall into the outer cascades, most are culled from the view.
        var red = Paint(new Vector4(0.9f, 0.15f, 0.1f, 1), roughness: 0.25f);
        for (var i = 0; i < 24; i++)
        {
            var angle = i * MathF.Tau / 24;
            Add($"Pillar {i}", Shared.Cube, red, new Vector3(MathF.Cos(angle) * 9f, 0.75f, MathF.Sin(angle) * 9f), new Vector3(0.4f, 1.5f, 0.4f));
        }
    }

    /// <summary>A thin panel with round holes (AlphaMode.Mask), lying flat so its shadow is a face-on copy of the holes.</summary>
    private void AddAlphaTestedFence()
    {
        const int size = 128;
        var pixels = new byte[size * size * 4];
        for (var py = 0; py < size; py++)
        for (var px = 0; px < size; px++)
        {
            // 3x3 round holes; the rest is opaque wood.
            float cx = px / (size / 3f) % 1 - 0.5f, cy = py / (size / 3f) % 1 - 0.5f;
            var hole = cx * cx + cy * cy < 0.13f;
            var i = (py * size + px) * 4;
            pixels[i] = 150;
            pixels[i + 1] = 100;
            pixels[i + 2] = 55;
            pixels[i + 3] = (byte)(hole ? 0 : 255);
        }
        var material = Paint(Vector4.One, roughness: 0.8f, albedo: Own(new Texture(Device, size, size, pixels)));
        material.AlphaMode = AlphaMode.Mask;
        var fence = Add("Fence", Shared.Cube, material, new Vector3(-5.5f, 1.2f, -1.6f), new Vector3(1.5f, 1.4f, 0.04f));
        fence.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
    }

    public override void Update(float deltaSeconds)
    {
        if (Options.ShimmerOffset is { } offset) Scene.MainCamera.Position = _start + Scene.MainCamera.Right * offset;
    }
}
