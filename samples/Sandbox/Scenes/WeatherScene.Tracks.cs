using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

/// <summary>
/// The snow field of key T: a car and a walker cross fresh snow and leave tracks, a crate and a ball lie in it, and a
/// script writes a ring of its own. T again looks at the mud floor of the shelter, a mesh that takes marks. <see cref="SnowTracksScript"/> makes and changes all of it.
/// </summary>
internal sealed partial class WeatherScene
{
    private static readonly Vector2 SnowField = new(26, -27);
    private SnowTracksScript? _tracks;
    private bool _mudView = true;

    private void VisitSnowField()
    {
        if (_tracks is null)
        {
            var node = Scene.Root.Add(new Node("Snow field"));
            node.Transform.Position = OnSnow(0, 0);
            _tracks = _runtime.App.AddBehaviour<SnowTracksScript>(node);
        }
        _mudView = !_mudView;
        Scene.Rendering.TimeOfDay!.Hour = 9.2;
        if (_mudView) PlaceCamera(new(-6.2f, 1.9f, 2.6f), new(-4.1f, 0.1f, -0.9f));
        else PlaceCamera(OnSnow(-3.2f, 6.6f) + new Vector3(0, 3.2f, 0), OnSnow(1.6f, -0.6f));
        Renderer.ResetCloudHistory();
        Scene.Rendering.Fog.ResetHistory();
    }

    private Vector3 OnSnow(float x, float z)
    {
        Vector2 at = SnowField + new Vector2(x, z);
        return new(at.X, Renderer.Terrain!.Heightfield.GetHeight(at.X, at.Y), at.Y);
    }
}

/// <summary>
/// Turns the ground marks on, lets fresh snow lie and sends a car and a walker across it. C smooths the snow around the
/// walker, R writes a ring, and X lets it snow hard enough to fill all marks in.
/// </summary>
internal sealed class SnowTracksScript : KeyScript
{
    private static readonly WeatherProfile Fresh = new()
    {
        CloudCoverage = 0.35f, CloudDarkness = 0.05f, Wind = new(1.5f, 0.5f), SnowCover = 1, FogDensity = 0.0015f, SunIntensity = 0.95f,
    };

    private readonly List<IDisposable> _owned = [];
    private Heightfield _field = null!;
    private Vehicle _car = null!;
    private VehicleVisual _visual = null!;
    private CharacterController _walker = null!;
    private Node _carNode = null!, _figure = null!, _crate = null!, _ball = null!;
    private Vector3 _center;
    private float _depthBehind;
    private GroundMarkStats _stats;

    public override void Start()
    {
        _center = Node.WorldMatrix.Translation;
        _field = App.TerrainHeightfield!;
        Scene.Weather!.SetProfile(Fresh, 0);
        Scene.GroundMarks.Settings = new() { Enabled = true, Range = 24 };
        // The ground needs a collider for the car and the walker; the marks come from the picture's snow.
        App.Physics.CreateHeightfield(_field);

        _carNode = Node.Parent!.Add(new Node("Snow car"));
        _car = Own(new Vehicle(App.Physics, VehicleDescription.Sedan(), On(4.6f, 9, 0.35f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.25f)));
        _car.Body.LinearVelocity = Vector3.Transform(new(0, 0, -5), _car.Body.Rotation);
        _visual = Own(new VehicleVisual(App.Graphics, App.Renderer, _car, _carNode, new(0.75f, 0.09f, 0.05f, 1)));

        _walker = App.Physics.CreateCharacter(new CharacterOptions(), On(-0.9f, 4.4f, 0.05f));
        _figure = Node.Parent!.Add(new Node("Walker"));
        var coat = Paint(new(0.08f, 0.2f, 0.34f, 1));
        var body = _figure.Add(new Node("Coat", Own(Mesh.Create(App.Graphics, MeshData.Capsule(0.24f, 1.3f))), coat));
        body.Transform.Position = new(0, 0.9f, 0);
        var head = _figure.Add(new Node("Head", Own(Mesh.Create(App.Graphics, MeshData.Sphere(0.15f))), Paint(new(0.8f, 0.56f, 0.42f, 1))));
        head.Transform.Position = new(0, 1.68f, 0);

        var wood = Paint(new(0.42f, 0.25f, 0.11f, 1));
        _crate = Drop("Snow crate", MeshData.Cube(0.8f), wood, new() { Motion = BodyMotion.Dynamic, BoxSize = new(0.8f), Mass = 30 }, On(-2.6f, 1.2f, 0.6f));
        _ball = Drop("Snow ball", MeshData.Sphere(0.35f), Paint(new(0.9f, 0.55f, 0.05f, 1)),
            new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Radius = 0.35f, Mass = 12 }, On(-3.4f, -3, 0.5f));
        App.GetBody(_ball)!.LinearVelocity = new(2.4f, 0, 0.9f);
        Ring();
        Mud();
    }

    /// <summary>A mesh takes marks with the renderer's Ground marks and a surface that is soft.</summary>
    private void Mud()
    {
        App.Surfaces.Types.Register("Mud", new() { Tag = "Soft", Marks = SurfaceMarks.Mud });
        var middle = new Vector3(-4.4f, 0.2f, -0.5f);
        var floor = new Node("Mud floor", Own(Mesh.Create(App.Graphics, MeshData.Cube())), Paint(new(0.12f, 0.075f, 0.04f, 1)));
        floor.Transform.Position = middle;
        floor.Transform.Scale = new(5.2f, 0.06f, 4);
        floor.Components = floor.Components! with { Body = new() { BoxSize = Vector3.One, Surface = "Mud" } };
        App.Spawn(floor);
        App.GetMeshRenderer(floor)!.GroundMarks = true;
        // What keeps the snow off the ground has to be a collider.
        var roof = new Node("Shelter roof") { Components = new() { Body = new() { BoxSize = new(6.6f, 0.2f, 6) } } };
        roof.Transform.Position = middle + new Vector3(0, 3, 0);
        App.Spawn(roof);

        var ground = middle + new Vector3(0, 0.03f, 0);
        for (var step = 0; step < 6; step++)
            Scene.GroundMarks.Stamp(new(ground + new Vector3(-1.5f + step * 0.5f, 0, step % 2 * 0.24f + 0.5f), new(0.12f, 0.3f)) { Shape = GroundStampShape.Foot, Angle = -MathF.PI / 2 });
        Scene.GroundMarks.Track(ground + new Vector3(-1.6f, 0, -0.4f), ground + new Vector3(1.8f, 0, 0.1f), 0.2f, tread: 0.16f);
        Scene.GroundMarks.Stamp(new(ground + new Vector3(-0.2f, 0, 1.2f), new(0.5f, 0.35f)));
    }

    public override void Update(Time time)
    {
        var speed = _car.Body.LinearVelocity.Length();
        _car.Throttle = speed < 5 ? 0.5f : 0;
        _car.Steering = 0.16f;
        _walker.Move(new Vector3(0.45f, 0, -1.35f), time.Delta);
        _figure.Transform.Position = _walker.FootPosition;
        _car.Body.GetInterpolatedPose(App.Physics.Alpha, out var position, out var rotation);
        (_carNode.Transform.Position, _carNode.Transform.Rotation) = (position, rotation);
        _visual.Update();

        if (Pressed(Key.C)) Scene.GroundMarks.Clear(_walker.FootPosition, 3);
        if (Pressed(Key.R)) Ring();
        if (Pressed(Key.X))
        {
            Scene.Weather!.SetPreset(WeatherPreset.Snow, 1);
            Scene.GroundMarks.Settings = Scene.GroundMarks.Settings with { SnowfallFill = 1.2f };
        }
        if (Scene.GroundMarks.Stats is { Tiles: > 0 } stats) _stats = stats;
        _depthBehind = MathF.Max(_depthBehind, Scene.GroundMarks.DepthAt(_car.WheelStates[^1].ContactPoint));
    }

    /// <summary>A ring of short tracks, as a script draws any line it likes.</summary>
    private void Ring()
    {
        var from = Point(0);
        for (var i = 1; i <= 32; i++)
        {
            var to = Point(i * MathF.Tau / 32);
            Scene.GroundMarks.Track(from, to, 0.22f, pressure: 0.8f);
            from = to;
        }

        Vector3 Point(float angle) => On(1.3f + 0.9f * MathF.Cos(angle), 3.2f + 0.9f * MathF.Sin(angle));
    }

    public override void Stop()
    {
        Log.Info(FormattableString.Invariant($"Ground marks demo: {_stats.Tiles} tiles, wheels {_depthBehind * 100:F0} cm deep, {_stats.Milliseconds:F2} ms in the last frame."));
        _walker.Destroy();
        for (var i = _owned.Count - 1; i >= 0; i--) _owned[i].Dispose();
    }

    private Vector3 On(float x, float z, float above = 0) =>
        new(_center.X + x, _field.GetHeight(_center.X + x, _center.Z + z) + above, _center.Z + z);

    private Node Drop(string name, MeshData shape, Material material, BodySettings body, Vector3 position)
    {
        var node = new Node(name, Own(Mesh.Create(App.Graphics, shape)), material) { };
        node.Components = (node.Components ?? new()) with { Body = body };
        node.Transform.Position = position;
        return App.Spawn(node);
    }

    private Material Paint(Vector4 color) => Own(App.Renderer.CreateMaterial(_white ??= Own(Texture.SolidColor(App.Graphics, Vector4.One, srgb: true)), color));
    private Texture? _white;

    private T Own<T>(T resource) where T : IDisposable
    {
        _owned.Add(resource);
        return resource;
    }
}
