using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

/// <summary>
/// The cable yard, away from the other stations: wires that only sag, a crate on a rope, a winch and a rope over a bar.
/// <see cref="CableYard"/> builds it when Y is pressed.
/// </summary>
internal sealed partial class PhysicsScene
{
    private CableYard _cables = null!;

    private void BuildCables()
    {
        var braid = Own(BraidTexture());
        _cables = _runtime.App.AddBehaviour<CableYard>(Scene.Root.Add(new Node("Cable yard")), yard =>
        {
            (yard.Cube, yard.Drum) = (Shared.Cube, Own(Mesh.Create(Device, MeshData.Cylinder(0.25f, 1))));
            yard.Paint = (color, metallic, roughness) => Paint(color, metallic, roughness);
            yard.Rope = Paint(Vector4.One, 0, 0.85f, braid);
        });
    }

    /// <summary>Two strands wound round each other: V runs along the rope, U around it.</summary>
    private Texture BraidTexture()
    {
        const int size = 64;
        var pixels = new byte[size * size * 4];
        for (var index = 0; index < size * size; index++)
        {
            var strand = 0.5f + 0.5f * MathF.Cos((index % size * 2f + index / size * 2f) / size * MathF.Tau);
            var shade = 0.45f + 0.55f * strand;
            (pixels[index * 4], pixels[index * 4 + 1], pixels[index * 4 + 2], pixels[index * 4 + 3]) = ((byte)(222 * shade), (byte)(178 * shade), (byte)(112 * shade), 255);
        }
        return new(Device, size, size, pixels, srgb: true, "Braid");
    }

    private void DrawCableLabels()
    {
        if (!_cables.IsOpen) return;
        DrawWorldLabel("STATIC WIRES", CableYard.Place + new Vector3(0, 3.7f, -2.4f));
        DrawWorldLabel(FormattableString.Invariant($"CRATE ON A ROPE  {_cables.Hanging.Tension:0} N"), CableYard.Place + new Vector3(-4.6f, 0.1f, 2.3f));
        DrawWorldLabel(FormattableString.Invariant($"WINCH  {_cables.Winch.Length:0.0} m"), CableYard.Place + new Vector3(0, 0.1f, 2.3f));
        DrawWorldLabel(_cables.IsCut ? "CUT ROPE" : "ROPE OVER A BAR", CableYard.Place + new Vector3(4.6f, 0.1f, 2.3f));
    }
}

/// <summary>
/// Hangs cables with <c>Scene.CreateCable</c> and drives them through <c>App.GetCable</c>. Y opens the yard or goes back,
/// G winds the winch in or out. J cuts the rope over the bar where it lies on it, then a wire.
/// </summary>
internal sealed class CableYard : KeyScript
{
    public static readonly Vector3 Place = new(0, 0, -60);
    private const float Out = 2.2f, In = 1;

    public Mesh Cube = null!, Drum = null!;
    public Material Rope = null!;
    public Func<Vector4, float, float, Material> Paint = null!;

    private readonly List<Node> _built = [];
    private Cable _bar = null!;
    private Cable? _wire;
    private Node _drum = null!;
    private (Vector3 Position, float Yaw, float Pitch) _view;

    public bool IsOpen => _built.Count > 0;
    public bool IsCut { get; private set; }
    public Cable Hanging { get; private set; } = null!;
    public Cable Winch { get; private set; } = null!;

    public override void Update(Time time)
    {
        if (Pressed(Key.Y))
        {
            if (IsOpen) Close();
            else Open();
        }
        if (!IsOpen) return;
        if (Pressed(Key.G))
        {
            Winch.Length = Winch.Length == Out ? In : Out;
            Log.Info(FormattableString.Invariant($"Cable demo: the winch goes to {Winch.Length:0.0} m, the rope pulls {Winch.Tension:0} N."));
        }
        if (Pressed(Key.J))
        {
            if (!IsCut) Cut();
            else if (_wire is not null) CutWire(_wire);
        }
        // The drum turns as much as the rope it winds.
        _drum.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2 + Winch.CurrentLength / 0.25f) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
    }

    private void Open()
    {
        var dark = Paint(new(0.13f, 0.21f, 0.28f, 1), 0.2f, 0.5f);
        var orange = Paint(new(0.90f, 0.38f, 0.07f, 1), 0, 0.5f);
        var blue = Paint(new(0.05f, 0.43f, 0.77f, 1), 0, 0.5f);
        var black = Paint(new(0.02f, 0.02f, 0.025f, 1), 0, 0.6f);
        Block("Floor", Paint(new(0.42f, 0.47f, 0.52f, 1), 0, 0.8f), new(0, -0.1f, 0), new(15, 0.2f, 6));

        // Wires that only sag: they cost nothing while their poles stand still.
        var poles = new[] { -6.6f, -2.2f, 2.2f, 6.6f };
        foreach (var x in poles)
        {
            Block("Pole", dark, new(x, 1.8f, -2.4f), new(0.14f, 3.6f, 0.14f));
            Block("Arm", dark, new(x, 3.3f, -2.4f), new(0.1f, 0.1f, 1));
        }
        for (var span = 0; span + 1 < poles.Length; span++)
            foreach (var z in new[] { -0.4f, 0, 0.4f })
                _wire = Hang("Wire", new(poles[span], 3.37f, -2.4f + z), new(poles[span + 1], 3.37f, -2.4f + z), new() { Mode = CableMode.Static, Slack = 0.15f + 0.1f * MathF.Abs(z), Radius = 0.018f }, black);

        Gantry(-4.6f, 1.3f);
        var crate = Block("Crate", orange, new(-3.6f, 1.5f, 0.6f), new(0.7f), new() { Motion = BodyMotion.Dynamic, Mass = 40, AngularDamping = 0.6f });
        // Starts to the side, so the crate swings.
        Hanging = Hang("Crate rope", new(-4.6f, 3, 0.6f), Vector3.Zero, new() { EndNode = crate.Id.ToString(), EndNodeOffset = new(0, 0.5f, 0), Slack = 0, Radius = 0.035f }, Rope);

        Gantry(0, 1.3f);
        _drum = Add(new Node("Drum", Drum, blue), new(0, 3.2f, 0.6f), new(1, 0.6f, 1));
        var load = Block("Winch load", blue, new(0, 0.55f, 0.6f), new(0.6f), new() { Motion = BodyMotion.Dynamic, Mass = 60, AngularDamping = 0.6f });
        Winch = Hang("Winch rope", new(0, 3, 0.6f), Vector3.Zero, new() { EndNode = load.Id.ToString(), EndNodeOffset = new(0, 0.5f, 0), Length = Out, Radius = 0.035f }, Rope);
        Winch.ReelSpeed = 1;

        foreach (var x in new[] { 3.4f, 5.8f }) Block("Post", dark, new(x, 1.3f, 0.6f), new(0.14f, 2.6f, 0.14f));
        Block("Bar", orange, new(4.6f, 1.2f, 0.6f), new(0.3f, 0.3f, 1.6f));
        foreach (var z in new[] { -0.1f, 1.3f }) Block("Bar leg", dark, new(4.6f, 0.52f, z), new(0.12f, 1.05f, 0.12f));
        _bar = Hang("Rope over the bar", new(3.4f, 2.55f, 0.6f), new(5.8f, 2.55f, 0.6f), new() { Slack = 0, Segments = 32, Radius = 0.035f }, Rope);
        // Tight at first, then let out until it lies on the bar.
        _bar.Length = 4.2f;
        IsCut = false;

        var camera = Scene.MainCamera;
        _view = (camera.Position, camera.Yaw, camera.Pitch);
        camera.Position = Place + new Vector3(0, 3.6f, 8.6f);
        camera.LookAt(Place + new Vector3(0, 1.4f, 0));
        Log.Info($"Cable demo: Behaviour hung {_built.Count(node => App.GetCable(node) is not null)} cables.");

        void Gantry(float x, float half)
        {
            foreach (var side in new[] { -half, half }) Block("Post", dark, new(x + side, 1.6f, 0.6f), new(0.14f, 3.2f, 0.14f));
            Block("Beam", dark, new(x, 3.2f, 0.6f), new(2 * half, 0.14f, 0.14f));
        }
    }

    private void Cut()
    {
        var at = _bar.NearestPoint(Place + new Vector3(4.6f, 1.35f, 0.6f), out _);
        var half = _bar.Cut(at / (float)(_bar.Points.Length - 1))!;
        _built.Add(half);
        IsCut = true;
        Log.Info(FormattableString.Invariant($"Cable demo: cut the rope into {_bar.Length:0.0} m and {App.GetCable(half)!.Length:0.0} m."));
    }

    private void CutWire(Cable wire)
    {
        _wire = null;
        _built.Add(wire.Cut()!);
        Log.Info($"Cable demo: cut a wire, now {wire.Settings.Mode}.");
    }

    private void Close()
    {
        foreach (var node in _built) App.Destroy(node);
        _built.Clear();
        Log.Info("Cable demo: Behaviour removed the yard.");
        (Scene.MainCamera.Position, Scene.MainCamera.Yaw, Scene.MainCamera.Pitch) = _view;
    }

    private Cable Hang(string name, Vector3 start, Vector3 end, CableSettings settings, Material material)
    {
        var node = Scene.CreateCable(name, Place + start, Place + end, settings, material);
        _built.Add(node);
        return App.GetCable(node)!;
    }

    // Nodes built in code get their bodies as soon as they join the running scene.
    private Node Block(string name, Material material, Vector3 position, Vector3 size, BodySettings? body = null) =>
        Add(new Node(name, Cube, material), position, size, body ?? new());

    private Node Add(Node node, Vector3 position, Vector3 size, BodySettings? body = null)
    {
        node.Components = node.Components! with { Body = body };
        (node.Transform.Position, node.Transform.Scale) = (Place + position, size);
        _built.Add(node);
        return App.Spawn(node);
    }
}
