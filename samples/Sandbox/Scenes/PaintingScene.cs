using System.Numerics;
using Vultured;
using Silk.NET.Input;
using Silk.NET.Vulkan;

internal sealed class PaintingScene : DemoScene
{
    private const int TextureSize = 256;
    private static readonly PaintBrush[] Brushes =
        Enum.GetValues<PaintBlendMode>().Select(mode => new PaintBrush(13, 0.6f, 0.45f, new(0.13f, 0.75f, 1, 0.92f), mode)).ToArray();
    private readonly Dictionary<Node, DynamicTexture> _surfaces = [];
    private RenderTexture _target = null!;
    private AdditiveBrushStamp _stamp = null!;
    private bool _stampPending = true;
    private PaintBlendMode _mode;
    private Node? _lastPainted;
    private Vector2 _lastUv;

    public override string Name => "painting";
    public override string Description => "Pittura UV su quad e sfera, più timbri additivi in una texture renderizzata.";

    protected override void OnLoad()
    {
        var x = App.ShowStats ? -0.35f : 0f;
        PlaceCamera(new(x, 2.5f, 6.5f), new(x, 1.28f, 0));
        AddGround(new(0.38f, 0.43f, 0.50f, 1), checkered: false);
        var quad = Own(Mesh.Create(Device, MeshData.Plane()));
        var vertical = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        var left = Own(new DynamicTexture(Device, TextureSize, TextureSize, Grid(), name: "Paintable panel"));
        var globe = Own(new DynamicTexture(Device, TextureSize, TextureSize, Grid(), name: "Paintable sphere"));
        SeedPaint(left, globe);
        var panel = Add("UV panel", quad, PaintableMaterial(left), new(-2.6f, 1.32f, 0), new(2.1f));
        panel.Transform.Rotation = vertical;
        var sphere = Add("UV sphere", Shared.Sphere, PaintableMaterial(globe), new(0, 1.23f, 0), new(2.1f));
        _surfaces.Add(panel, left);
        _surfaces.Add(sphere, globe);

        _target = Own(new RenderTexture(Device, TextureSize, TextureSize, name: "GPU brush target"));
        _stamp = Own(new AdditiveBrushStamp(Device));
        var stamped = Add("GPU stamping", quad, Paint(Vector4.One, roughness: 0.62f, albedo: _target),
            new(2.6f, 1.32f, 0), new(2.1f));
        stamped.Transform.Rotation = vertical;
        Renderer.BeforeScene += RecordStamps;
    }

    private Material PaintableMaterial(DynamicTexture texture)
    {
        var material = Paint(Vector4.One, roughness: 0.54f, albedo: texture);
        material.AlphaMode = AlphaMode.Mask;
        material.AlphaCutoff = 0.45f;
        return material;
    }

    private static byte[] Grid()
    {
        var pixels = new byte[TextureSize * TextureSize * 4];
        for (var y = 0; y < TextureSize; y++)
        for (var x = 0; x < TextureSize; x++)
        {
            var index = (y * TextureSize + x) * 4;
            var grid = x % 32 < 2 || y % 32 < 2;
            pixels[index] = grid ? (byte)134 : (byte)215;
            pixels[index + 1] = grid ? (byte)165 : (byte)229;
            pixels[index + 2] = grid ? (byte)186 : (byte)238;
            pixels[index + 3] = 255;
        }
        return pixels;
    }

    private static void SeedPaint(DynamicTexture panel, DynamicTexture sphere)
    {
        var teal = new PaintBrush(14, 0.58f, 1, new(0.04f, 0.56f, 0.61f, 1));
        var coral = new PaintBrush(17, 0.64f, 1, new(0.96f, 0.29f, 0.12f, 1));
        var from = new Vector2(0.12f, 0.60f);
        panel.PaintAt(from, teal);
        for (var i = 1; i <= 36; i++)
        {
            var next = new Vector2(0.12f + i * 0.021f, 0.60f + 0.16f * MathF.Sin(i * 0.20f));
            panel.PaintStroke(from, next, teal);
            from = next;
        }
        panel.PaintAt(new(0.30f, 0.28f), coral);
        panel.PaintAt(new(0.66f, 0.29f), coral);
        sphere.PaintStroke(new(0, 0.64f), new(1, 0.64f), teal);
        sphere.PaintStroke(new(0, 0.36f), new(1, 0.36f), coral);
    }

    private void RecordStamps(CommandBuffer command)
    {
        if (!_stampPending) return;
        _stampPending = false;
        _target.BeginRendering(command, new(0.045f, 0.075f, 0.12f, 1));
        var colors = new Vector4[] { new(0.9f, 0.18f, 0.12f, 1), new(0.10f, 0.55f, 0.95f, 1), new(0.12f, 0.82f, 0.43f, 1) };
        for (var i = 0; i < colors.Length; i++)
        {
            var angle = -MathF.PI / 2 + i * MathF.Tau / 3;
            var center = new Vector2(0.5f) + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 0.16f;
            _stamp.Draw(command, _target, center, new PaintBrush(65, 0.23f, 0.92f, colors[i], PaintBlendMode.Additive));
        }
        _target.EndRendering(command);
    }

    protected override void OnUnload() => Renderer.BeforeScene -= RecordStamps;

    public override void KeyDown(Key key)
    {
        _mode = key switch
        {
            Key.Number1 => PaintBlendMode.Normal,
            Key.Number2 => PaintBlendMode.Additive,
            Key.Number3 => PaintBlendMode.Multiply,
            Key.Number4 => PaintBlendMode.Erase,
            _ => _mode,
        };
        _lastPainted = null;
    }

    public override void Update(float deltaSeconds)
    {
        if (!Options.Deterministic && App.Input.Mice.FirstOrDefault()?.IsButtonPressed(MouseButton.Left) == true
            && TryPointerRay(out var ray) && Scene.Raycast(ray, out var hit, precision: RaycastPrecision.Triangles)
            && _surfaces.TryGetValue(hit.Node, out var texture))
        {
            var brush = Brushes[(int)_mode];
            if (_lastPainted == hit.Node && Vector2.DistanceSquared(_lastUv, hit.TexCoord) < 0.09f)
                texture.PaintStroke(_lastUv, hit.TexCoord, brush);
            else
                texture.PaintAt(hit.TexCoord, brush, hit.Triangle);

            _lastPainted = hit.Node;
            _lastUv = hit.TexCoord;
        }
        else
        {
            _lastPainted = null;
        }
        DrawWorldLabel("Paintable quad", new(-2.6f, 2.56f, 0));
        DrawWorldLabel("Paintable sphere", new(0, 2.56f, 0));
        DrawWorldLabel("GPU additive stamps", new(2.6f, 2.56f, 0));
        DrawHint($"Hold left mouse  paint    1  Normal    2  Additive    3  Multiply    4  Erase     |     {_mode}");
    }
}
