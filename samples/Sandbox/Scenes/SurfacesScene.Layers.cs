using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// The Dynamic layers bay, behind the overview camera (P flies there): a toy car of several parts, a ball and a panel,
/// each with a paint, a dirt and a foam layer over its material. <see cref="DynamicLayersDemo"/> draws on the layer
/// textures in world space, so one stroke crosses part boundaries and UV seams.
/// </summary>
internal sealed partial class SurfacesScene
{
    private static readonly Vector3 LayersOrigin = new(0, 0, 16);
    private DynamicLayersDemo _layers = null!;
    private bool _layersView;

    /// <summary>Free colour: white, so the tint a brush writes is the colour that shows.</summary>
    internal static readonly DynamicLayer PaintLayer = new() { Name = "Paint", Color = Vector4.One, Roughness = 0.3f, Metallic = 0.1f };
    internal static readonly DynamicLayer DirtLayer = new()
    {
        Name = "Dirt", Color = new(0.16f, 0.105f, 0.06f, 1), Roughness = 0.97f, Coverage = 0.85f,
        Pattern = LayerPattern.Splotches, Seed = 11, Scale = 2.2f,
    };
    internal static readonly DynamicLayer FoamLayer = new() { Name = "Foam", Color = new(0.92f, 0.94f, 0.97f, 1), Roughness = 0.55f, Opacity = 0.95f };

    private void AddLayersBay()
    {
        Vector3 At(float x, float y, float z) => LayersOrigin + new Vector3(x, y, z);
        var floor = Paint(new(0.2f, 0.22f, 0.24f, 1), roughness: 0.85f);
        var tyre = Paint(new(0.03f, 0.03f, 0.035f, 1), roughness: 0.8f);
        var bay = Scene.Root.Add(new Node("Dynamic layers bay"));
        var floorNode = bay.Add(new Node("Bay floor", Shared.Cube, floor));
        floorNode.Transform.Position = At(0, -0.05f, 0);
        floorNode.Transform.Scale = new(9, 0.1f, 7);

        // The car body is clear-coated (the layered material path), the ball normal mapped, the panel plain.
        var carPaint = Paint(new(0.75f, 0.77f, 0.8f, 1), metallic: 0.2f, roughness: 0.45f);
        carPaint.Layers = new MaterialLayers { ClearCoat = 1, ClearCoatRoughness = 0.06f };
        var ballPaint = Own(Renderer.CreateMaterial(Shared.White, new(0.85f, 0.85f, 0.82f, 1), normalMap: Shared.Bumps));
        ballPaint.Roughness = 0.5f;
        var panelPaint = Paint(new(0.62f, 0.64f, 0.66f, 1), metallic: 0.3f, roughness: 0.35f);

        var dirty = new DynamicLayersSettings { Resolution = 512, Layers = [PaintLayer, DirtLayer, FoamLayer] };
        var car = bay.Add(new Node("Car"));
        car.Transform.Position = At(0.4f, 0, 0);
        car.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.35f);
        Part(car, "Body", Shared.Cube, carPaint, new(0, 0.62f, 0), new(2.4f, 0.55f, 1.15f), dirty);
        Part(car, "Cabin", Shared.Cube, carPaint, new(-0.15f, 1.12f, 0), new(1.3f, 0.48f, 1.0f),
            dirty with { Resolution = 256, Layers = [PaintLayer, DirtLayer with { Seed = 12 }, FoamLayer] });
        var wheel = Own(Mesh.Create(Device, MeshData.Cylinder(0.3f, 0.22f)));
        foreach (var (x, z) in new[] { (-0.8f, 0.58f), (0.8f, 0.58f), (-0.8f, -0.58f), (0.8f, -0.58f) })
        {
            var node = car.Add(new Node("Wheel", wheel, tyre));
            node.Transform.Position = new(x, 0.3f, z);
            node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        }

        Part(bay, "Ball", Shared.Sphere, ballPaint, At(-2.7f, 0.6f, 0.4f), new(1.2f), new DynamicLayersSettings
        {
            Resolution = 256, Layers = [PaintLayer with { Coverage = 1 }, DirtLayer with { Coverage = 0.6f, Seed = 3, Scale = 3 }, FoamLayer],
        });
        // The panel's grime repeats a texture across its layer (Texture and Tiling).
        Part(bay, "Panel", Shared.Cube, panelPaint, At(3.3f, 1.0f, -0.9f), new(1.6f, 2.0f, 0.08f), new DynamicLayersSettings
        {
            Resolution = 256,
            Layers = [PaintLayer, DirtLayer with { Name = "Grime", Coverage = 0.75f, Pattern = LayerPattern.Uniform, Texture = "Assets/checker.png", Tiling = 6 }, FoamLayer],
        });
        AddPointLight(At(0, 3.2f, 2.2f), new(6, 5.6f, 5), 9, "Bay light");

        _layers = _runtime.App.AddBehaviour<DynamicLayersDemo>(bay.Add(new Node("Dynamic layers demo")));
        _layers.Bay = bay;
        _layers.Car = car;
        _layers.SweepFrom = At(-1.4f, 0.75f, 2.6f);
        _layers.SweepTo = At(2.2f, 0.75f, 1.8f);

        void Part(Node parent, string name, Mesh mesh, Material material, Vector3 position, Vector3 scale, DynamicLayersSettings settings)
        {
            var node = parent.Add(new Node(name, mesh, material));
            node.Transform.Position = position;
            node.Transform.Scale = scale;
            node.Components = node.Components! with { DynamicLayers = settings };
        }
    }

    private void SetLayersView(bool on)
    {
        if (on == _layersView) return;
        if (on)
        {
            SetComparisonView(false);
            SetLodsView(false);
            SetHallView(false);
        }
        _layersView = on;
        _layers.Active = on;
        if (on) PlaceCamera(LayersOrigin + new Vector3(0.2f, 2.6f, 5.6f), LayersOrigin + new Vector3(0, 0.7f, 0));
        else PlaceOverviewCamera();
    }
}

/// <summary>
/// Example script for Dynamic layers, presented as cleaning and repainting: hold the left mouse button to spray where
/// the pointer meets a layered mesh. 1 washes dirt and foam off, 2 sprays soap foam, 3 paints, 4 strips the paint,
/// K picks the next colour, R resets every surface and A sweeps a wash across the car. Each tool is a
/// <see cref="PaintBrush"/> on one layer's <see cref="DynamicTexture"/>, stamped in world space with
/// <see cref="DynamicLayerSurface.PaintSphere"/>; coverage percentages show in <see cref="Hint"/>.
/// </summary>
internal sealed class DynamicLayersDemo : KeyScript
{
    private enum Tool { Wash, Soap, Paint, Strip }

    private const int PaintIndex = 0, DirtIndex = 1, FoamIndex = 2;
    private const float Radius = 0.25f;
    private static readonly (string Name, Vector4 Color)[] Colors =
        [("red", new(0.7f, 0.04f, 0.03f, 1)), ("blue", new(0.03f, 0.18f, 0.7f, 1)), ("yellow", new(0.9f, 0.62f, 0.05f, 1)), ("green", new(0.06f, 0.45f, 0.12f, 1))];
    private Tool _tool;
    private int _color;
    private float _sweep = -1;

    public bool Active { get; set; }
    public Ray? PointerRay { get; set; }
    public Node Bay { get; set; } = null!;
    public Node Car { get; set; } = null!;
    public Vector3 SweepFrom { get; set; }
    public Vector3 SweepTo { get; set; }
    public string Hint { get; private set; } = "";

    public override void Update(Time time)
    {
        if (!Active) return;
        if (Pressed(Key.Number1)) Select(Tool.Wash);
        if (Pressed(Key.Number2)) Select(Tool.Soap);
        if (Pressed(Key.Number3)) Select(Tool.Paint);
        if (Pressed(Key.Number4)) Select(Tool.Strip);
        if (Pressed(Key.K))
        {
            _color = (_color + 1) % Colors.Length;
            Log.Info($"Dynamic layers demo: colour {Colors[_color].Name}");
        }
        if (Pressed(Key.R))
        {
            foreach (var surface in Scene.DynamicLayerSurfaces(Bay)) surface.Reset();
            Log.Info("Dynamic layers demo: reset");
        }
        if (Pressed(Key.A) && _sweep < 0)
        {
            _sweep = 0;
            Log.Info("Dynamic layers demo: sweep");
        }

        var dt = MathF.Min(time.Delta, 0.1f);
        if (_sweep >= 0)
        {
            // A wash travels across the car in one second, aimed at the body, through the body and the cabin alike.
            _sweep = MathF.Min(_sweep + dt, 1);
            var nozzle = Vector3.Lerp(SweepFrom, SweepTo, _sweep);
            var target = Car.Find("Body")!.WorldMatrix.Translation;
            Spray(new Ray(nozzle, Vector3.Normalize(target - nozzle)), Tool.Wash, 1);
            if (_sweep >= 1)
            {
                _sweep = -1;
                Log.Info($"Dynamic layers demo: sweep done, dirt {Coverage(DirtIndex):P0}");
            }
        }
        var held = Input.Mice.FirstOrDefault()?.IsButtonPressed(MouseButton.Left) == true;
        if (held && PointerRay is { } ray) Spray(ray, _tool, Math.Clamp(dt * 6, 0, 1));
        Hint = FormattableString.Invariant(
            $"P Back  1 Wash  2 Soap  3 Paint  4 Strip  K Colour ({Colors[_color].Name})  R Reset  A Sweep  Hold click: {_tool}   Dirt {Coverage(DirtIndex):P0}  Foam {Coverage(FoamIndex):P0}  Paint {Coverage(PaintIndex):P0}");
    }

    private void Select(Tool tool)
    {
        _tool = tool;
        Log.Info($"Dynamic layers demo: {tool.ToString().ToLowerInvariant()}");
    }

    /// <summary>Stamps a 25 cm sphere where <paramref name="ray"/> meets a layered mesh, on every surface it reaches.</summary>
    private void Spray(Ray ray, Tool tool, float strength)
    {
        if (!Scene.Raycast(ray, out var hit, precision: RaycastPrecision.Triangles) || App.GetDynamicLayers(hit.Node) is null) return;
        foreach (var surface in Scene.DynamicLayerSurfaces(hit.Point, Radius, Bay))
        {
            switch (tool)
            {
                case Tool.Wash:
                    var water = new PaintBrush(1, 0.3f, strength * 0.5f, Vector4.One, PaintBlendMode.Erase);
                    surface.PaintSphere(DirtIndex, hit.Point, Radius, water, ray.Direction);
                    surface.PaintSphere(FoamIndex, hit.Point, Radius, water, ray.Direction);
                    break;
                case Tool.Soap:
                    surface.PaintSphere(FoamIndex, hit.Point, Radius, new PaintBrush(1, 0.2f, strength * 0.5f, Vector4.One), ray.Direction);
                    break;
                case Tool.Paint:
                    surface.PaintSphere(PaintIndex, hit.Point, Radius, new PaintBrush(1, 0.4f, strength, Colors[_color].Color), ray.Direction);
                    break;
                default:
                    surface.PaintSphere(PaintIndex, hit.Point, Radius, new PaintBrush(1, 0.4f, strength, Vector4.One, PaintBlendMode.Erase), ray.Direction);
                    break;
            }
        }
    }

    /// <summary>Coverage of one layer over every surface of the bay, weighted by their texel counts.</summary>
    private float Coverage(int layer)
    {
        double texels = 0, covered = 0;
        foreach (var surface in Scene.DynamicLayerSurfaces(Bay))
        {
            texels += surface.Texels.Count;
            covered += surface.Layers[layer].Coverage * (double)surface.Texels.Count;
        }
        return texels == 0 ? 0 : (float)(covered / texels);
    }
}
