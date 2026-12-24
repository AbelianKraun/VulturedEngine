using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// The wind field behind the yard: a fan on wheels rolls past a meadow, a flag and drifting seeds, which all bend to the
/// same air. <see cref="MovingFan"/> moves its Wind zone.
/// </summary>
internal sealed partial class WeatherScene
{
    private static readonly Vector2 WindField = new(-34, 36);
    private const float WindFieldRadius = 13;
    // The meadow's height as a share of the terrain's.
    private const float WindFieldLevel = 0.05f;

    private MovingFan _fan = null!;
    private float _windGround;

    private void BuildWindField(Heightfield field, Mesh cylinder, Material steel, Material paint)
    {
        _windGround = field.GetHeight(WindField.X, WindField.Y);
        var map = new GrassFieldMap(128) { Density = new byte[128 * 128] };
        for (var z = 0; z < 128; z++)
        for (var x = 0; x < 128; x++)
        {
            var away = Vector2.Distance(new(x - 63.5f, z - 63.5f), WindField);
            map.Density[z * 128 + x] = (byte)(255 * Math.Clamp((WindFieldRadius - 1 - away) / 2, 0, 1));
        }
        Scene.Grass = new GrassSettings
        {
            GpuDriven = true, Density = 60, MaxDistance = 70, MinBladeHeight = 0.35f, MaxBladeHeight = 0.75f, BladeWidth = 0.05f,
            ShortGrass = new(1, 0.8f, new(0.16f, 0.33f, 0.05f)), TallGrass = new(0.4f, 1.3f, new(0.33f, 0.42f, 0.08f)), FieldMap = map,
        };

        var fan = Scene.Root.Add(new Node("Fan"));
        Part("Fan mast", cylinder, steel, new(0, 0.8f, 0), new(0.14f, 1.6f, 0.14f));
        Part("Fan foot", Shared.Cube, steel, new(0, 0.1f, 0), new(1.2f, 0.2f, 1.2f));
        var hub = fan.Add(new Node("Fan hub"));
        hub.Transform.Position = new(0, 1.7f, 0);
        for (var blade = 0; blade < 3; blade++)
        {
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, blade * MathF.Tau / 3);
            var part = hub.Add(new Node("Fan blade", Shared.Cube, paint));
            part.Transform.Position = Vector3.Transform(new(0, 0.55f, 0), turn);
            part.Transform.Rotation = turn * Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f);
            part.Transform.Scale = new(0.3f, 1, 0.04f);
        }
        // The box starts at the blades: a directional zone lies around its node.
        var air = fan.Add(new Node("Fan air") { Components = new() { WindZone = MovingFan.Stream } });
        air.Transform.Position = new(0, 1.4f, -7);

        var flag = new Node("Flag");
        flag.Transform.Position = OnField(3, 2.55f, -3);
        flag.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        flag.Components = new()
        {
            Cloth = new() { Width = 2, Length = 1.2f, Columns = 22, Rows = 14, GlobalWind = true, Color = new(0.85f, 0.16f, 0.08f, 1) },
        };
        _runtime.App.Spawn(flag);
        Add("Flag pole", cylinder, steel, OnField(1.97f, 1.6f, -3), new(0.07f, 3.2f, 0.07f));

        var seeds = new Node("Seeds");
        seeds.Transform.Position = OnField(-2, 0.7f, 0);
        seeds.Components = new()
        {
            Particles = new()
            {
                Seed = 5, Rate = 60, Capacity = 400, LifetimeMin = 4, LifetimeMax = 6, ConeAngle = 1.2f, SpeedMin = 0.4f, SpeedMax = 1.1f,
                Gravity = new(0, -0.15f, 0), Drag = 0.4f, StartSize = 0.09f, EndSize = 0.07f, GlobalWind = true,
                StartColor = new(1, 0.95f, 0.75f, 1), EndColor = new(1, 0.95f, 0.75f, 0),
            },
        };

        _runtime.App.Spawn(seeds);

        _fan = _runtime.App.AddBehaviour<MovingFan>(fan);
        _fan.Center = OnField(1, 0, 5);
        var boxes = Scene.Root.Add(new Node("Paper boxes"));
        boxes.Transform.Position = OnField(1, 0, -1);
        var script = _runtime.App.AddBehaviour<WindyBoxes>(boxes);
        (script.Mesh, script.Paper) = (Shared.Cube, paint);

        void Part(string name, Mesh mesh, Material material, Vector3 position, Vector3 scale)
        {
            var part = fan.Add(new Node(name, mesh, material));
            part.Transform.Position = position;
            part.Transform.Scale = scale;
        }
    }

    private Vector3 OnField(float x, float up, float z) => new(WindField.X + x, _windGround + up, WindField.Y + z);

    private void VisitWindField()
    {
        _weather.SetPreset(WeatherPreset.Clear, 0);
        Scene.Rendering.TimeOfDay!.Hour = 13;
        PlaceCamera(OnField(-7.5f, 3.6f, 5), OnField(1, 0.9f, -1.5f));
        Renderer.ResetCloudHistory();
        Scene.Rendering.Fog.ResetHistory();
    }
}

/// <summary>
/// Rolls a fan from side to side and swings it. F switches its Wind zone off and on by hiding the node, N turns the stream
/// into a whirlwind, then a blast, and G draws the wind as arrows.
/// </summary>
internal sealed class MovingFan : KeyScript
{
    internal static readonly WindZoneSettings Stream = new() { Size = new(5, 4, 14), Strength = 13, Falloff = 0.35f, Gustiness = 0.35f };
    private static readonly WindZoneSettings Whirl = new() { Mode = WindZoneMode.Vortex, Radius = 5, Height = 6, Strength = 11, Lift = 3, Pull = 2 };
    private static readonly WindZoneSettings Blast = new() { Mode = WindZoneMode.Radial, Radius = 6, Strength = 14, GustFrequency = 1.5f, Gustiness = 0.8f };

    private Node _hub = null!, _air = null!, _flag = null!;

    /// <summary>The middle of the track, which runs along X.</summary>
    internal Vector3 Center { get; set; }

    public override void Start()
    {
        _hub = Node.Find("Fan hub")!;
        _air = Node.Find("Fan air")!;
        _flag = Scene.Root.Find("Flag")!;
    }

    public override void Update(Time time)
    {
        var t = (float)time.Total;
        Node.Transform.Position = Center + new Vector3(3 * MathF.Sin(t * 0.7f), 0, 0);
        Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.25f * MathF.Sin(t * 0.45f));
        if (_air.Visible) _hub.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, t * 14);

        var zone = App.GetWindZone(_air)!;
        var changed = false;
        if (Pressed(Key.F))
        {
            _air.Visible = !_air.Visible;
            changed = true;
        }
        if (Pressed(Key.N))
        {
            zone.Settings = zone.Settings.Mode switch
            {
                WindZoneMode.Directional => Whirl,
                WindZoneMode.Vortex => Blast,
                _ => Stream,
            };
            changed = true;
        }
        if (Pressed(Key.G)) Scene.Wind.ShowArrows = !Scene.Wind.ShowArrows;
        // Anything can ask for the wind at a point. The zone counts as it stood when the frame began.
        if (changed)
            Log.Info(FormattableString.Invariant(
                $"Fan: {zone.Settings.Mode} {(_air.Visible ? "on" : "off")}, wind at the flag was {Scene.Wind.At(_flag.WorldMatrix.Translation, _flag.LayerMask).Length():F1} m/s"));
    }
}
