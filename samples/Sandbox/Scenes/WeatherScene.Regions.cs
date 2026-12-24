using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// The open land of key 6: it rains in the valley and snows on the peak, while the scene itself has fair weather whose
/// clouds draw their shadows over the fields and the pond. <see cref="WeatherRegionsScript"/> makes all of it.
/// </summary>
internal sealed partial class WeatherScene
{
    private static readonly Vector3 LandOrigin = new(4000, 0, 0);
    private WeatherRegionsScript _regions = null!;

    private void BuildRegionLand(Mesh cylinder, Material timber, Material wall)
    {
        const int cells = 220;
        const float side = 1100, step = side / cells;
        var ground = new MeshData();
        for (var z = 0; z <= cells; z++)
        for (var x = 0; x <= cells; x++)
        {
            float px = x * step - side / 2, pz = z * step - side / 2;
            var normal = Vector3.Normalize(new(LandHeight(px - 1, pz) - LandHeight(px + 1, pz), 2, LandHeight(px, pz - 1) - LandHeight(px, pz + 1)));
            ground.Vertices.Add(new(new(px, LandHeight(px, pz), pz), normal, new(x, z), new(1, 0, 0, 1)));
        }
        for (var z = 0; z < cells; z++)
        for (var x = 0; x < cells; x++)
        {
            var corner = (uint)(z * (cells + 1) + x);
            ground.Indices.AddRange([corner, corner + cells + 1, corner + 1, corner + 1, corner + cells + 1, corner + cells + 2]);
        }

        // The land is seen only from its own cameras.
        var land = Scene.Root.Add(new Node("Region land") { Visible = false });
        land.Transform.Position = LandOrigin;
        land.Add(new Node("Land", Own(Mesh.Create(Device, ground)), Paint(new Vector4(0.2f, 0.31f, 0.09f, 1), roughness: 0.92f)));
        var crown = Own(Mesh.Create(Device, MeshData.Cone(0.5f, 1, 12)));
        var needles = Paint(new Vector4(0.05f, 0.14f, 0.05f, 1), roughness: 0.9f);
        var random = new Random(31);
        for (var i = 0; i < 150; i++)
        {
            float x = random.NextSingle() * 300 - 150, z = random.NextSingle() * 240 - 160;
            if (LandHeight(x, z) < 1.5f || LandHeight(x, z) > 34) continue;
            var height = 5 + random.NextSingle() * 5;
            Part("Trunk", cylinder, timber, new(x, height * 0.1f, z), new(0.5f, height * 0.3f, 0.5f));
            Part("Tree", crown, needles, new(x, height * 0.6f, z), new(height * 0.5f, height * 0.85f, height * 0.5f));
        }
        Part("House", Shared.Cube, wall, new(-42, 2, 14), new(9, 6, 7));
        Part("Barn", Shared.Cube, timber, new(-28, 2.5f, 6), new(7, 7, 12));
        var pond = land.Add(new Node("Pond")
        {
            Components = new()
            {
                Water = new()
                {
                    Shape = WaterShape.Circle, Size = new(62, 46), Waves = WaterWaves.Still, DeepColor = new(0.03f, 0.13f, 0.16f),
                    Absorption = new(0.8f, 0.35f, 0.25f), RainRipples = true, ScreenReflections = true,
                },
            },
        });
        pond.Transform.Position = new(-82, -1.2f, -8);
        _regions = _runtime.App.AddBehaviour<WeatherRegionsScript>(land);

        void Part(string name, Mesh mesh, Material material, Vector3 position, Vector3 scale)
        {
            var part = land.Add(new Node(name, mesh, material));
            part.Transform.Position = position + new Vector3(0, LandHeight(position.X, position.Z), 0);
            part.Transform.Scale = scale;
        }
    }

    /// <summary>A peak to the right, a valley with a pond to the left and rolling fields between them.</summary>
    private static float LandHeight(float x, float z)
    {
        var fields = 2.5f + 1.2f * MathF.Sin(x * 0.035f) * MathF.Cos(z * 0.041f) + 0.5f * MathF.Sin(x * 0.09f + z * 0.07f);
        var peak = 52 * MathF.Exp(-(Square(x - 88) + Square(z + 62)) / 2300);
        var valley = 7 * MathF.Exp(-(Square(x + 82) + Square(z + 8)) / 1100);
        return fields + peak * (1 + 0.06f * MathF.Sin(x * 0.21f) * MathF.Cos(z * 0.19f)) - valley;

        static float Square(float value) => value * value;
    }

    private void VisitRegionLand()
    {
        var view = _regions.Visit();
        Scene.Rendering.TimeOfDay!.Hour = 14.5;
        var (eye, target) = view switch
        {
            0 => (new Vector3(-10, 84, 158), new Vector3(2, 4, -30)),
            1 => (new Vector3(-104, 4, 42), new Vector3(-66, 1, -12)),
            _ => (new Vector3(80, 54, -34), new Vector3(20, 14, 10)),
        };
        Scene.MainCamera.Far = 1500;
        PlaceCamera(LandOrigin + eye, LandOrigin + target);
        Renderer.ResetCloudHistory();
        Scene.Rendering.Fog.ResetHistory();
    }
}

/// <summary>
/// Weather that differs from place to place. It registers profiles, puts a region with rain into the valley and one with
/// snow on the peak, and lets the clouds draw shadows. 7 swaps the two, 8 starts a random schedule and logs its forecast,
/// 0 overrides it with a storm and lets it go on, and 9 switches the cloud shadows.
/// </summary>
internal sealed class WeatherRegionsScript : KeyScript
{
    private static readonly WeatherSchedule Changeable = new()
    {
        Mode = WeatherScheduleMode.Random,
        Entries =
        [
            new() { Profile = "Broken clouds", MinSeconds = 12, MaxSeconds = 25, Weight = 3, TransitionSeconds = 6 },
            new() { Profile = "Clear", MinSeconds = 8, MaxSeconds = 20, Weight = 2, TransitionSeconds = 6 },
            new() { Profile = "Rain", MinSeconds = 6, MaxSeconds = 14, TransitionSeconds = 5 },
        ],
    };

    private WeatherSystem _weather = null!;
    private Node _valley = null!, _peak = null!;
    private int _view = -1;

    public override void Start()
    {
        _weather = Scene.Weather!;
        _weather.Profiles.Register("Broken clouds", new()
        {
            CloudCoverage = 0.47f, CloudDarkness = 0.12f, Wind = new(9, 4), Gustiness = 0.3f, FogDensity = 0.0012f, SkyTint = new(1.02f, 1, 0.97f),
        });
        _weather.Profiles.Register("Valley rain", WeatherProfile.From(WeatherPreset.Rain) with
        {
            CloudCoverage = 0.6f, CloudDarkness = 0.4f, Wind = new(9, 4), FogDensity = 0.004f, SunIntensity = 0.5f, ExposureOffset = 0.25f,
        });
        _weather.Profiles.Register("Peak snow", WeatherProfile.From(WeatherPreset.Snow) with
        {
            CloudCoverage = 0.55f, CloudDarkness = 0.25f, Wind = new(9, 4), FogDensity = 0.004f, SunIntensity = 0.7f,
        });
        var land = Node.WorldMatrix.Translation;
        _valley = Scene.CreateWeatherRegion("Valley weather", land + new Vector3(-90, 20, -5),
            new() { Profile = "Valley rain", Size = new(110, 80, 110), BlendDistance = 25 });
        _peak = Scene.CreateWeatherRegion("Peak weather", land + new Vector3(88, 60, -62),
            new() { Profile = "Peak snow", Shape = WeatherRegionShape.Sphere, Radius = 38, BlendDistance = 22, Priority = 1 });
        _valley.Visible = _peak.Visible = false;
        _weather.RegionChanged += region => Log.Info($"Weather demo: the camera is in {region?.Node.Name ?? "the open"}.");
        _weather.Changing += change => Log.Info(FormattableString.Invariant($"Weather demo: {change.From} to {change.To} over {change.TransitionSeconds:F0} s."));
    }

    /// <summary>Shows the land and returns which of its three views is next.</summary>
    internal int Visit()
    {
        if (_view < 0)
        {
            _weather.SetProfile("Broken clouds", 0);
            Scene.Lighting = Scene.Lighting with { CloudAltitude = 190, CloudThickness = 187, CloudDensity = 30, CloudShadowStrength = 1, CloudShadowSoftness = 6 };
            Node.Visible = _valley.Visible = _peak.Visible = true;
        }
        return _view = (_view + 1) % 3;
    }

    public override void Update(Time time)
    {
        if (_view < 0) return;
        if (Pressed(Key.Number7))
        {
            var (valley, peak) = (App.GetWeatherRegion(_valley)!, App.GetWeatherRegion(_peak)!);
            (valley.Settings, peak.Settings) = (valley.Settings with { Profile = peak.Settings.Profile }, peak.Settings with { Profile = valley.Settings.Profile });
            Log.Info($"Weather demo: {valley.Settings.Profile} in the valley, {peak.Settings.Profile} on the peak.");
        }
        if (Pressed(Key.Number8))
        {
            _weather.Schedule = _weather.Schedule is null ? Changeable : null;
            var ahead = _weather.Upcoming(60).Select(change => FormattableString.Invariant($"{change.Profile} in {change.StartsIn:F0} s"));
            Log.Info($"Weather demo: forecast {string.Join(", ", ahead)}.");
        }
        if (Pressed(Key.Number9))
        {
            Scene.Lighting = Scene.Lighting with { CloudShadowStrength = Scene.Lighting.CloudShadowStrength > 0 ? 0 : 1 };
            Log.Info($"Weather demo: cloud shadows {(Scene.Lighting.CloudShadowStrength > 0 ? "on" : "off")}.");
        }
        if (Pressed(Key.Number0))
        {
            if (_weather.Overridden) _weather.ResumeSchedule();
            else _weather.SetPreset(WeatherPreset.Storm);
        }
    }
}
