using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// The point-shadow station: a pillared room with a moving lamp and a swinging lantern beside a patch of terrain with
/// four bollard lamps at three shadow resolutions. H turns the point shadows on and off, L cycles 2, 4 or 6 lights.
/// </summary>
internal sealed partial class LightingScene
{
    private readonly Node[] _pointLights = new Node[6];
    private readonly Node[] _terrainBulbs = new Node[4];
    private Vector3 _pointOrigin;
    private Node _movingLamp = null!;
    private Node _lantern = null!;
    private Node _lanternBulb = null!;
    private int _pointLightCount = 4;
    private bool _pointShadows = true;

    private void BuildPointShadows(Vector3 o)
    {
        _pointOrigin = o;
        BuildPillarRoom(o);
        BuildTerrain(o);
    }

    private void BuildPillarRoom(Vector3 o)
    {
        var floor = Paint(new(0.43f, 0.39f, 0.34f, 1), roughness: 0.88f, albedo: Shared.Checker);
        var plaster = Paint(new(0.49f, 0.44f, 0.40f, 1), roughness: 0.92f);
        var stone = Paint(new(0.34f, 0.31f, 0.29f, 1), roughness: 0.77f);
        var beam = Paint(new(0.15f, 0.093f, 0.061f, 1), roughness: 0.8f);
        Add("Room floor", Shared.Cube, floor, o + new Vector3(-6.8f, -0.18f, 0), new(12.4f, 0.36f, 10.1f));
        Add("Back wall", Shared.Cube, plaster, o + new Vector3(-6.8f, 2.45f, -5), new(12.4f, 4.9f, 0.35f));
        Add("Left wall", Shared.Cube, plaster, o + new Vector3(-12.85f, 2.45f, 0), new(0.35f, 4.9f, 10.1f));
        Add("Left trim", Shared.Cube, beam, o + new Vector3(-12.62f, 0.30f, 0), new(0.18f, 0.60f, 10.1f));
        Add("Back trim", Shared.Cube, beam, o + new Vector3(-6.8f, 0.30f, -4.78f), new(12.4f, 0.60f, 0.18f));
        Add("Ceiling beam", Shared.Cube, beam, o + new Vector3(-8.1f, 4.72f, -1.5f), new(9.4f, 0.36f, 0.35f));

        foreach (var (x, z) in new (float, float)[] { (-10.9f, -2.7f), (-7.15f, -3.2f), (-9.1f, 1.8f), (-4.65f, -0.55f) })
        {
            Add("Pillar", Shared.Cube, stone, o + new Vector3(x, 2.0f, z), new(0.63f, 4, 0.63f));
            Add("Pillar base", Shared.Cube, plaster, o + new Vector3(x, 0.18f, z), new(0.95f, 0.36f, 0.95f));
            Add("Pillar capital", Shared.Cube, plaster, o + new Vector3(x, 3.9f, z), new(0.87f, 0.30f, 0.87f));
        }
        Add("Stone bench", Shared.Cube, stone, o + new Vector3(-6.9f, 0.52f, 1.2f), new(1.6f, 1.04f, 0.57f));

        var warm = new Vector3(1f, 0.48f, 0.19f);
        _movingLamp = Add("Moving lamp bulb", Shared.Sphere, Bulb(warm), o, new(0.4f));
        _pointLights[0] = ShadowLight(o, warm * 37f, 7.8f, PointShadowResolution.High);

        var pale = new Vector3(1, 0.83f, 0.56f);
        var metal = Paint(new(0.13f, 0.085f, 0.045f, 1), metallic: 0.25f, roughness: 0.54f);
        _lantern = Scene.Root.Add(new Node("Swinging lantern"));
        _lantern.Transform.Position = o + new Vector3(-6.1f, 4.56f, -1.5f);
        LanternPart("Rod", Shared.Cube, metal, new(0, -0.71f, 0), new(0.045f, 1.42f, 0.045f));
        LanternPart("Cap", Shared.Cube, metal, new(0, -1.47f, 0), new(0.48f, 0.1f, 0.48f));
        LanternPart("Base", Shared.Cube, metal, new(0, -2f, 0), new(0.48f, 0.08f, 0.48f));
        foreach (var x in new[] { -0.21f, 0.21f })
            foreach (var z in new[] { -0.21f, 0.21f })
                LanternPart("Frame", Shared.Cube, metal, new(x, -1.74f, z), new(0.038f, 0.54f, 0.038f));
        _lanternBulb = LanternPart("Lantern bulb", Shared.Sphere, Bulb(pale), new(0, -1.74f, 0), new(0.25f));
        _pointLights[1] = ShadowLight(o, pale * 24f, 6.8f, PointShadowResolution.Medium);
    }

    private void BuildTerrain(Vector3 o)
    {
        const int samples = 65;
        const float cell = 0.25f;
        var corner = new Vector2(0, -8);
        var heights = new float[samples * samples];
        for (var z = 0; z < samples; z++)
            for (var x = 0; x < samples; x++)
            {
                var p = corner + new Vector2(x, z) * cell;
                var ridge = Vector2.DistanceSquared(p, new Vector2(10.2f, -3.3f));
                heights[z * samples + x] = o.Y - 0.38f + 0.28f * MathF.Sin(p.X * 0.92f) * MathF.Cos(p.Y * 0.75f)
                    + 1.45f * MathF.Exp(-ridge / 14f);
            }

        var terrain = Own(new Terrain(Device, new Heightfield(heights, samples, cell, corner + new Vector2(o.X, o.Z)),
            new TerrainOptions { ChunkCells = 16, SplatResolution = 128 }));
        Renderer.Terrain = terrain;
        terrain.AutoPaint([new SplatRule(1, MaxSlopeDegrees: 15f, SlopeBlend: 9f, Noise: 0.6f),
            new SplatRule(2, MinSlopeDegrees: 18f, SlopeBlend: 8f, Weight: 1.3f)]);
        var granite = Paint(new(0.38f, 0.42f, 0.44f, 1), roughness: 0.94f);

        AddTerrainLamp(2, 4.0f, 0.5f, new(0.22f, 0.82f, 1), 35, PointShadowResolution.High);
        AddTerrainLamp(3, 10.2f, 0.25f, new(0.72f, 0.34f, 1), 43, PointShadowResolution.Medium);
        AddTerrainLamp(4, 13.7f, -3.7f, new(0.34f, 1, 0.55f), 18, PointShadowResolution.Low);
        AddTerrainLamp(5, 6.4f, -5.3f, new(1, 0.42f, 0.30f), 15, PointShadowResolution.Low);
        Rock(3.0f, 1.7f, new(0.44f, 1.2f, 0.48f), 0.42f);
        Rock(4.7f, 2.3f, new(0.78f, 1.65f, 0.57f), -0.25f);
        Rock(6.5f, -0.8f, new(1.05f, 1.5f, 0.8f), 0.7f);
        Rock(9.2f, 2.1f, new(0.58f, 1.45f, 0.63f), -0.47f);
        Rock(11.9f, 1.75f, new(0.41f, 1.28f, 0.62f), 0.6f);
        Rock(12.6f, -2.8f, new(1.2f, 1.0f, 0.85f), -0.17f);

        void Rock(float x, float z, Vector3 scale, float yaw)
        {
            var (wx, wz) = (o.X + x, o.Z + z);
            var rock = Add("Terrain monolith", Shared.Cube, granite, new(wx, terrain.GetHeight(wx, wz) + scale.Y * 0.43f, wz), scale);
            rock.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(yaw, 0.12f, -0.13f);
        }

        void AddTerrainLamp(int index, float x, float z, Vector3 color, float intensity, PointShadowResolution tier)
        {
            var (wx, wz) = (o.X + x, o.Z + z);
            var y = terrain.GetHeight(wx, wz);
            var position = new Vector3(wx, y + 1.56f, wz);
            _pointLights[index] = ShadowLight(position, color * intensity, 6.5f, tier);
            Add("Bollard", Shared.Cube, granite, new(wx, y + 0.7f, wz), new(0.17f, 1.4f, 0.17f));
            _terrainBulbs[index - 2] = Add("Terrain lamp bulb", Shared.Sphere, Bulb(color), position, new(0.29f));
        }
    }

    private Material Bulb(Vector3 tint)
    {
        var material = Paint(new Vector4(tint, 1));
        material.EmissiveColor = tint * 4f;
        material.AlphaMode = AlphaMode.Blend;
        return material;
    }

    private Node LanternPart(string name, Mesh mesh, Material material, Vector3 position, Vector3 scale)
    {
        var node = _lantern.Add(new Node(name, mesh, material));
        node.Transform.Position = position;
        node.Transform.Scale = scale;
        return node;
    }

    private Node ShadowLight(Vector3 position, Vector3 color, float range, PointShadowResolution tier) =>
        Scene.CreatePointLight("Shadow light", position, new() { Color = color, Range = range, CastShadows = true, ShadowResolution = tier });

    private void PointShadowsKeyDown(Key key)
    {
        if (key == Key.H) _pointShadows = !_pointShadows;
        if (key == Key.L) _pointLightCount = _pointLightCount == _pointLights.Length ? 2 : _pointLightCount + 2;
    }

    private void UpdatePointShadows()
    {
        var time = (float)Time.Total;
        _movingLamp.Transform.Position = _pointOrigin + new Vector3(-9.65f + 1.55f * MathF.Sin(1.35f * time), 1.65f, -0.65f + 0.58f * MathF.Cos(time));
        _lantern.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(
            0.24f * MathF.Sin(time), 0.17f * MathF.Cos(1.9f * time), 0.53f * MathF.Sin(1.9f * time));
        _pointLights[0].Transform.Position = _movingLamp.Transform.Position;
        _pointLights[1].Transform.Position = _lanternBulb.WorldMatrix.Translation;
        for (var i = 0; i < _pointLights.Length; i++)
        {
            var light = _pointLights[i];
            light.Visible = i < _pointLightCount;
            light.Components = light.Components! with { PointLight = light.Components.PointLight! with { CastShadows = _pointShadows } };
        }
        for (var i = 0; i < _terrainBulbs.Length; i++)
            _terrainBulbs[i].Visible = i + 2 < _pointLightCount;
    }
}
