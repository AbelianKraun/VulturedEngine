using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class WeatherScene : DemoScene
{
    private WeatherSystem _weather = null!;
    private bool _insideShelter;

    public override string Name => "weather";
    public override string Description => "Pioggia al riparo, neve sul terreno, fulmini e archi elettrici.";

    protected override void OnLoad()
    {
        _weather = Scene.Weather = new WeatherSystem(WeatherPreset.Rain);
        Scene.Rendering.TimeOfDay = new TimeOfDay { Hour = 16, Latitude = 38, Speed = 0 };
        Scene.Lighting = Scene.Lighting with { CloudAltitude = 82, CloudThickness = 325, CloudDensity = 2.4f };
        SetShelterCamera(false);

        const int samples = 65;
        var heights = new float[samples * samples];
        for (var z = 0; z < samples; z++)
        for (var x = 0; x < samples; x++)
        {
            var px = x - 32;
            var pz = z - 32;
            var distance = MathF.Sqrt(px * px + pz * pz);
            var ridge = Math.Clamp((distance - 10) / 18, 0, 1);
            var horizon = Math.Clamp((distance - 21) / 8, 0, 1);
            heights[x + z * samples] = 0.28f * ridge * (1 + MathF.Sin(x * 0.42f) * MathF.Cos(z * 0.35f))
                + 0.52f * horizon;
        }
        var field = Heightfield.FromNormalized(heights, samples, 128, 9);
        Renderer.Terrain = Own(new Terrain(Device, field, new TerrainOptions { ChunkCells = 32, SplatResolution = 128 }));

        var concrete = Paint(new Vector4(0.26f, 0.31f, 0.33f, 1), roughness: 0.86f);
        var timber = Paint(new Vector4(0.23f, 0.145f, 0.083f, 1), roughness: 0.72f);
        var copper = Paint(new Vector4(0.54f, 0.23f, 0.095f, 1), metallic: 0.65f, roughness: 0.43f);
        var steel = Paint(new Vector4(0.12f, 0.18f, 0.23f, 1), metallic: 0.76f, roughness: 0.47f);
        var porcelain = Paint(new Vector4(0.34f, 0.52f, 0.58f, 1), roughness: 0.37f);
        var lamp = Paint(new Vector4(0.8f, 0.42f, 0.15f, 1));
        lamp.EmissiveColor = new Vector3(3.2f, 1.4f, 0.46f);

        Add("Concrete apron", Shared.Cube, concrete, new Vector3(0, -0.07f, -0.5f), new Vector3(17, 0.2f, 11));
        Add("Shelter floor", Shared.Cube, concrete, new Vector3(-4.4f, 0.09f, -0.7f), new Vector3(6.6f, 0.21f, 5.3f));
        foreach (var x in new[] { -7.3f, -1.5f })
        foreach (var z in new[] { -3.1f, 1.6f })
            Add("Shelter post", Shared.Cube, timber, new Vector3(x, 1.48f, z), new Vector3(0.25f, 2.8f, 0.26f));

        Add("Back wall", Shared.Cube, timber, new Vector3(-4.4f, 1.37f, -3.18f), new Vector3(5.8f, 2.45f, 0.22f));
        for (var sign = -1; sign <= 1; sign += 2)
        {
            var roof = Add("Pitched copper roof", Shared.Cube, copper,
                new Vector3(-4.4f + sign * 1.65f, 3.28f, -0.78f), new Vector3(3.62f, 0.19f, 6.05f));
            roof.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -sign * 0.36f);
            for (var i = 0; i < 10; i++)
            {
                var seam = Add("Standing seam", Shared.Cube, steel,
                    roof.Transform.Position + new Vector3(0, 0.11f, -2.7f + i * 0.60f), new Vector3(3.62f, 0.045f, 0.043f));
                seam.Transform.Rotation = roof.Transform.Rotation;
            }
        }

        // A cable thinner than a texel of the shelter map runs over open concrete: rain and snow must still reach
        // the ground beneath it instead of leaving a dotted line of dry squares.
        var cableStart = new Vector3(-1.5f, 2.85f, 1.6f);
        var cableEnd = new Vector3(8f, 2.85f, 4.8f);
        var cableSpan = cableEnd - cableStart;
        Add("Cable pole", Shared.Cube, timber, new Vector3(cableEnd.X, 1.45f, cableEnd.Z), new Vector3(0.16f, 2.9f, 0.16f));
        var cable = Add("Cable", Shared.Cube, steel, (cableStart + cableEnd) / 2, new Vector3(cableSpan.Length(), 0.025f, 0.025f));
        cable.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.Atan2(cableSpan.Z, cableSpan.X));

        Add("Shelter lamp", Shared.Cube, lamp, new Vector3(-4.4f, 2.53f, -0.58f), new Vector3(0.47f, 0.10f, 0.18f));
        AddPointLight(new Vector3(-4.4f, 2.32f, -0.58f), new Vector3(10, 5.1f, 2.2f), 5.5f);

        var cylinder = Own(Mesh.Create(Device, MeshData.Cylinder(0.5f, 1, 32)));
        var first = Coil(new Vector3(1.7f, 0, -1.7f), 3.35f);
        var second = Coil(new Vector3(5f, 0, -1.95f), 3.1f);
        var discharge = first.Add(new Node("Coil discharge"));
        discharge.Transform.Position = new Vector3(0.33f, 0, 0);
        discharge.ElectricArc = new ElectricArcSettings
        {
            EndNode = second.Id.ToString(), EndNodeOffset = new Vector3(-0.33f, 0.02f, 0),
            Sparks = true, Intensity = 9, Width = 0.033f,
        };

        Node Coil(Vector3 position, float height)
        {
            Add("Coil plinth", Shared.Cube, concrete, position + new Vector3(0, 0.25f, 0), new Vector3(1.5f, 0.48f, 1.42f));
            Add("Coil stem", cylinder, steel, position + new Vector3(0, height * 0.5f + 0.08f, 0),
                new Vector3(0.61f, height - 0.35f, 0.61f));
            for (var i = 0; i < 8; i++)
                Add("Insulator ring", cylinder, i % 2 == 0 ? porcelain : copper,
                    position + new Vector3(0, 0.59f + i * 0.27f, 0), new Vector3(0.96f - i * 0.028f, 0.11f, 0.96f - i * 0.028f));
            var terminal = Add("Discharge terminal", Shared.Sphere, steel,
                position + new Vector3(0, height, 0), new Vector3(0.82f, 0.61f, 0.82f));
            var anchor = Scene.Root.Add(new Node("Arc anchor"));
            anchor.Transform.Position = terminal.Transform.Position;
            return anchor;
        }
    }

    public override void KeyDown(Key key)
    {
        switch (key)
        {
            case Key.Number1: _weather.SetPreset(WeatherPreset.Clear); break;
            case Key.Number2: _weather.SetPreset(WeatherPreset.Rain); break;
            case Key.Number3: _weather.SetPreset(WeatherPreset.Snow); break;
            case Key.Number4: _weather.SetPreset(WeatherPreset.Storm); break;
            case Key.V: SetShelterCamera(!_insideShelter); break;
            case Key.L: _weather.Strike(new Vector3(-19, 84, -89), new Vector3(-25, 0, -65)); break;
        }
    }

    private void SetShelterCamera(bool inside)
    {
        _insideShelter = inside;
        if (inside) PlaceCamera(new Vector3(-5.4f, 1.62f, -1.9f), new Vector3(0.1f, 1.45f, 4.7f));
        else PlaceCamera(new Vector3(7.5f, 3.75f, 12.35f), new Vector3(-0.48f, 2.1f, -1.2f));
        Renderer.ResetCloudHistory();
        Scene.Rendering.Fog.ResetHistory();
    }

    public override void Update(float deltaSeconds) =>
        DrawHint("1  Sereno    2  Pioggia    3  Neve    4  Temporale    L  Fulmine    V  Riparo    WASD + mouse  Esplora");
}
