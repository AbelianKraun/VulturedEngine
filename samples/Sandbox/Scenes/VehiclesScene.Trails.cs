using System.Numerics;
using Vultured;
using Vultured.Animation;
using Vultured.Splines;

// The trails station of the vehicles scene: ribbons behind a swinging sword, two orbiting comets, a car on a spline
// (tyre marks and tail lights) and a projectile trailing soft smoke. P pauses them, U switches the V coordinate
// between tiling by distance and stretching over the ribbon.
internal sealed partial class VehiclesScene
{
    private static readonly float[] TileLengths = [1.35f, 1.65f, 1.65f, 0.55f, 0.55f, 1.1f, 1.1f, 2.3f];
    private static Vector3 SwordOrigin => TrailsOrigin + new Vector3(-5.1f, 0, 3.2f);
    private static Vector3 OrbitOrigin => TrailsOrigin + new Vector3(-5.2f, 0, -3.2f);
    private static Vector3 CarOrigin => TrailsOrigin + new Vector3(4.6f, 0, 2.8f);
    private static Vector3 LaunchOrigin => TrailsOrigin + new Vector3(4.7f, 0, -4.4f);

    private readonly List<TrailEmitter> _ribbons = [];
    private readonly Node[] _comets = new Node[2];
    private Node _sword = null!;
    private Node _trackCar = null!;
    private SplineFollower _trackDriver = null!;
    private Node _projectile = null!;
    private float _trailsElapsed;
    private int _shot;
    private bool _trailsPaused;
    private bool _trailTile = true;

    private void BuildTrailsStation()
    {
        var deck = Paint(new(0.10f, 0.15f, 0.20f, 1), metallic: 0.28f);
        var rim = Glow(new(0.11f, 0.36f, 0.62f), 0.35f);
        var metal = Paint(new(0.58f, 0.68f, 0.78f, 1), metallic: 0.66f, roughness: 0.24f);
        var dark = Paint(new(0.028f, 0.035f, 0.048f, 1), roughness: 0.83f);
        var amber = Glow(new(1, 0.35f, 0.055f), 1.45f);
        var cyan = Glow(new(0.11f, 0.73f, 1), 1.7f);
        var pink = Glow(new(1, 0.13f, 0.52f), 1.5f);
        var red = Glow(new(1, 0.06f, 0.035f), 1.2f);
        var cylinder = Own(Mesh.Create(Device, MeshData.Cylinder()));
        // A dark floor 1 cm over the asphalt, so the glowing ribbons read as they did on their own night stage.
        Add("Trails floor", Shared.Cube, Paint(new(0.026f, 0.042f, 0.064f, 1), roughness: 0.9f),
            TrailsOrigin + new Vector3(0, 0.005f, 0), new(20, 0.01f, 15));

        var streak = MakeTexture("Trail streak", (u, v) =>
            MathF.Pow(MathF.Sin(MathF.PI * u), 1.2f) * (0.63f + 0.37f * MathF.Pow(MathF.Sin(MathF.PI * v), 6)));
        var tread = MakeTexture("Tyre tread", (u, v) =>
            MathF.Pow(MathF.Sin(MathF.PI * u), 0.55f) * (0.60f + 0.4f * MathF.Cos(MathF.Tau * (v + MathF.Abs(u - 0.5f)))));
        var smoke = MakeTexture("Smoke ribbon", (u, v) =>
            MathF.Pow(MathF.Sin(MathF.PI * u), 1.7f) *
            (0.56f + 0.21f * MathF.Cos(MathF.Tau * (v + 1.5f * u)) + 0.17f * MathF.Sin(MathF.Tau * (3 * v - 4 * u))));

        Add("Sword dais", cylinder, deck, SwordOrigin + new Vector3(0, 0.04f, 0), new(5.8f, 0.14f, 5.8f));
        Add("Sword mount", cylinder, rim, SwordOrigin + new Vector3(0, 0.24f, 0), new(0.82f, 0.26f, 0.82f));
        _sword = Scene.Root.Add(new Node("Sword pivot"));
        _sword.Transform.Position = SwordOrigin + new Vector3(0, 1.05f, 0);
        Part(_sword, "Grip", Shared.Cube, dark, new(0.26f, 0, 0), new(0.55f, 0.16f, 0.16f));
        Part(_sword, "Guard", Shared.Cube, amber, new(0.55f, 0, 0), new(0.16f, 0.10f, 0.64f));
        Part(_sword, "Blade", Shared.Cube, metal, new(1.58f, 0, 0), new(1.93f, 0.085f, 0.32f));
        Part(_sword, "Blade tip", Shared.Cube, metal, new(2.51f, 0, 0), new(0.21f, 0.06f, 0.21f))
            .Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 4);
        Ribbon(0.53f, 1.1f, 0.36f, new(3.4f, 1.24f, 0.28f, 0.94f), new(1, 0.09f, 0.02f, 0), streak);

        Add("Orrery base", cylinder, deck, OrbitOrigin + new Vector3(0, 0.05f, 0), new(6.6f, 0.16f, 6.6f));
        Add("Orrery hub", cylinder, rim, OrbitOrigin + new Vector3(0, 0.23f, 0), new(1.45f, 0.28f, 1.45f));
        Add("Orrery sun", Shared.Sphere, amber, OrbitOrigin + new Vector3(0, 0.78f, 0), new(0.86f));
        _comets[0] = Add("Blue comet", Shared.Sphere, cyan, OrbitOrigin, new(0.31f));
        _comets[1] = Add("Pink comet", Shared.Sphere, pink, OrbitOrigin, new(0.25f));
        Ribbon(0.33f, 1.8f, 0.12f, new(0.19f, 1.9f, 3.6f, 1), new(0.045f, 0.18f, 1.4f, 0), streak);
        Ribbon(0.29f, 1.6f, 0.12f, new(3.2f, 0.22f, 1.8f, 1), new(0.84f, 0.075f, 0.85f, 0), streak);

        var track = Spline.FromPositions(SplineType.CatmullRom, true,
        [
            CarOrigin + new Vector3(-3.2f, 0.04f, 0), CarOrigin + new Vector3(-1.7f, 0.04f, -1.6f),
            CarOrigin + new Vector3(2f, 0.04f, -1.6f), CarOrigin + new Vector3(3.2f, 0.04f, 0.15f),
            CarOrigin + new Vector3(1.8f, 0.04f, 1.6f), CarOrigin + new Vector3(-1.8f, 0.04f, 1.6f),
        ]);
        var road = Own(Mesh.Create(Device, SplineExtruder.Extrude(track, ExtrusionProfile.Flat(1.8f),
            new ExtrudeOptions { Spacing = 0.16f })));
        Add("Test track", road, deck, Vector3.Zero);
        _trackCar = Scene.Root.Add(new Node("Track car"));
        _trackDriver = new SplineFollower(track) { Target = _trackCar, Speed = 5.6f };
        Part(_trackCar, "Chassis", Shared.Cube, amber, new(0, 0.33f, 0), new(0.84f, 0.27f, 1.35f));
        Part(_trackCar, "Canopy", Shared.Cube, dark, new(0, 0.55f, -0.07f), new(0.60f, 0.22f, 0.62f));
        foreach (var x in new[] { -0.46f, 0.46f })
        {
            foreach (var z in new[] { -0.45f, 0.45f })
                Part(_trackCar, "Wheel", cylinder, dark, new(x, 0.22f, z), new(0.42f, 0.17f, 0.42f))
                    .Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
            Part(_trackCar, "Tail light", Shared.Cube, red, new(x * 0.74f, 0.38f, 0.69f), new(0.17f, 0.11f, 0.04f));
            Ribbon(0.23f, 2.2f, 0.12f, new(0.012f, 0.015f, 0.020f, 0.99f), new(0.012f, 0.015f, 0.020f, 0), tread,
                ParticleBlend.Alpha).Orientation = TrailOrientation.FixedUp;
        }
        for (var i = 0; i < 2; i++)
            Ribbon(0.14f, 0.68f, 0.08f, new(3.3f, 0.16f, 0.035f, 0.94f), new(1.6f, 0.015f, 0.02f, 0), streak);

        Add("Launch lane", Shared.Cube, deck, LaunchOrigin + new Vector3(0, 0.055f, 0), new(7.7f, 0.11f, 2.6f));
        foreach (var edge in new[] { -1.15f, 1.15f })
            Add("Lane edge", Shared.Cube, rim, LaunchOrigin + new Vector3(0, 0.13f, edge), new(7.5f, 0.10f, 0.07f));
        Add("Launch tube", Shared.Cube, dark, LaunchOrigin + new Vector3(-3.5f, 0.36f, 0), new(0.6f, 0.54f, 0.85f));
        _projectile = Add("Projectile", Shared.Sphere, amber, LaunchOrigin, new(0.46f, 0.24f, 0.24f));
        var plume = Ribbon(0.94f, 1.55f, 0.14f, new(0.85f, 0.9f, 1, 0.95f), new(0.56f, 0.65f, 0.76f, 0), smoke, ParticleBlend.Alpha);
        plume.WidthCurve = AnimationCurve.Linear(0, 0.28f, 1, 1.35f);
        plume.SoftnessDistance = 0.65f;

        SetTrailUvMode();
        // Fill the trail history so the first frame already shows each effect.
        for (var i = 0; i < 62; i++) AnimateTrails(1f / 60);
    }

    private TrailEmitter Ribbon(float width, float age, float spacing, Vector4 start, Vector4 end, Texture texture,
        ParticleBlend blend = ParticleBlend.Additive)
    {
        var ribbon = new TrailEmitter
        {
            Width = width, MaxAge = age, MinDistance = spacing, MaxPoints = 128,
            CornerAngle = 0.29f, CornerSubdivisions = 3, Texture = texture, Blend = blend,
            Color = new ColorGradient(start, end).Add(0.58f, Vector4.Lerp(start, end, 0.55f)),
            WidthCurve = AnimationCurve.Linear(0, 1, 1, 0.14f),
        };
        _ribbons.Add(ribbon);
        Scene.Trails.Add(ribbon);
        return ribbon;
    }

    private static Node Part(Node parent, string name, Mesh mesh, Material material, Vector3 position, Vector3 scale)
    {
        var node = parent.Add(new Node(name, mesh, material));
        node.Transform.Position = position;
        node.Transform.Scale = scale;
        return node;
    }

    private Material Glow(Vector3 color, float emission)
    {
        var material = Paint(new Vector4(color, 1), roughness: 0.36f);
        material.EmissiveColor = color * emission;
        return material;
    }

    private Texture MakeTexture(string name, Func<float, float, float> coverage)
    {
        const int size = 64;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var index = (y * size + x) * 4;
            pixels[index] = pixels[index + 1] = pixels[index + 2] = 255;
            pixels[index + 3] = (byte)(255 * Math.Clamp(coverage((x + 0.5f) / size, (y + 0.5f) / size), 0, 1));
        }
        return Own(new Texture(Device, size, size, pixels, srgb: false, name: name));
    }

    private void AnimateTrails(float dt)
    {
        _trailsElapsed += dt;
        var swing = _trailsElapsed * 2.65f;
        _sword.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(1.65f * MathF.Sin(swing),
            0.18f * MathF.Cos(swing), 0.33f * MathF.Cos(swing));
        _ribbons[0].Update(dt, Vector3.Transform(new Vector3(2.58f, 0, 0), _sword.WorldMatrix));

        for (var i = 0; i < _comets.Length; i++)
        {
            var orbit = _trailsElapsed * (i == 0 ? 2.15f : -2.52f) + i * 1.3f;
            var radius = 2.42f - i * 0.43f;
            var position = OrbitOrigin + new Vector3(radius * MathF.Cos(orbit), 1.18f + 0.6f * MathF.Sin(orbit), radius * MathF.Sin(orbit));
            _comets[i].Transform.Position = position;
            _ribbons[1 + i].Update(dt, position);
        }

        _trackDriver.Update(dt);
        for (var i = 0; i < 2; i++)
        {
            var side = i == 0 ? -1 : 1;
            _ribbons[3 + i].Update(dt, Vector3.Transform(new Vector3(side * 0.45f, 0.018f, 0.44f), _trackCar.WorldMatrix));
            _ribbons[5 + i].Update(dt, Vector3.Transform(new Vector3(side * 0.34f, 0.38f, 0.72f), _trackCar.WorldMatrix));
        }

        const float period = 2.05f;
        var shot = (int)(_trailsElapsed / period);
        if (shot != _shot) _ribbons[7].Clear();
        _shot = shot;
        var progress = (_trailsElapsed % period) / period;
        var positionOnLane = LaunchOrigin + new Vector3(float.Lerp(-3.25f, 3.55f, progress),
            0.30f + 0.65f * MathF.Sin(MathF.PI * progress), 0.35f * MathF.Sin(MathF.Tau * progress));
        _projectile.Transform.Position = positionOnLane;
        _ribbons[7].Update(dt, positionOnLane - new Vector3(0.21f, 0, 0));
    }

    private void SetTrailUvMode()
    {
        for (var i = 0; i < _ribbons.Count; i++) _ribbons[i].MetersPerV = _trailTile ? TileLengths[i] : 0;
    }

    private void ToggleTrailUvMode()
    {
        _trailTile = !_trailTile;
        SetTrailUvMode();
    }

    private void UpdateTrails(float dt)
    {
        if (!_trailsPaused) AnimateTrails(dt);
        DrawWorldLabel("ORBITING COMETS", OrbitOrigin + new Vector3(0, 0.25f, -3.4f));
        DrawWorldLabel("PROJECTILE / SOFT SMOKE", LaunchOrigin + new Vector3(0, 0.25f, -2.35f));
        DrawWorldLabel("SWORD SWING", SwordOrigin + new Vector3(0, 0.25f, 2.72f));
        DrawWorldLabel("SPLINE CAR / TYRES + LIGHTS", CarOrigin + new Vector3(0, 0.25f, 2.75f));
    }
}
