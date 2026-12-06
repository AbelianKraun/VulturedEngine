using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// Rectangular area lights at night: a warm soft box, a "TV" whose picture lights the room, a magenta panel and a cyan
/// strip that turns, over a glossy floor that shows their LTC reflections. The two light cookies (a spot with a window
/// gobo, a point light with a striped cube map) are off at the start.
/// </summary>
internal sealed class AreaLightsScene : DemoScene
{
    private static readonly float[] FloorRoughness = [0.08f, 0.2f, 0.4f, 0.7f];
    private static readonly string[] LightNames = ["Soft box", "TV", "Pannello", "Striscia"];

    private readonly RectLight[] _lights = new RectLight[4];
    private readonly bool[] _lightOn = [true, true, true, true];
    private Material _floor = null!;
    private SpotLight _goboSpot;
    private PointLight _stripedPoint;
    private int _roughness;
    private bool _cookies;
    private bool _paused;
    private float _stripAngle;

    public override string Name => "area-lights";
    public override string Description =>
        "Luci ad area LTC di notte: soft box, TV, pannello e striscia rotante sul pavimento lucido. 1-4 accendono le luci, R cambia la rugosità del pavimento, P ferma la striscia, K attiva i light cookie.";

    protected override void OnLoad()
    {
        PlaceCamera(new Vector3(0.4f, 2.1f, 6.6f), new Vector3(0, 0.7f, 0));
        // Night: no sun to speak of and a nearly black sky, so the rectangles light the scene on their own.
        Scene.Lighting = Lighting.Default with
        {
            SunDirection = Vector3.Normalize(new Vector3(0.3f, -1f, -0.4f)),
            SunColor = new Vector3(0.006f, 0.007f, 0.01f),
            SkyZenith = new Vector3(0.002f, 0.003f, 0.006f),
            SkyHorizon = new Vector3(0.004f, 0.004f, 0.006f),
            GroundColor = new Vector3(0.001f),
            CloudCoverage = 0,
        };

        _floor = Paint(new Vector4(0.32f, 0.33f, 0.36f, 1), roughness: FloorRoughness[_roughness], albedo: Shared.Checker);
        Add("Floor", Shared.Ground, _floor, Vector3.Zero);
        Add("Back wall", Shared.Cube, Paint(new Vector4(0.55f, 0.55f, 0.53f, 1), roughness: 0.9f),
            new Vector3(0, 2f, -4.1f), new Vector3(14f, 4f, 0.2f));

        Add("Gold ball", Shared.Sphere, Paint(new Vector4(1f, 0.78f, 0.34f, 1), metallic: 1f, roughness: 0.15f),
            new Vector3(-0.9f, 0.5f, 0.4f), new Vector3(1f));
        Add("Chalk ball", Shared.Sphere, Paint(new Vector4(0.85f, 0.85f, 0.85f, 1), roughness: 0.9f),
            new Vector3(0.75f, 0.45f, 1.3f), new Vector3(0.9f));
        Add("Lacquer block", Shared.Cube, Paint(new Vector4(0.03f, 0.03f, 0.035f, 1), roughness: 0.06f),
            new Vector3(0.6f, 0.5f, -1.3f), new Vector3(1f)).Transform.Rotation = Quaternion.CreateFromYawPitchRoll(0.55f, 0, 0);
        Add("Satin pillar", Shared.Cube, Paint(new Vector4(0.7f, 0.72f, 0.75f, 1), metallic: 1f, roughness: 0.35f),
            new Vector3(-2.4f, 1f, -1.6f), new Vector3(0.5f, 2f, 0.5f));

        // A large warm soft box above the left, aimed down and towards the camera so its reflection lands on the floor.
        _lights[0] = FacingRect(new Vector3(-2.2f, 2.5f, -1.1f), new Vector3(-0.6f, 0f, 1.6f), 1.2f, 0.6f,
            new Vector3(1f, 0.82f, 0.62f), intensity: 14f, range: 14f);
        // A "TV" on the back wall showing coloured bars: it lights the room with the picture's colours.
        var screen = Own(CreateTestCard(256, 144));
        _lights[1] = FacingRect(new Vector3(2.3f, 1.45f, -3.98f), new Vector3(2.3f, 1.45f, 0f), 1.0f, 0.56f,
            Vector3.One, intensity: 5f, range: 12f, image: screen);
        // A small magenta panel standing on the floor at the right, facing the middle.
        _lights[2] = FacingRect(new Vector3(3.3f, 0.75f, 0.9f), new Vector3(0.5f, 0.6f, 0.6f), 0.32f, 0.32f,
            new Vector3(1f, 0.15f, 0.55f), intensity: 16f, range: 9f);
        // The cyan strip, a tall thin tube that emits from both faces; Update turns it.
        _lights[3] = Strip(0);

        _goboSpot = WindowGoboSpot();
        _stripedPoint = StripedPoint();
        Update(0);
    }

    private SpotLight WindowGoboSpot()
    {
        var gobo = Own(CreateWindowGobo(256));
        var position = new Vector3(-1.4f, 2.4f, -0.4f);
        var target = new Vector3(-1.6f, 1.6f, -4f);
        return new SpotLight(position, target - position, new Vector3(1f, 0.95f, 0.8f) * 30f, Range: 8f,
            InnerAngle: 0.3f, OuterAngle: 0.42f, Cookie: gobo);
    }

    /// <summary>Stripes that sweep around the vertical axis, with a dark band near the poles.</summary>
    private PointLight StripedPoint()
    {
        var stripes = CubeTexture.Generate(128, direction =>
        {
            var azimuth = MathF.Atan2(direction.Z, direction.X);
            var band = MathF.Floor((azimuth + MathF.PI) / MathF.Tau * 8f);
            var color = SharedAssets.HueToRgb(band / 8f);
            var lit = MathF.Abs(MathF.Sin(azimuth * 4f)) > 0.35f && MathF.Abs(direction.Y) < 0.8f ? 1f : 0.05f;
            return color * lit;
        });
        stripes.Key = "generated/stripes";
        return new PointLight(new Vector3(1.6f, 1.1f, 2.4f), Vector3.One * 6f, Range: 4.5f, stripes);
    }

    private static RectLight Strip(float angle)
    {
        var right = new Vector3(MathF.Cos(angle), 0, -MathF.Sin(angle)) * 0.06f;
        return new RectLight(new Vector3(2.1f, 1.05f, 0.1f), right, Vector3.UnitY * 0.95f,
            new Vector3(0.25f, 0.85f, 1f), Intensity: 22f, Range: 10f, TwoSided: true);
    }

    public override void KeyDown(Key key)
    {
        switch (key)
        {
            case >= Key.Number1 and <= Key.Number4: _lightOn[key - Key.Number1] ^= true; break;
            case Key.R:
                _roughness = (_roughness + 1) % FloorRoughness.Length;
                _floor.Roughness = FloorRoughness[_roughness];
                break;
            case Key.P: _paused = !_paused; break;
            case Key.K: _cookies = !_cookies; break;
        }
    }

    public override void Update(float deltaSeconds)
    {
        if (!_paused) _stripAngle += deltaSeconds * 0.8f;
        _lights[3] = Strip(_stripAngle);

        Scene.RectLights.Clear();
        for (var i = 0; i < _lights.Length; i++)
            if (_lightOn[i]) Scene.RectLights.Add(_lights[i]);
        Scene.SpotLights.Clear();
        Scene.PointLights.Clear();
        if (_cookies)
        {
            Scene.SpotLights.Add(_goboSpot);
            Scene.PointLights.Add(_stripedPoint);
        }

        var lights = string.Join("  ", LightNames.Select((name, i) => $"{i + 1} {name} {(_lightOn[i] ? "on" : "off")}"));
        DrawHint(FormattableString.Invariant(
            $"{lights}    R  Rugosità {_floor.Roughness:F2}    P  {(_paused ? "Riprendi" : "Ferma")}    K  Cookie {(_cookies ? "on" : "off")}"));
    }

    /// <summary>White light through a window: an arched frame with a cross of bars, dark outside the frame.</summary>
    private Texture CreateWindowGobo(int size)
    {
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            float u = (x + 0.5f) / size * 2 - 1, v = (y + 0.5f) / size * 2 - 1;
            var inside = MathF.Abs(u) < 0.72f && v > -0.75f && v < 0.8f;
            var bar = MathF.Abs(u) < 0.06f || MathF.Abs(v - 0.02f) < 0.06f || MathF.Abs(u) > 0.62f && MathF.Abs(u) < 0.72f
                || v > 0.7f || v < -0.65f;
            var value = (byte)(inside && !bar ? 255 : 6);
            var i = (y * size + x) * 4;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = value;
            pixels[i + 3] = 255;
        }
        return new Texture(Device, size, size, pixels, srgb: true, name: "Window gobo") { Key = "generated/window-gobo" };
    }

    /// <summary>Vertical colour bars over a grey ramp, a white frame and a dark corner block that marks the bottom left.</summary>
    private Texture CreateTestCard(int width, int height)
    {
        Span<Vector3> bars =
        [
            new(1, 1, 1), new(1, 0.9f, 0), new(0, 0.9f, 0.9f), new(0, 0.8f, 0.1f), new(0.9f, 0, 0.8f), new(0.95f, 0.05f, 0.05f), new(0.1f, 0.2f, 0.95f),
        ];
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var color = y < height * 0.7f ? bars[x * bars.Length / width] : new Vector3((float)x / width);
            if (x < 5 || y < 5 || x >= width - 5 || y >= height - 5) color = Vector3.One;
            if (x < width / 6 && y >= height * 0.8f && y < height - 5 && x >= 5) color = Vector3.Zero;
            var i = (y * width + x) * 4;
            pixels[i] = (byte)(color.X * 255);
            pixels[i + 1] = (byte)(color.Y * 255);
            pixels[i + 2] = (byte)(color.Z * 255);
            pixels[i + 3] = 255;
        }
        return new Texture(Device, width, height, pixels, srgb: true, name: "Test card") { Key = "generated/test-card" };
    }

    /// <summary>A rectangle at <paramref name="center"/> whose front faces <paramref name="target"/>, with its top towards world up.</summary>
    private static RectLight FacingRect(
        Vector3 center, Vector3 target, float halfWidth, float halfHeight, Vector3 color, float intensity, float range,
        bool twoSided = false, Texture? image = null)
    {
        var normal = Vector3.Normalize(target - center);
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, normal));
        var up = Vector3.Cross(normal, right);
        return new RectLight(center, right * halfWidth, up * halfHeight, color, intensity, range, twoSided, image);
    }
}
