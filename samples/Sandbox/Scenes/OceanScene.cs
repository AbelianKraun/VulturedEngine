using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class OceanScene : DemoScene
{
    private WaterBody _ocean = null!;
    private Node[] _buoys = [];

    public override string Name => "ocean";
    public override string Description => "Oceano FFT, acqua stilizzata e Gerstner sulla stessa costa.";

    protected override void OnLoad()
    {
        PlaceCamera(new(7, 5.2f, 16), new(1, 0.6f, -12));
        Scene.Camera.Far = 1400;
        Scene.Lighting = Scene.Lighting with
        {
            SunDirection = new(-0.15f, -0.22f, 1),
            SunColor = new(4.5f, 3.75f, 2.85f),
            CloudCoverage = 0.33f,
        };
        _ocean = WaterBody.Ocean(rippleCenter: new(1, 7), rippleExtent: 56);
        _ocean.Preset = WaterPreset.Realistic;
        _ocean.WindDirectionDegrees = 64;
        _ocean.WindSpeed = 17;
        Renderer.AddWater(_ocean);

        var sand = Paint(new(0.54f, 0.40f, 0.22f, 1), roughness: 0.96f);
        var rock = Paint(new(0.24f, 0.25f, 0.23f, 1), roughness: 0.91f);
        var buoy = Paint(new(0.91f, 0.19f, 0.06f, 1), roughness: 0.42f);
        var marker = Paint(new(0.85f, 0.83f, 0.63f, 1), roughness: 0.50f);
        Add("Sandbar", Own(Mesh.Create(Device, Sandbar())), sand, new(-8, 0, 7));
        Add("Headland rock", Shared.Sphere, rock, new(-9.5f, 0.5f, 5.5f), new(3.9f, 2.0f, 2.8f));
        Add("Shore rock", Shared.Sphere, rock, new(-5.3f, 0.1f, 3.9f), new(2.4f, 1.18f, 1.8f));
        Add("Offshore rock", Shared.Sphere, rock, new(7.5f, -0.76f, -0.5f), new(3.7f, 3.1f, 2.3f));
        _buoys = [AddBuoy(new(0.9f, 0, 7), 0.85f), AddBuoy(new(3, 0, -4), 0.7f), AddBuoy(new(10, 0, -11), 0.62f)];

        Node AddBuoy(Vector3 position, float size)
        {
            var node = Add("Buoy", Shared.Sphere, buoy, position, new(size, size * 0.7f, size));
            var top = node.Add(new Node("Beacon") { Mesh = Shared.Cube, Material = marker });
            top.Transform.Position = new(0, 0.59f, 0);
            top.Transform.Scale = new(0.23f, 0.47f, 0.23f);
            return node;
        }
    }

    private static MeshData Sandbar()
    {
        const int slices = 64;
        (float Radius, float Height)[] rings = [(0.01f, 1.02f), (0.50f, 0.73f), (0.84f, 0.15f), (1.0f, -0.38f), (1.45f, -2.0f)];
        var mesh = new MeshData();
        foreach (var (radius, height) in rings)
        {
            for (var i = 0; i < slices; i++)
            {
                var angle = i * MathF.Tau / slices;
                var (sin, cos) = MathF.SinCos(angle);
                var edge = radius * (1 + 0.12f * MathF.Sin(3 * angle) + 0.05f * MathF.Cos(7 * angle));
                mesh.Vertices.Add(new Vertex(new Vector3(6.6f * edge * cos, height, 4.1f * edge * sin),
                    Vector3.UnitY, default, new Vector4(1, 0, 0, 1)));
            }
        }
        for (var ring = 0; ring < rings.Length - 1; ring++)
        for (var i = 0; i < slices; i++)
        {
            var next = (i + 1) % slices;
            var inner = (uint)(ring * slices + i);
            var innerNext = (uint)(ring * slices + next);
            mesh.Indices.AddRange([inner, innerNext, inner + slices, innerNext, innerNext + slices, inner + slices]);
        }
        mesh.ComputeNormals();
        return mesh;
    }

    public override void KeyDown(Key key)
    {
        switch (key)
        {
            case Key.Number1: _ocean.Preset = WaterPreset.Realistic; break;
            case Key.Number2: _ocean.Preset = WaterPreset.Stylized; break;
            case Key.Number3: _ocean.Preset = WaterPreset.Gerstner; break;
            case Key.F: _ocean.AddImpulse(_buoys[0].Transform.Position, 0.8f, 9); break;
        }
    }

    public override void Update(float deltaSeconds)
    {
        foreach (var buoy in _buoys)
        {
            var p = buoy.Transform.Position;
            buoy.Transform.Position = p with { Y = _ocean.GetHeight(p.X, p.Z) + 0.11f };
        }
        DrawHint($"1  Realistico    2  Stilizzato    3  Gerstner    F  Increspatura    |    {_ocean.Preset}");
    }

    protected override void OnUnload() => Renderer.RemoveWater(_ocean);
}
