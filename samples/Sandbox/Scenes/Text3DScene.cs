using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class Text3DScene : DemoScene
{
    private static readonly Lazy<WorldTextFont> Font = new(() => WorldTextFont.FromFile(SystemFonts.FindDefault()));
    private readonly List<WorldText> _styled = [];
    private bool _effects = true;

    public override string Name => "text3d";
    public override string Description => "Testo SDF nel mondo con billboard, dimensione in pixel, contorno e ombra.";

    protected override void OnLoad()
    {
        PlaceCamera(new(3.35f, 2.9f, 7.5f), new(0, 1.15f, -0.5f));
        AddGround(new(0.33f, 0.37f, 0.43f, 1), checkered: false);
        var board = Paint(new(0.035f, 0.095f, 0.13f, 1), roughness: 0.85f);
        Add("Sign", Shared.Cube, board, new(0, 2.08f, -2.2f), new(4.7f, 1.05f, 0.2f));
        foreach (var x in new[] { -1.9f, 1.9f })
            Add("Support", Shared.Cube, board, new(x, 0.95f, -2.2f), new(0.1f, 1.9f, 0.13f));
        Scene.WorldTexts.Add(new WorldText(Anchor("Sign lettering", new(0, 2.32f, -2.09f)), Font.Value, "GALLERIA 3D")
        {
            Orientation = WorldTextOrientation.Plane,
            Alignment = TextAlign.Center,
            Size = 0.64f,
            Color = new(0.83f, 0.96f, 1, 1),
        });

        Exhibit("Billboard", Shared.Sphere, new(-2.2f, 0.52f, 0.6f), new(0.15f, 0.64f, 0.74f, 1), 0);
        Exhibit("32 px", Shared.Cube, new(0, 0.55f, 1.6f), new(1, 0.32f, 0.08f, 1), 32);
        Exhibit("32 px", Shared.Sphere, new(2.4f, 0.52f, -1.0f), new(0.72f, 0.28f, 0.65f, 1), 32);
    }

    private Node Anchor(string name, Vector3 position)
    {
        var node = Scene.Root.Add(new Node(name));
        node.Transform.Position = position;
        return node;
    }

    private void Exhibit(string text, Mesh mesh, Vector3 position, Vector4 color, float pixels)
    {
        Add(text, mesh, Paint(color, 0.15f, 0.35f), position);
        var label = new WorldText(Anchor(text + " label", position + Vector3.UnitY * 0.88f), Font.Value, text)
        {
            Alignment = TextAlign.Center,
            Size = 0.44f,
            ScreenSize = pixels,
            Color = new(1, 0.95f, 0.78f, 1),
            OutlineWidth = 0.07f,
            ShadowColor = new(0.06f, 0.13f, 0.26f, 0.85f),
            ShadowOffset = new(0.06f, 0.08f),
        };
        _styled.Add(label);
        Scene.WorldTexts.Add(label);
    }

    public override void KeyDown(Key key)
    {
        if (key != Key.T) return;
        _effects = !_effects;
        foreach (var label in _styled)
        {
            label.OutlineWidth = _effects ? 0.07f : 0;
            label.ShadowColor = _effects ? new(0.06f, 0.13f, 0.26f, 0.85f) : Vector4.Zero;
        }
    }

    public override void Update(float deltaSeconds) => DrawHint("T  Contorno e ombra    WASD + mouse  Esplora");
}
