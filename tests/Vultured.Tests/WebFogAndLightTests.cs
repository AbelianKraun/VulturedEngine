using System.Numerics;

namespace Vultured.Tests;

public sealed class WebFogAndLightTests
{
    private static (Scene Scene, Matrix4x4 ViewProjection) Street(int lamps)
    {
        var scene = new Scene();
        scene.CreateCamera("Main Camera", Vector3.Zero, -Vector3.UnitZ, new CameraSettings { Main = true });
        for (var i = 0; i < lamps; i++)
            scene.CreatePointLight($"Lamp {i}", new Vector3(i % 2 == 0 ? -3 : 3, 3, -4 - 5 * i), new PointLightSettings { Range = 6 });
        scene.CreatePointLight("Behind", new Vector3(0, 3, 30), new PointLightSettings { Range = 6 });
        return (scene, WebSceneRendering.ViewProjection(scene.MainCamera, 16f / 9));
    }

    private static List<WebLight> Select(Scene scene, in Matrix4x4 viewProjection)
    {
        var lights = new LightGather();
        lights.Add(scene, sun: true);
        var selected = new List<WebLight>();
        WebSceneRendering.SelectLights(lights, viewProjection, scene.MainCamera.Position, 16, selected);
        return selected;
    }

    [Fact]
    public void WebLightsNearestTheViewWinTheSixteenSlots()
    {
        var (scene, viewProjection) = Street(lamps: 20);
        var selected = Select(scene, viewProjection);

        // The 16 lamps nearest the camera, nearest first; the far lamps and the one behind the camera are left out.
        Assert.Equal(Enumerable.Range(0, 16).Select(i => new WebLight(LightType.Point, i)), selected);

        // A script that walks the camera down the street brings the far lamps in.
        scene.MainCamera.Position = new Vector3(0, 1.7f, -60);
        selected = Select(scene, WebSceneRendering.ViewProjection(scene.MainCamera, 16f / 9));
        Assert.Contains(new WebLight(LightType.Point, 19), selected);
        Assert.DoesNotContain(new WebLight(LightType.Point, 0), selected);
    }

    [Fact]
    public void WebFlashlightStaysLitAmongMoreLampsThanSlots()
    {
        var (scene, viewProjection) = Street(lamps: 20);
        var flashlight = scene.CreateSpotLight("Flashlight", new Vector3(0.3f, -0.2f, 0), -Vector3.UnitZ,
            new SpotLightSettings { Intensity = 55, Range = 26, Cookie = "Textures/flashlight_cookie.png" });
        var lights = new LightGather();
        lights.Add(scene, sun: true);
        var selected = new List<WebLight>();
        WebSceneRendering.SelectLights(lights, viewProjection, scene.MainCamera.Position, 16, selected);
        Assert.Equal(new WebLight(LightType.Spot, 0), selected[0]);
        Assert.Equal(16, selected.Count);

        // Switching it off from a script frees its slot for the next lamp.
        flashlight.Components = flashlight.Components! with { SpotLight = flashlight.Components.SpotLight! with { Intensity = 0 } };
        selected = Select(scene, viewProjection);
        Assert.DoesNotContain(selected, light => light.Type == LightType.Spot);
        Assert.Equal(16, selected.Count);
    }

    [Fact]
    public void WebAreaLightsCompeteForSlotsAndPackAsDesktop()
    {
        var (scene, viewProjection) = Street(lamps: 0);
        var tube = scene.CreateAreaLight("Tube", new Vector3(0, 2.5f, -6), Quaternion.Identity,
            new AreaLightSettings { Color = new(0.8f, 0.9f, 1), Intensity = 12, Size = new(1.2f, 0.1f), TwoSided = true, Range = 8 });
        var lights = new LightGather();
        lights.Add(scene, sun: true);
        var selected = new List<WebLight>();
        WebSceneRendering.SelectLights(lights, viewProjection, Vector3.Zero, 16, selected);
        Assert.Equal(new WebLight(LightType.Area, 0), Assert.Single(selected));

        var gpu = LightPacking.Rect(lights.Rects[0], -1);
        Assert.Equal(new Vector3(0.8f, 0.9f, 1) * 12, gpu.ColorOffset.AsVector3());
        var world = RectLightQuad.World(lights.Rects[0])!.Value;
        // The glowing quad's corner (1, 1) lands on the rectangle's corner: centre plus right plus up half-extents.
        var corner = Vector3.Transform(new Vector3(1, 1, 0), world);
        Assert.True(Vector3.Distance(new Vector3(-0.6f, 2.55f, -6), corner) < 1e-5f, corner.ToString());

        tube.Visible = false;
        Assert.Empty(Select(scene, viewProjection));
    }

    [Fact]
    public void WebFogUniformsFollowTheSceneSettingsAndTheWeather()
    {
        var scene = new Scene();
        var fog = scene.Rendering.Fog;
        var history = new FogHistory();
        var viewProjection = Matrix4x4.CreatePerspectiveFieldOfView(1, 1.5f, 0.1f, 200);
        Assert.Equal(Vector4.Zero, history.Prepare(fog, viewProjection, 0.1f, 200, 0, null, out _));

        // A script turns the fog on and adds a clearing.
        fog.Enabled = true;
        fog.Density = 0.1f;
        fog.SetVolumes([FogVolume.ClearBox(new Vector3(12, 2, -18), new Vector3(4.6f, 2.1f, 5.1f), 0.9f)]);
        var grid = history.Prepare(fog, viewProjection, 0.1f, 200, 3, null, out var uniforms);
        Assert.Equal(new Vector4(FogMath.Slices, MathF.Log(2000), 0, 0), grid);
        Assert.Equal(new Vector4(0, 0, 0, 1), uniforms.PreviousGrid with { X = 0, Y = 0 });
        Assert.Equal(0.1f, uniforms.Height.X);
        Assert.Equal(new Vector4(12, 2, -18, 0.9f), uniforms.Volumes[0]);
        Assert.Equal(new Vector4(4.6f, 2.1f, 5.1f, 2), uniforms.Volumes[1]);
        Assert.Equal(new Vector4(fog.Wind * 3, 0), uniforms.Drift);

        // The next frame reprojects; a settings change from a script drops the history.
        history.Prepare(fog, viewProjection, 0.1f, 200, 3.1f, null, out uniforms);
        Assert.Equal(1, uniforms.PreviousGrid.Z);
        fog.Density = 0.2f;
        history.Prepare(fog, viewProjection, 0.1f, 200, 3.2f, null, out uniforms);
        Assert.Equal(0, uniforms.PreviousGrid.Z);

        // Weather fog only thickens it and drives the noise with its wind.
        var storm = WeatherState.For(WeatherPreset.Storm) with { FogDensity = 0.5f };
        history.Prepare(fog, viewProjection, 0.1f, 200, 3.3f, storm, out uniforms);
        Assert.Equal(0.5f, uniforms.Height.X);
        var drifted = uniforms.Drift.AsVector3();
        history.Prepare(fog, viewProjection, 0.1f, 200, 4.3f, storm, out uniforms);
        Assert.True(Vector3.Distance(new(storm.Wind.X, 0, storm.Wind.Y), uniforms.Drift.AsVector3() - drifted) < 1e-3f);
        fog.Enabled = false;
        Assert.NotEqual(Vector4.Zero, history.Prepare(fog, viewProjection, 0.1f, 200, 4.4f, storm, out _));
        Assert.Equal(Vector4.Zero, history.Prepare(fog, viewProjection, 0.1f, 200, 4.5f, null, out _));
    }

    [Fact]
    public void WebLightImagesResampleToTheLayerSize()
    {
        byte[] checker = [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255];
        var resized = WebSceneRendering.ResizeRgba(checker, 2, 2, 4);
        Assert.Equal(4 * 4 * 4, resized.Length);
        Assert.Equal(checker[..4], resized[..4]);
        Assert.Equal(checker[12..], resized[^4..]);
        Assert.Equal(checker, WebSceneRendering.ResizeRgba(checker, 2, 2, 2));
    }

    [Fact]
    public void LinearLightImagesAreEncodedForTheSrgbLayers()
    {
        byte[] pixels = [0, 255, 188, 77];
        WebSceneRendering.EncodeSrgb(pixels);
        // Black and white stay, mid linear grey brightens, alpha is untouched.
        Assert.Equal([0, 255, 223, 77], pixels);
    }

    [Fact]
    public void A_behaviour_assigns_and_removes_script_cookies_that_the_frame_gathers()
    {
        var scene = new Scene();
        var spot = scene.CreateSpotLight("Window", new Vector3(0, 4, 0), -Vector3.UnitY, new SpotLightSettings { Range = 9 });
        var lamp = scene.CreatePointLight("Lamp", new Vector3(2, 2, 0), new PointLightSettings { Range = 6 });
        var panel = scene.CreateAreaLight("Panel", new Vector3(0, 2, -3), Quaternion.Identity, new AreaLightSettings());
        // A scene's key resolves through the player; the script's own textures replace it.
        var authored = new DynamicTexture(4, 4);
        scene.ResolveSceneTexture = (_, _) => authored;
        spot.Components = spot.Components! with { SpotLight = spot.Components.SpotLight! with { Cookie = "gobo.png" } };
        var services = FluidTests.Services(scene);
        using var scripts = new ScriptSession(scene, null!, services, null);
        var script = scripts.Add(spot, new CookieScript(lamp, panel));

        var lights = new LightGather();
        lights.Add(scene, sun: false);
        Assert.Same(script.Window, Assert.Single(lights.Spots).Cookie);
        Assert.Same(script.Stars, Assert.Single(lights.Points).Cookie);
        Assert.Same(script.Window, Assert.Single(lights.Rects).Image);
        Assert.Equal(8, LightPacking.Point(lights.Points[0], 8).Extra.Z);

        scripts.Update(new Time());
        lights.Clear();
        lights.Add(scene, sun: false);
        Assert.Null(lights.Spots[0].Cookie);
        Assert.Null(lights.Points[0].Cookie);
        Assert.Null(lights.Rects[0].Image);

        // A new key in the settings resolves again, over what the script assigned.
        spot.Components = spot.Components! with { SpotLight = spot.Components.SpotLight! with { Cookie = "other.png" } };
        lights.Clear();
        lights.Add(scene, sun: false);
        Assert.Same(authored, lights.Spots[0].Cookie);
        Assert.Same(authored, services.GetLight(spot)!.Cookie);
    }

    /// <summary>Example script: gives the spot and the area light a painted window and the lamp a cube cookie, then removes them.</summary>
    private sealed class CookieScript(Node lamp, Node panel) : Behaviour
    {
        public DynamicTexture Window { get; } = new(8, 8);
        public CubeTexture Stars { get; } = CubeTexture.Generate(2, direction => direction.Y > 0 ? Vector3.UnitZ : Vector3.UnitX);

        public override void Start()
        {
            Window.SetPixels(new TexelRect(0, 0, 4, 4), new byte[4 * 4 * 4]);
            App.GetLight(Node)!.Cookie = Window;
            App.GetLight(lamp)!.CubeCookie = Stars;
            App.GetLight(panel)!.Cookie = Window;
        }

        public override void Update(Time time)
        {
            App.GetLight(Node)!.Cookie = null;
            App.GetLight(lamp)!.CubeCookie = null;
            App.GetLight(panel)!.Cookie = null;
        }
    }
}
