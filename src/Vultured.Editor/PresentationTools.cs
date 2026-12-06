using System.Numerics;
using System.Text.Json;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] PresentationTools() =>
    [
        Change("camera_lens_set", "Update the game camera lens, projection and clipping planes.", (scene, args) =>
        {
            var camera = scene.Camera;
            var projection = args.TextOrNull("projection")?.ToLowerInvariant() switch
            {
                null => camera.Projection,
                "perspective" => ProjectionMode.Perspective,
                "orthographic" => ProjectionMode.Orthographic,
                _ => throw new ArgumentException("projection must be Perspective or Orthographic."),
            };
            ScenePresentationEditing.SetLens(camera, projection,
                args.Number("fovDegrees") ?? camera.FieldOfView / ScenePresentationEditing.ToRadians,
                args.Number("orthographicSize") ?? camera.OrthographicSize, args.Number("near") ?? camera.Near, args.Number("far") ?? camera.Far);
            return CameraInfo(camera);
        }, [Value("projection", "Perspective or Orthographic.", false), Number("fovDegrees", "Vertical field of view in degrees."),
            Number("orthographicSize", "Orthographic half-height in world units."), Number("near", "Near clip distance."), Number("far", "Far clip distance.")]),
        Change("environment_set", "Update sun, procedural sky, shadows and volumetric cloud settings.", (scene, args) =>
        {
            var current = scene.Lighting;
            var wind = args.Vector("windVelocity");
            if (wind is not null && (wind.Length != 2 || wind.Any(value => !float.IsFinite(value))))
                throw new ArgumentException("windVelocity requires two finite numbers.");
            var settings = current with
            {
                SunDirection = Vec(args, "sunDirection", current.SunDirection), SunColor = Vec(args, "sunColor", current.SunColor),
                SkyZenith = Vec(args, "skyZenith", current.SkyZenith), SkyHorizon = Vec(args, "skyHorizon", current.SkyHorizon),
                GroundColor = Vec(args, "groundColor", current.GroundColor),
                ShadowDistance = args.Number("shadowDistance") ?? current.ShadowDistance,
                CloudCoverage = args.Number("cloudCoverage") ?? current.CloudCoverage, CloudDensity = args.Number("cloudDensity") ?? current.CloudDensity,
                CloudAltitude = args.Number("cloudAltitude") ?? current.CloudAltitude,
                CloudThickness = args.Number("cloudThickness") ?? current.CloudThickness,
                WindVelocity = wind is null ? current.WindVelocity : new Vector2(wind[0], wind[1]),
            };
            return EnvironmentInfo(ScenePresentationEditing.SetEnvironment(scene, settings));
        }, [Vector("sunDirection", "Direction the sunlight travels [x,y,z].", false), Vector("sunColor", "Linear RGB sunlight.", false),
            Vector("skyZenith", "Linear RGB zenith.", false), Vector("skyHorizon", "Linear RGB horizon.", false), Vector("groundColor", "Linear RGB ground.", false),
            Number("shadowDistance", "Directional shadow distance in metres."), Number("cloudCoverage", "Coverage from 0 to 1."),
            Number("cloudDensity", "Cloud density multiplier."), Number("cloudAltitude", "Base altitude in metres."),
            Number("cloudThickness", "Layer thickness in metres."), Vector("windVelocity", "Wind speed [x,z] in metres per second.", false, 2)]),
        Change("presentation_set", "Set an HDR skybox and the scene's rendering settings (Scene.Rendering).", (scene, args) =>
        {
            var rendering = scene.Rendering;
            var post = rendering.PostProcessing;
            var skybox = AssetKey(args, "skybox", rendering.SkyboxKey);
            if (skybox is not null && skybox != rendering.SkyboxKey) Assets.ValidateSkybox(skybox);
            rendering.SkyboxKey = skybox;
            rendering.Exposure = args.Number("exposure") ?? rendering.Exposure;
            rendering.BloomStrength = args.Number("bloom") ?? rendering.BloomStrength;
            rendering.GodRayStrength = args.Number("godRays") ?? rendering.GodRayStrength;
            rendering.LensFlareStrength = args.Number("lensFlare") ?? rendering.LensFlareStrength;
            post.Fxaa = args.Flag("fxaa") ?? post.Fxaa;
            post.Contrast = args.Number("contrast") ?? post.Contrast;
            post.Saturation = args.Number("saturation") ?? post.Saturation;
            post.Temperature = args.Number("temperature") ?? post.Temperature;
            post.Vignette = args.Number("vignette") ?? post.Vignette;
            post.FilmGrain = args.Number("filmGrain") ?? post.FilmGrain;
            post.DepthOfField = args.Flag("depthOfField") ?? post.DepthOfField;
            post.MotionBlur = args.Flag("motionBlur") ?? post.MotionBlur;
            rendering.Fog.Enabled = args.Flag("fog") ?? rendering.Fog.Enabled;
            rendering.Fog.Density = args.Number("fogDensity") ?? rendering.Fog.Density;
            rendering.ScreenSpace.AmbientOcclusion = args.Flag("ambientOcclusion") ?? rendering.ScreenSpace.AmbientOcclusion;
            rendering.ScreenSpace.Reflections = args.Flag("reflections") ?? rendering.ScreenSpace.Reflections;
            scene.LightUiTheme = args.Flag("lightUiTheme") ?? scene.LightUiTheme;
            ScenePresentationEditing.ValidateRendering(rendering);
            return RenderingInfo(scene);
        }, [Value("skybox", "Radiance .hdr asset, or an empty string for procedural sky.", false),
            Number("exposure", "Exposure multiplier."), Number("bloom", "Bloom strength."), Number("godRays", "God ray strength."),
            Number("lensFlare", "Lens flare strength."), Flag("fxaa", "Enable FXAA.", false),
            Number("contrast", "Contrast from 0 to 2."), Number("saturation", "Saturation from 0 to 2."),
            Number("temperature", "Temperature from -1 to 1."), Number("vignette", "Vignette from 0 to 1."),
            Number("filmGrain", "Film grain from 0 to 1."), Flag("depthOfField", "Enable depth of field.", false),
            Flag("motionBlur", "Enable motion blur.", false), Flag("fog", "Enable volumetric fog.", false),
            Number("fogDensity", "Fog extinction at the base height, per metre."),
            Flag("ambientOcclusion", "Enable GTAO.", false), Flag("reflections", "Enable screen-space reflections.", false),
            Flag("lightUiTheme", "Use the light game UI theme.", false)]),
        Change("light_set", "Add a light or update an existing light by its kind and index from scene_inspect.", (scene, args) =>
        {
            var kind = ParseLightKind(args);
            var index = args.Index("index");
            var current = index is { } existing ? ScenePresentationEditing.ReadLight(scene, kind, existing) : ScenePresentationEditing.DefaultLight;
            var changed = ScenePresentationEditing.SaveLight(scene, Assets, kind, index, current with
            {
                Position = Vec(args, "position", current.Position), Color = Vec(args, "color", current.Color),
                Range = args.Number("range") ?? current.Range, Direction = Vec(args, "direction", current.Direction),
                Right = Vec(args, "right", current.Right), Up = Vec(args, "up", current.Up),
                InnerDegrees = args.Number("innerDegrees") ?? current.InnerDegrees, OuterDegrees = args.Number("outerDegrees") ?? current.OuterDegrees,
                Intensity = args.Number("intensity") ?? current.Intensity, TwoSided = args.Flag("twoSided") ?? current.TwoSided,
                Image = AssetKey(args, "image", current.Image), CubeFaces = args.Strings("cubeFaces") ?? current.CubeFaces,
            });
            return DescribeLight(scene, kind, changed);
        }, [Kind(), new Parameter("index", "integer", "Zero-based index within this kind. Omit to add.", false),
            Vector("position", "World position.", false), Vector("color", "Linear HDR RGB.", false), Number("range", "Influence radius."),
            Vector("direction", "Spotlight direction.", false), Number("innerDegrees", "Spot inner half-angle."), Number("outerDegrees", "Spot outer half-angle."),
            Vector("right", "Rectangle right half-axis.", false), Vector("up", "Rectangle up half-axis.", false),
            Number("intensity", "Rectangle intensity multiplier."), Flag("twoSided", "Emit from both sides of a rectangle.", false),
            Value("image", "Spot or rectangle image asset. Empty string clears it.", false),
            new Parameter("cubeFaces", "array", "Point cookie faces +X,-X,+Y,-Y,+Z,-Z. Empty array clears it.", false, ElementType: "string")]),
        Change("light_remove", "Remove a light by kind and index from scene_inspect.", (scene, args) =>
        {
            var kind = ParseLightKind(args);
            var index = args.Index("index")!.Value;
            ScenePresentationEditing.RemoveLight(scene, kind, index);
            return new { kind = kind.ToString(), index };
        }, [Kind(), new Parameter("index", "integer", "Zero-based index within this kind.")], destructive: true),
    ];

    private static Vector3 Vec(JsonElement args, string name, Vector3 fallback) =>
        args.Vector(name) is { } value ? SceneEditing.Vector(value, name) : fallback;

    private static string? AssetKey(JsonElement args, string name, string? fallback) => args.TextOrNull(name) switch
    {
        null => fallback,
        "" => null,
        var key => key,
    };

    private static LightKind ParseLightKind(JsonElement args) => args.Text("kind").ToLowerInvariant() switch
    {
        "point" => LightKind.Point,
        "spot" => LightKind.Spot,
        "rectangle" => LightKind.Rectangle,
        _ => throw new ArgumentException("kind must be Point, Spot or Rectangle."),
    };

    private static Parameter Number(string name, string description) => new(name, "number", description, false);
    private static Parameter Kind() => Value("kind", "Point, Spot or Rectangle.");

    private static object EnvironmentInfo(Lighting light) => new
    {
        sunDirection = SceneEditing.Components(light.SunDirection), sunColor = SceneEditing.Components(light.SunColor),
        skyZenith = SceneEditing.Components(light.SkyZenith), skyHorizon = SceneEditing.Components(light.SkyHorizon),
        groundColor = SceneEditing.Components(light.GroundColor), light.ShadowDistance,
        light.CloudCoverage, light.CloudDensity, light.CloudAltitude, light.CloudThickness,
        windVelocity = new[] { light.WindVelocity.X, light.WindVelocity.Y },
    };

    private static object RenderingInfo(Scene scene)
    {
        var r = scene.Rendering;
        return new
        {
            skybox = r.SkyboxKey, r.Exposure, bloom = r.BloomStrength, godRays = r.GodRayStrength, lensFlare = r.LensFlareStrength,
            r.PostProcessing, scene.LightUiTheme,
            fog = new { r.Fog.Enabled, r.Fog.Density, r.Fog.HeightFalloff, r.Fog.BaseHeight, r.Fog.Anisotropy, r.Fog.NoiseStrength },
            screenSpace = new
            {
                r.ScreenSpace.AmbientOcclusion, r.ScreenSpace.Reflections, r.ScreenSpace.OcclusionRadius,
                r.ScreenSpace.OcclusionStrength, r.ScreenSpace.ReflectionDistance, r.ScreenSpace.ReflectionThickness,
            },
            outlines = new
            {
                r.Outlines.InvertedHull, r.Outlines.ScreenSpace, r.Outlines.Thickness, r.Outlines.DepthThreshold,
                r.Outlines.NormalThreshold, color = new[] { r.Outlines.Color.X, r.Outlines.Color.Y, r.Outlines.Color.Z, r.Outlines.Color.W },
            },
            r.SubsurfaceRadius, r.SubsurfaceStrength, r.WorldTextFogDensity,
            timeOfDay = r.TimeOfDay is { } clock ? new { clock.Hour, date = clock.Date.ToString("yyyy-MM-dd"), clock.Latitude, clock.Speed } : null,
        };
    }

    private static object[] LightInfo(Scene scene) => Enum.GetValues<LightKind>()
        .SelectMany(kind => Enumerable.Range(0, ScenePresentationEditing.Count(scene, kind)).Select(index => DescribeLight(scene, kind, index)))
        .ToArray();

    private static object DescribeLight(Scene scene, LightKind kind, int index)
    {
        var value = ScenePresentationEditing.ReadLight(scene, kind, index);
        return new
        {
            kind = kind.ToString(), index, position = SceneEditing.Components(value.Position),
            color = SceneEditing.Components(value.Color), value.Range,
            direction = kind == LightKind.Spot ? SceneEditing.Components(value.Direction) : null,
            innerDegrees = kind == LightKind.Spot ? value.InnerDegrees : (float?)null,
            outerDegrees = kind == LightKind.Spot ? value.OuterDegrees : (float?)null,
            right = kind == LightKind.Rectangle ? SceneEditing.Components(value.Right) : null,
            up = kind == LightKind.Rectangle ? SceneEditing.Components(value.Up) : null,
            intensity = kind == LightKind.Rectangle ? value.Intensity : (float?)null,
            twoSided = kind == LightKind.Rectangle ? value.TwoSided : (bool?)null,
            value.Image, value.CubeFaces,
        };
    }
}
