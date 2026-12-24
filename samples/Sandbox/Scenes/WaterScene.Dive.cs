using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// Dives the camera at a sunken colonnade out at sea. K goes on from above the water to the waterline, to the sea bed and
/// back to the quay; L switches the light patterns on the bed; C makes the water clear or murky; N mutes or restores the
/// muffled sound. The colonnade is built at the first dive. Everything goes through <c>App</c> and <c>Scene</c>:
/// <c>Scene.Underwater</c> says when the camera goes under and how deep it is, and the Water component of the sea holds
/// what it sees there.
/// </summary>
internal sealed class Diver : KeyScript
{
    internal enum Station { Quay, Above, Waterline, Below }

    private const float Bed = -6.5f;
    private static readonly Vector3 Place = new(40, 0, -60);

    private WaterBody _sea = null!;
    private Node? _colonnade;
    private (Vector3 Position, Vector3 Target) _quay;
    private (Quaternion Sun, WaterSettings Sea, WeatherPreset Weather) _before;

    public Station At { get; private set; }

    public string Status => Scene.Underwater is { IsSubmerged: true } under
        ? FormattableString.Invariant($"{under.Depth:0.0} m under") : "above the water";

    public override void Start()
    {
        _sea = App.GetWater(Scene.Root.Find("Sea")!)!;
        Scene.Underwater.Entered += water => Log.Info($"Dive demo: the camera went into {water.Node.Name}");
        Scene.Underwater.Left += water => Log.Info($"Dive demo: the camera came out of {water.Node.Name}");
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.K)) Go((Station)(((int)At + 1) % 4));
        if (At == Station.Quay) return;
        if (Pressed(Key.L)) Change(under => under with { Caustics = under.Caustics > 0 ? 0 : 1 });
        if (Pressed(Key.C)) Change(under => under with { Density = under.Density > 0.5f ? 0.5f : 1.5f });
        if (Pressed(Key.N)) Change(under => under with { MuffleSound = !under.MuffleSound });

        void Change(Func<UnderwaterSettings, UnderwaterSettings> change)
        {
            var under = change(_sea.Settings.Underwater);
            _sea.Settings = _sea.Settings with { Underwater = under };
            Log.Info(FormattableString.Invariant(
                $"Dive demo: the water is {(under.Density > 1 ? "murky" : "clear")}, density {under.Density:0.0}, caustics {(under.Caustics > 0 ? "on" : "off")}, sound {(under.MuffleSound ? "muffled" : "clear")}"));
        }
    }

    // After the scripts, so the camera rides the surface as it is now.
    public override void LateUpdate(Time time)
    {
        if (At == Station.Quay) return;
        var camera = Scene.MainCamera;
        var (position, target) = At switch
        {
            Station.Above => (new Vector3(0, 4.2f, 10), new Vector3(0, -3, -1.5f)),
            Station.Waterline => (new Vector3(0.5f, 0, 9), new Vector3(0, -0.7f, 0)),
            _ => (new Vector3(-1.8f, -5.2f, 7.5f), new Vector3(1.0f, -2.2f, 0)),
        };
        position += Place;
        if (At == Station.Waterline) position.Y = _sea.GetHeight(position.X, position.Z);
        camera.Position = position;
        camera.LookAt(target + Place);
    }

    private void Go(Station stop)
    {
        var camera = Scene.MainCamera;
        var sun = Scene.SunNode!;
        if (At == Station.Quay)
        {
            _quay = (camera.Position, camera.Position + camera.Forward);
            _before = (sun.Transform.Rotation, _sea.Settings, Scene.Weather!.Preset);
            _colonnade ??= Build();
            // Noon, with a sun high enough to reach the bed. A script knows the height of Gerstner waves exactly, where it
            // has only the strongest waves of the realistic sea, so the camera can ride the waterline.
            sun.PointAlong(new Vector3(-0.75f, -1, 0.3f));
            Scene.Weather.SetPreset(WeatherPreset.Clear, 0);
            _sea.Settings = _sea.Settings with
            {
                Preset = WaterPreset.Gerstner, Absorption = new(0.32f, 0.075f, 0.045f), DeepColor = new(0.02f, 0.16f, 0.21f),
                Underwater = new() { Caustics = 1, CausticsDepth = 14, Density = 1 },
            };
        }
        At = stop;
        if (stop == Station.Quay)
        {
            camera.Position = _quay.Position;
            camera.LookAt(_quay.Target);
            sun.Transform.Rotation = _before.Sun;
            _sea.Settings = _before.Sea;
            Scene.Weather!.SetPreset(_before.Weather, 0);
        }
        Log.Info($"Dive demo: {stop}, {Status}");
    }

    /// <summary>A sandy bed with rocks and columns; one column reaches out of the water and catches the light it mirrors.</summary>
    private Node Build()
    {
        var root = App.Spawn(new Node("Colonnade"));
        root.Transform.Position = Place;
        var sand = Material(new(0.72f, 0.62f, 0.44f, 1), 0.95f);
        var stone = Material(new(0.66f, 0.64f, 0.58f, 1), 0.8f);
        var rock = Material(new(0.26f, 0.27f, 0.25f, 1), 0.9f);
        var coral = Material(new(0.85f, 0.28f, 0.22f, 1), 0.7f);
        var cube = App.CreateMesh(MeshData.Cube());
        var ball = App.CreateMesh(MeshData.Sphere());
        var drum = App.CreateMesh(MeshData.Cylinder());
        root.Add(new Node("Sea bed", App.CreateMesh(SandBed()), sand));
        foreach (var (x, z, height) in new[] { (-3.2f, -2f, 4.6f), (0f, -2f, 5.2f), (3.2f, -2f, 8.4f), (-3.2f, 2.5f, 1.6f), (3.2f, 2.5f, 4.4f) })
        {
            Part("Column", drum, stone, new(x, Bed + height / 2, z), new(0.8f, height, 0.8f));
            Part("Column foot", cube, stone, new(x, Bed + 0.15f, z), new(1.15f, 0.4f, 1.15f));
            Part("Column head", cube, stone, new(x, Bed + height, z), new(1.05f, 0.22f, 1.05f));
        }
        Part("Beam", cube, stone, new(-1.6f, Bed + 5.1f, -2), new(4.4f, 0.4f, 0.8f)).Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.13f);
        // Its underside catches the light that the waves mirror up.
        Part("Slab", cube, stone, new(2.7f, Bed + 8.7f, -2), new(3.4f, 0.3f, 3)).Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.12f);
        Part("Fallen column", drum, stone, new(0.4f, Bed + 0.42f, 3.4f), new(0.8f, 3.6f, 0.8f)).Transform.Rotation =
            Quaternion.CreateFromYawPitchRoll(0.5f, 0, MathF.PI / 2);
        foreach (var (x, z, size) in new[] { (-6.5f, 0.5f, 2.4f), (6.8f, -1f, 3.1f), (-4.8f, -6f, 3.4f), (5.2f, 4.4f, 1.2f), (-2f, 5f, 0.8f) })
            Part("Rock", ball, rock, new(x, Bed + size * 0.12f, z), new(size, size * 0.7f, size * 0.85f));
        foreach (var (x, z, size) in new[] { (-5.4f, 2.4f, 0.5f), (-4.9f, 2.9f, 0.34f), (4.4f, 3.7f, 0.42f), (1.6f, 0.6f, 0.36f), (-1.4f, 4.6f, 0.3f) })
            Part("Coral", ball, coral, new(x, Bed + size * 0.7f, z), new(size, size * 1.5f, size));
        return root;

        Node Part(string name, Mesh mesh, Material material, Vector3 position, Vector3 scale)
        {
            var node = root.Add(new Node(name, mesh, material));
            node.Transform.Position = position;
            node.Transform.Scale = scale;
            return node;
        }

        Material Material(Vector4 color, float roughness)
        {
            var material = App.CreateMaterial(color);
            material.Roughness = roughness;
            return material;
        }
    }

    private static MeshData SandBed()
    {
        const int side = 96;
        const float spacing = 0.75f;
        var mesh = new MeshData();
        for (var row = 0; row <= side; row++)
        for (var column = 0; column <= side; column++)
        {
            var (x, z) = ((column - side / 2) * spacing, (row - side / 2) * spacing);
            var height = Bed + 0.16f * MathF.Sin(x * 0.7f + 0.5f * MathF.Sin(z * 0.4f)) + 0.35f * MathF.Sin(z * 0.17f + x * 0.11f);
            mesh.Vertices.Add(new Vertex(new Vector3(x, height, z), Vector3.UnitY, new Vector2(x, z) * 0.25f, new Vector4(1, 0, 0, 1)));
        }
        for (var row = 0; row < side; row++)
        for (var column = 0; column < side; column++)
        {
            var a = (uint)(row * (side + 1) + column);
            var b = a + side + 1;
            mesh.Indices.AddRange([a, b, a + 1, a + 1, b, b + 1]);
        }
        mesh.ComputeNormals();
        return mesh;
    }
}
