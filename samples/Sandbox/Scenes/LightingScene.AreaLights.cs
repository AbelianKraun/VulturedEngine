using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// The area-light station: a warm soft box, a "TV" whose picture lights the room, a magenta panel and a cyan strip that
/// turns, over a glossy floor that shows their LTC reflections. The two light cookies (a spot with a window gobo, a
/// point light with a striped cube map) are off at the start.
/// </summary>
internal sealed partial class LightingScene
{
    private static readonly float[] AreaFloorRoughness = [0.08f, 0.2f, 0.4f, 0.7f];
    private static readonly string[] AreaLightNames = ["Soft box", "TV", "Panel", "Strip"];

    private readonly Node[] _areaLights = new Node[4];
    private SoftBoxDemo _softBox = null!;
    private readonly bool[] _areaLightOn = [true, true, true, true];
    private Material _areaFloor = null!;
    private Node _goboSpot = null!;
    private Node _stripedPoint = null!;
    private int _roughness;
    private bool _cookies;
    private bool _stripPaused;
    private float _stripAngle;

    private void BuildAreaLights(Vector3 o)
    {
        _areaFloor = Paint(new Vector4(0.32f, 0.33f, 0.36f, 1), roughness: AreaFloorRoughness[_roughness], albedo: Shared.Checker);
        Add("Area floor", Shared.Ground, _areaFloor, o, new(0.5f, 1, 0.5f));
        Add("Back wall", Shared.Cube, Paint(new Vector4(0.55f, 0.55f, 0.53f, 1), roughness: 0.9f),
            o + new Vector3(0, 2f, -4.1f), new Vector3(10f, 4f, 0.2f));

        Add("Gold ball", Shared.Sphere, Paint(new Vector4(1f, 0.78f, 0.34f, 1), metallic: 1f, roughness: 0.15f),
            o + new Vector3(-0.9f, 0.5f, 0.4f), new Vector3(1f));
        Add("Chalk ball", Shared.Sphere, Paint(new Vector4(0.85f, 0.85f, 0.85f, 1), roughness: 0.9f),
            o + new Vector3(0.75f, 0.45f, 1.3f), new Vector3(0.9f));
        Add("Lacquer block", Shared.Cube, Paint(new Vector4(0.03f, 0.03f, 0.035f, 1), roughness: 0.06f),
            o + new Vector3(0.6f, 0.5f, -1.3f), new Vector3(1f)).Transform.Rotation = Quaternion.CreateFromYawPitchRoll(0.55f, 0, 0);
        Add("Satin pillar", Shared.Cube, Paint(new Vector4(0.7f, 0.72f, 0.75f, 1), metallic: 1f, roughness: 0.35f),
            o + new Vector3(-2.4f, 1f, -1.6f), new Vector3(0.5f, 2f, 0.5f));

        // A large warm soft box above the left, aimed down and towards the camera so its reflection lands on the floor.
        _areaLights[0] = FacingRect(o + new Vector3(-2.2f, 2.5f, -1.1f), o + new Vector3(-0.6f, 0f, 1.6f), 1.2f, 0.6f,
            new Vector3(1f, 0.82f, 0.62f), intensity: 14f, range: 14f);
        _softBox = _runtime.App.AddBehaviour<SoftBoxDemo>(_areaLights[0]);
        // A "TV" on the back wall showing coloured bars: it lights the room with the picture's colours.
        var screen = Own(CreateTestCard(256, 144));
        _areaLights[1] = FacingRect(o + new Vector3(2.3f, 1.45f, -3.98f), o + new Vector3(2.3f, 1.45f, 0f), 1.0f, 0.56f,
            Vector3.One, intensity: 5f, range: 12f, image: screen);
        // A small magenta panel standing on the floor at the right, facing the middle.
        _areaLights[2] = FacingRect(o + new Vector3(3.3f, 0.75f, 0.9f), o + new Vector3(0.5f, 0.6f, 0.6f), 0.32f, 0.32f,
            new Vector3(1f, 0.15f, 0.55f), intensity: 16f, range: 9f);
        // The cyan strip, a tall thin tube that emits from both faces; UpdateAreaLights turns it.
        _areaLights[3] = AddAreaLight(o + new Vector3(2.1f, 1.05f, 0.1f), StripRight(0), Vector3.UnitY * 0.95f,
            new Vector3(0.25f, 0.85f, 1f), intensity: 22f, range: 10f, twoSided: true, name: "Strip");

        _goboSpot = WindowGoboSpot(o);
        _stripedPoint = StripedPoint(o);
    }

    private Node WindowGoboSpot(Vector3 o)
    {
        var gobo = Own(CreateWindowGobo(256));
        var position = o + new Vector3(-1.4f, 2.4f, -0.4f);
        var target = o + new Vector3(-1.6f, 1.6f, -4f);
        var spot = AddSpotLight(position, target - position, new Vector3(1f, 0.95f, 0.8f) * 30f, range: 8f,
            innerAngle: 0.3f, outerAngle: 0.42f, name: "Gobo spot");
        spot.Runtime.Light!.Cookie = gobo;
        return spot;
    }

    /// <summary>Stripes that sweep around the vertical axis, with a dark band near the poles.</summary>
    private Node StripedPoint(Vector3 o)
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
        var point = AddPointLight(o + new Vector3(1.6f, 1.1f, 2.4f), Vector3.One * 6f, range: 4.5f, name: "Striped point");
        point.Runtime.Light!.CubeCookie = stripes;
        return point;
    }

    private static Vector3 StripRight(float angle) => new Vector3(MathF.Cos(angle), 0, -MathF.Sin(angle)) * 0.06f;

    private void AreaLightsKeyDown(Key key)
    {
        switch (key)
        {
            case >= Key.Number1 and <= Key.Number4: _areaLightOn[key - Key.Number1] ^= true; break;
            case Key.R:
                _roughness = (_roughness + 1) % AreaFloorRoughness.Length;
                _areaFloor.Roughness = AreaFloorRoughness[_roughness];
                break;
            case Key.T: _stripPaused = !_stripPaused; break;
            case Key.C: _cookies = !_cookies; break;
            case Key.G: _softBox.TogglePlane(); break;
        }
    }

    /// <summary>G hides only the soft box plane. Key 1 switches the entire light on and off.</summary>
    internal sealed class SoftBoxDemo : Behaviour
    {
        public bool PlaneVisible => App.GetLight(Node)!.ShowPlane;

        public void TogglePlane()
        {
            var light = App.GetLight(Node)!;
            light.ShowPlane = !light.ShowPlane;
            Log.Info($"Area light demo: soft box plane {(light.ShowPlane ? "visible" : "hidden")}, intensity {light.Intensity}.");
        }
    }

    private void UpdateAreaLights(float deltaSeconds)
    {
        if (!_stripPaused) _stripAngle += deltaSeconds * 0.8f;
        _areaLights[3].Transform.Rotation = AreaRotation(StripRight(_stripAngle), Vector3.UnitY);
        for (var i = 0; i < _areaLights.Length; i++) _areaLights[i].Visible = _areaLightOn[i];
        _goboSpot.Visible = _stripedPoint.Visible = _cookies;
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
    private Node FacingRect(
        Vector3 center, Vector3 target, float halfWidth, float halfHeight, Vector3 color, float intensity, float range,
        bool twoSided = false, Texture? image = null)
    {
        var normal = Vector3.Normalize(target - center);
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, normal));
        var up = Vector3.Cross(normal, right);
        return AddAreaLight(center, right * halfWidth, up * halfHeight, color, intensity, range, twoSided, image);
    }
}
