using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// Lights and shadows at night, one station each: a cinema with two projectors in a local fog volume, a grid of 100
/// clustered point lights under three spots, a room of LTC area lights with light cookies, pillars and terrain with
/// shadow-casting point lights, a sun-shadow yard, a studio with soft spot and area light shadows, a corridor of lamps with photometric
/// profiles beside two characters on light channels of their own, and a foggy hall with shadowed light beams. N switches to daylight for the sun's cascaded shadows; V moves
/// the camera between the overview and each station. U and Y step through the debug views. With <c>--shadow-shimmer &lt;metres&gt;</c>
/// (tools/shadow-shimmer-test.ps1) the scene starts in daylight at the still sun-shadow view and nudges the camera
/// sideways by that much: only shadow edges may change.
/// </summary>
internal sealed partial class LightingScene : DemoScene
{
    private static readonly Vector3 CinemaOrigin = new(-22, 0, 6);
    private static readonly Vector3 GridOrigin = new(0, 0, 8);
    private static readonly Vector3 AreaOrigin = new(19, 0, 6);
    private static readonly Vector3 PointShadowOrigin = new(0, 0.8f, -12);
    private static readonly Vector3 SunYardOrigin = new(46, 0, 0);
    private static readonly Vector3 SoftShadowOrigin = new(27, 0, -14);
    private static readonly Vector3 ProfileOrigin = new(-25, 0, -13);
    private static readonly Vector3 BeamOrigin = new(0, 0, 62); // Behind the overview.

    private static readonly (string Name, Vector3 Position, Vector3 Target)[] Views =
    [
        ("Overview", new(0, 17, 34), new(0, 0, -3)),
        ("Projectors", CinemaOrigin + new Vector3(5.85f, 3.55f, 7.3f), CinemaOrigin + new Vector3(-0.75f, 2, -2.5f)),
        ("Clustered lights", GridOrigin + new Vector3(4.5f, 4.2f, 9.5f), GridOrigin + new Vector3(0, 0, 0.5f)),
        ("Area lights", AreaOrigin + new Vector3(0.4f, 2.1f, 6.6f), AreaOrigin + new Vector3(0, 0.7f, 0)),
        ("Point shadows", PointShadowOrigin + new Vector3(1.7f, 8.4f, 17.5f), PointShadowOrigin + new Vector3(1.25f, 1.15f, 0)),
        ("Sun shadows", SunYardOrigin + new Vector3(3.2f, 2.2f, 4.2f), SunYardOrigin + new Vector3(0, 0.4f, 0)),
        ("Soft shadows", SoftShadowOrigin + new Vector3(0, 3.6f, 7.4f), SoftShadowOrigin + new Vector3(0, 0.5f, -0.6f)),
        ("Light profiles", ProfileOrigin + new Vector3(0.5f, 3.1f, 9.2f), ProfileOrigin + new Vector3(0.5f, 1.45f, -1.2f)),
        (BeamView, BeamOrigin + new Vector3(0.8f, 2.6f, 9.6f), BeamOrigin + new Vector3(2.6f, 2.1f, 0)),
    ];
    private const int SunShadowView = 5;

    private DirectionalLightSettings _daylight = null!;
    private Vector3 _daylightDirection;
    private bool _day;
    private int _view;
    private Vector3 _start;
    private DebugViewDemo _debugViews = null!;

    public override string Name => "lighting";
    public override string Description =>
        "Lights and shadows at night: projectors in fog, 100 clustered point lights, LTC area lights, point, spot and area shadows, light profiles and channels, shadowed beams in fog; N for daylight cascaded sun shadows.";

    public override bool FreeCamera => Options.ShimmerOffset is null;

    protected override void OnLoad()
    {
        _daylight = Sun.Components!.DirectionalLight!;
        _daylightDirection = SunDirection;
        Scene.Rendering.BloomStrength = 0.08f;
        Add("Ground", Shared.Ground, Paint(new(0.07f, 0.07f, 0.08f, 1), roughness: 0.95f, albedo: Shared.White),
            new(10, -0.05f, 0), new(4.5f, 1, 2.5f));

        BuildCinema(CinemaOrigin);
        BuildClusteredLights(GridOrigin);
        BuildAreaLights(AreaOrigin);
        BuildPointShadows(PointShadowOrigin);
        BuildSunYard(SunYardOrigin);
        BuildSoftShadows(SoftShadowOrigin);
        BuildProfiles(ProfileOrigin);
        BuildBeams(BeamOrigin);

        var shimmer = Options.ShimmerOffset is not null;
        SetDay(shimmer);
        SetView(shimmer ? SunShadowView : 0);
        _start = Scene.MainCamera.Position;
        _debugViews = _runtime.App.AddBehaviour<DebugViewDemo>(Scene.Root.Add(new Node("Debug views")));
        UpdateAreaLights(0);
        UpdatePointShadows();
    }

    /// <summary>Night: a dark sky and a faint blue moon, so the small lights carry the picture. Day: the default sky and sun.</summary>
    private void SetDay(bool day)
    {
        _day = day;
        if (day)
        {
            Scene.Lighting = Lighting.Default;
            Sun.PointAlong(_daylightDirection);
            Sun.Components = Sun.Components! with { DirectionalLight = _daylight };
        }
        else
        {
            Scene.Lighting = Lighting.Default with
            {
                SkyZenith = new(0.012f, 0.018f, 0.045f),
                SkyHorizon = new(0.035f, 0.035f, 0.05f),
                GroundColor = new(0.01f),
                CloudCoverage = 0,
            };
            SetSun(Vector3.Normalize(new Vector3(0.55f, -0.5f, -0.6f)), new(0.06f, 0.07f, 0.11f));
        }
        Scene.Rendering.Fog.ResetHistory();
    }

    private void SetView(int index)
    {
        _view = index;
        var (_, position, target) = Views[index];
        PlaceCamera(position, target);
        // Its lights would compete with the other stations' for shadow maps.
        _beamHall.Visible = Views[index].Name == BeamView;
        Scene.Rendering.Fog.ResetHistory();
    }

    /// <summary>Ten by ten small coloured point lights a few centimetres above a checker floor, and three props each under its own spot.</summary>
    private void BuildClusteredLights(Vector3 o)
    {
        Add("Grid floor", Shared.Ground, Paint(new Vector4(0.55f, 0.6f, 0.65f, 1), roughness: 0.9f, albedo: Shared.Checker), o, new(0.75f, 1, 0.75f));
        const int side = 10;
        const float spacing = 1.4f;
        for (var ix = 0; ix < side; ix++)
        for (var iz = 0; iz < side; iz++)
        {
            var hue = (ix * side + iz) / (float)(side * side);
            var position = new Vector3((ix - (side - 1) / 2f) * spacing, 0.25f, (iz - (side - 1) / 2f) * spacing);
            AddPointLight(o + position, SharedAssets.HueToRgb(hue) * 0.7f, range: 1.8f);
        }

        (Vector3 Position, Vector3 Target, Vector3 Color, Mesh Mesh, Vector3 Scale)[] spots =
        [
            (new Vector3(-3.5f, 3.4f, 1.6f), new Vector3(-2f, 0.3f, 0.6f), new Vector3(1f, 0.85f, 0.6f), Shared.Sphere, new Vector3(0.6f)),
            (new Vector3(1.5f, 3.6f, 2.2f), new Vector3(0f, 0.5f, 0f), new Vector3(0.5f, 0.7f, 1f), Shared.Cube, Vector3.One),
            (new Vector3(0.5f, 3.2f, 5.2f), new Vector3(0f, 0.35f, 2.6f), new Vector3(1f, 0.4f, 0.7f), Shared.Sphere, new Vector3(0.7f)),
        ];
        var white = Paint(new Vector4(0.85f, 0.85f, 0.85f, 1), roughness: 0.4f);
        foreach (var (position, target, color, mesh, scale) in spots)
        {
            AddSpotLight(o + position, target - position, color * 45f, range: 8f, innerAngle: 0.18f, outerAngle: 0.4f);
            Add("Spot target", mesh, white, o + target with { Y = scale.Y / 2 }, scale);
        }
    }

    /// <summary>
    /// Sun shadows on a plain grey floor: an alpha-tested fence whose shadow shows its holes, a thin panel, objects at
    /// several heights and a ring of pillars that reaches into the far cascades. Nothing here moves.
    /// </summary>
    private void BuildSunYard(Vector3 o)
    {
        Add("Yard floor", Shared.Ground, Paint(new Vector4(0.6f, 0.6f, 0.6f, 1), roughness: 0.9f), o, new(1.1f, 1, 1.1f));
        AddAlphaTestedFence(o + new Vector3(-5.5f, 1.2f, -1.6f));
        Add("Shimmer panel", Shared.Cube, Paint(new Vector4(0.8f, 0.2f, 0.2f, 1)),
            o + new Vector3(0.8f, 0.9f, 1.2f), new Vector3(1.2f, 0.05f, 0.8f));

        var stone = Paint(new Vector4(0.75f, 0.72f, 0.65f, 1), roughness: 0.7f);
        Add("Low cube", Shared.Cube, stone, o + new Vector3(-1.2f, 0.25f, 0.4f), new Vector3(0.5f));
        Add("Raised sphere", Shared.Sphere, stone, o + new Vector3(-0.2f, 1.4f, -0.8f), new Vector3(0.6f));
        Add("Column", Shared.Cube, stone, o + new Vector3(1.6f, 1.5f, -1.6f), new Vector3(0.3f, 3f, 0.3f));

        // A ring of pillars around the yard: far ones fall into the outer cascades, most are culled from the view.
        var red = Paint(new Vector4(0.9f, 0.15f, 0.1f, 1), roughness: 0.25f);
        for (var i = 0; i < 24; i++)
        {
            var angle = i * MathF.Tau / 24;
            Add($"Pillar {i}", Shared.Cube, red, o + new Vector3(MathF.Cos(angle) * 9f, 0.75f, MathF.Sin(angle) * 9f), new Vector3(0.4f, 1.5f, 0.4f));
        }
    }

    /// <summary>A thin panel with round holes (AlphaMode.Mask), lying flat so its shadow is a face-on copy of the holes.</summary>
    private void AddAlphaTestedFence(Vector3 position)
    {
        const int size = 128;
        var pixels = new byte[size * size * 4];
        for (var py = 0; py < size; py++)
        for (var px = 0; px < size; px++)
        {
            // 3x3 round holes; the rest is opaque wood.
            float cx = px / (size / 3f) % 1 - 0.5f, cy = py / (size / 3f) % 1 - 0.5f;
            var hole = cx * cx + cy * cy < 0.13f;
            var i = (py * size + px) * 4;
            pixels[i] = 150;
            pixels[i + 1] = 100;
            pixels[i + 2] = 55;
            pixels[i + 3] = (byte)(hole ? 0 : 255);
        }
        var material = Paint(Vector4.One, roughness: 0.8f, albedo: Own(new Texture(Device, size, size, pixels)));
        material.AlphaMode = AlphaMode.Mask;
        var fence = Add("Fence", Shared.Cube, material, position, new Vector3(1.5f, 1.4f, 0.04f));
        fence.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
    }

    public override void KeyDown(Key key)
    {
        switch (key)
        {
            case Key.V: SetView((_view + 1) % Views.Length); break;
            case Key.N: SetDay(!_day); break;
            default:
                AreaLightsKeyDown(key);
                PointShadowsKeyDown(key);
                SoftShadowsKeyDown(key);
                ProfilesKeyDown(key);
                BeamsKeyDown(key);
                _projectors.HandleKey(key);
                break;
        }
    }

    public override void Update(float deltaSeconds)
    {
        if (Options.ShimmerOffset is { } offset) Scene.MainCamera.Position = _start + Scene.MainCamera.Right * offset;
        _runtime.Update(Time);
        UpdateAreaLights(deltaSeconds);
        UpdatePointShadows();

        var lights = string.Join("  ", AreaLightNames.Select((name, i) => $"{i + 1} {name} {(_areaLightOn[i] ? "on" : "off")}"));
        var roughness = _areaFloor.Roughness.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
        var plane = Views[_view].Name == "Area lights" ? $"    G  Soft box plane {(_softBox.PlaneVisible ? "on" : "off")}" : "";
        if (Views[_view].Name == BeamView)
        {
            DrawHint($"V  View: {BeamView}    7  Beam quality {Scene.Rendering.Fog.BeamQuality}    0  Shape: {_beams.Shape}    " +
                string.Create(System.Globalization.CultureInfo.InvariantCulture, $",  Scattering {_beams.Scattering:0.#}    Z  Shadowed lights {_beams.Lights}"));
            return;
        }
        DrawHint($"V  View: {Views[_view].Name}    N  {(_day ? "Day" : "Night")}    {lights}    R  Floor roughness {roughness}    " +
            $"T  {(_stripPaused ? "Resume" : "Stop")} strip    C  Cookies {(_cookies ? "on" : "off")}\n" +
            "I  Image / Video    P  Play / Pause    J / K  Seek    S  Projector shadows    B  Beam    F  Optics    " +
            $"H  Point shadows {(_pointShadows ? "on" : "off")}    L  Point lights {_pointLightCount}{plane}\n" +
            $"O  Spot and area shadows {_softShadows.Mode}    M  Soft shadow quality {Scene.Rendering.SoftShadowQuality}    U / Y  Debug view {_debugViews.Current}    X  Lit corner    8  Swap light channels    9  Shift light profiles");
    }

    protected override void OnUnload()
    {
        if (_projectors.Video is { } video)
            Log.Info($"Projector video: {video.PresentedFrames} frames, PTS {video.PresentedTimestamp:F3} s.");
    }
}
