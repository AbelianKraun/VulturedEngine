using System.Numerics;
using System.Text.Json;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] PresentationTools() =>
    [
        Change("environment_set", "Update the procedural sky, shadow distance, volumetric clouds and global wind. The sun is a node with a directionalLight component.", (scene, args) =>
        {
            var current = scene.Lighting;
            var wind = args.Vector("windVelocity");
            if (wind is not null && (wind.Length != 2 || wind.Any(value => !float.IsFinite(value))))
                throw new ArgumentException("windVelocity requires two finite numbers.");
            var settings = current with
            {
                SkyZenith = Vec(args, "skyZenith", current.SkyZenith), SkyHorizon = Vec(args, "skyHorizon", current.SkyHorizon),
                GroundColor = Vec(args, "groundColor", current.GroundColor),
                ShadowDistance = args.Number("shadowDistance") ?? current.ShadowDistance,
                CloudCoverage = args.Number("cloudCoverage") ?? current.CloudCoverage, CloudDensity = args.Number("cloudDensity") ?? current.CloudDensity,
                CloudAltitude = args.Number("cloudAltitude") ?? current.CloudAltitude,
                CloudThickness = args.Number("cloudThickness") ?? current.CloudThickness,
                CloudShadowStrength = args.Number("cloudShadowStrength") ?? current.CloudShadowStrength,
                CloudShadowSoftness = args.Number("cloudShadowSoftness") ?? current.CloudShadowSoftness,
                CumulusClouds = args.Flag("cumulusClouds") ?? current.CumulusClouds,
                WindVelocity = wind is null ? current.WindVelocity : new Vector2(wind[0], wind[1]),
            };
            var gusts = scene.Wind.Settings with
            {
                Gustiness = args.Number("windGustiness") ?? scene.Wind.Settings.Gustiness,
                GustFrequency = args.Number("windGustFrequency") ?? scene.Wind.Settings.GustFrequency,
                Turbulence = args.Number("windTurbulence") ?? scene.Wind.Settings.Turbulence,
            };
            gusts.Validate();
            ScenePresentationEditing.SetEnvironment(scene, settings);
            scene.Wind.Settings = gusts;
            return EnvironmentInfo(scene);
        }, [Vector("skyZenith", "Linear RGB zenith.", false), Vector("skyHorizon", "Linear RGB horizon.", false), Vector("groundColor", "Linear RGB ground.", false),
            Number("shadowDistance", "Directional shadow distance in metres."), Number("cloudCoverage", "Coverage from 0 to 1."),
            Number("cloudDensity", "Cloud density multiplier."), Number("cloudAltitude", "Base altitude in metres."),
            Number("cloudThickness", "Layer thickness in metres."),
            Number("cloudShadowStrength", "Darkness of the clouds' shadows from 0 (none) to 1."), Number("cloudShadowSoftness", "Width of their edges in metres."), Flag("cumulusClouds", "Use rounded cumulus clouds.", false), Vector("windVelocity", "Global wind [x,z] in metres per second.", false, 2),
            Number("windGustiness", "Share by which gusts raise and lower the global wind, 0 to 1."), Number("windGustFrequency", "Gusts per second."),
            Number("windTurbulence", "Speed of the eddies as a share of the wind's, 0 to 2.")]),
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
            post.ToneMapping = Choice(args, "toneMapping", post.ToneMapping);
            post.Fxaa = args.Flag("fxaa") ?? post.Fxaa;
            post.Contrast = args.Number("contrast") ?? post.Contrast;
            post.Saturation = args.Number("saturation") ?? post.Saturation;
            post.Temperature = args.Number("temperature") ?? post.Temperature;
            post.Tint = args.Number("tint") ?? post.Tint;
            post.Lift = Vec(args, "lift", post.Lift);
            post.Gamma = Vec(args, "gamma", post.Gamma);
            post.Gain = Vec(args, "gain", post.Gain);
            var lut = AssetKey(args, "lut", post.Lut);
            if (lut is not null && lut != post.Lut) Assets.ValidateColorTable(lut);
            post.Lut = lut;
            post.LutStrength = args.Number("lutStrength") ?? post.LutStrength;
            post.AutoExposure = args.Flag("autoExposure") ?? post.AutoExposure;
            post.Metering = Choice(args, "metering", post.Metering);
            post.ExposureCompensation = args.Number("exposureCompensation") ?? post.ExposureCompensation;
            post.MinEv = args.Number("minEv") ?? post.MinEv;
            post.MaxEv = args.Number("maxEv") ?? post.MaxEv;
            post.AdaptationSpeedUp = args.Number("adaptationSpeedUp") ?? post.AdaptationSpeedUp;
            post.AdaptationSpeedDown = args.Number("adaptationSpeedDown") ?? post.AdaptationSpeedDown;
            post.Vignette = args.Number("vignette") ?? post.Vignette;
            post.FilmGrain = args.Number("filmGrain") ?? post.FilmGrain;
            post.DepthOfField = args.Flag("depthOfField") ?? post.DepthOfField;
            post.MotionBlur = args.Flag("motionBlur") ?? post.MotionBlur;
            rendering.Fog.Enabled = args.Flag("fog") ?? rendering.Fog.Enabled;
            rendering.Fog.Density = args.Number("fogDensity") ?? rendering.Fog.Density;
            rendering.Fog.FollowWind = args.Flag("fogFollowsWind") ?? rendering.Fog.FollowWind;
            if (args.TryGetProperty("fogLightChannels", out var fogChannels)) rendering.Fog.LightChannels = fogChannels.GetUInt32();
            rendering.Fog.BeamQuality = Choice(args, "fogBeams", rendering.Fog.BeamQuality);
            rendering.ScreenSpace.AmbientOcclusion = args.Flag("ambientOcclusion") ?? rendering.ScreenSpace.AmbientOcclusion;
            rendering.ScreenSpace.Reflections = args.Flag("reflections") ?? rendering.ScreenSpace.Reflections;
            rendering.ReflectionProbeFaceBudget = args.Index("reflectionProbeFaces") ?? rendering.ReflectionProbeFaceBudget;
            rendering.Transparency = Choice(args, "transparency", rendering.Transparency);
            rendering.LodBias = args.Number("lodBias") ?? rendering.LodBias;
            rendering.TextureWaitSeconds = args.Number("textureWaitSeconds") ?? rendering.TextureWaitSeconds;
            rendering.ShadowLodOffset = args.Index("shadowLodOffset") ?? rendering.ShadowLodOffset;
            rendering.SpriteSort = Choice(args, "spriteSort", rendering.SpriteSort);
            rendering.SpriteLighting = Choice(args, "spriteLighting", rendering.SpriteLighting);
            scene.LightUiTheme = args.Flag("lightUiTheme") ?? scene.LightUiTheme;
            ScenePresentationEditing.ValidateRendering(rendering);
            return RenderingInfo(scene);
        }, [Value("skybox", "Radiance .hdr asset, or an empty string for procedural sky.", false),
            Value("toneMapping", "Aces, Neutral to show colours up to 1 as authored, or AgX, AgXPunchy or AgXGolden, which fade bright colours to white.", false),
            Number("exposure", "Exposure multiplier."), Number("bloom", "Bloom strength."), Number("godRays", "God ray strength."),
            Number("lensFlare", "Lens flare strength."), Flag("fxaa", "Enable FXAA.", false),
            Number("contrast", "Contrast from 0 to 2."), Number("saturation", "Saturation from 0 to 2."),
            Number("temperature", "Temperature from -1 to 1."), Number("tint", "Green (-1) to magenta (1) white balance."),
            Vector("lift", "Added to the shadows per channel, -1 to 1.", false), Vector("gamma", "Midtones per channel, 0.1 to 5.", false),
            Vector("gain", "Highlights per channel, 0 to 4.", false),
            Value("lut", "Color table image asset, or an empty string for none.", false), Number("lutStrength", "Color table strength from 0 to 1."),
            Flag("autoExposure", "Adapt the exposure to the picture's brightness.", false),
            Value("metering", "CenterWeighted or Average.", false), Number("exposureCompensation", "Stops added to automatic exposure."),
            Number("minEv", "Darkest metered brightness, in stops above middle grey."), Number("maxEv", "Brightest metered brightness, in stops above middle grey."),
            Number("adaptationSpeedUp", "Adaptation rate to a brighter picture, per second."),
            Number("adaptationSpeedDown", "Adaptation rate to a darker picture, per second."),
            Number("vignette", "Vignette from 0 to 1."),
            Number("filmGrain", "Film grain from 0 to 1."), Flag("depthOfField", "Enable depth of field.", false),
            Flag("motionBlur", "Enable motion blur.", false), Flag("fog", "Enable volumetric fog.", false),
            Number("fogDensity", "Fog extinction at the base height, per metre."),
            Flag("fogFollowsWind", "The fog noise drifts with the scene's global wind.", false),
            new Parameter("fogLightChannels", "integer", "Unsigned layer bits of the fog: lights with one of them in their channels shine into it.", false),
            Value("fogBeams", "How finely point and spot lights with shadows cast them in the fog: Off, Low, Medium or High.", false),
            Flag("ambientOcclusion", "Enable GTAO.", false), Flag("reflections", "Enable screen-space reflections.", false),
            new Parameter("reflectionProbeFaces", "integer", "Faces of new reflection probe pictures drawn per frame, 0 to 6.", false),
            Value("transparency", "Transparent meshes: Sorted by distance, or WeightedBlended, which averages the layers of a pixel in any order.", false),
            Number("lodBias", "How large meshes count when their level of detail is chosen. 2 keeps each level up to twice the distance."),
            Number("textureWaitSeconds", "The most seconds the loading screen stays until the textures in view are sharp, 0 to 60."),
            new Parameter("shadowLodOffset", "integer", "How many levels of detail simpler than the mesh its shadow is drawn, 0 to 8.", false),
            Value("spriteSort", "Orders sprites of one sorting layer and order: Depth, or Y for top-down games.", false),
            Value("spriteLighting", "What lights lit sprites: SceneAndLights2D or Lights2DOnly.", false),
            Flag("lightUiTheme", "Use the light game UI theme.", false)]),
    ];

    private static Vector3 Vec(JsonElement args, string name, Vector3 fallback) =>
        args.Vector(name) is { } value ? SceneEditing.Vector(value, name) : fallback;

    private static string? AssetKey(JsonElement args, string name, string? fallback) => args.TextOrNull(name) switch
    {
        null => fallback,
        "" => null,
        var key => key,
    };

    private static Parameter Number(string name, string description) => new(name, "number", description, false);

    private static object EnvironmentInfo(Scene scene)
    {
        var (light, wind) = (scene.Lighting, scene.Wind.Settings);
        return new
        {
            skyZenith = SceneEditing.Components(light.SkyZenith), skyHorizon = SceneEditing.Components(light.SkyHorizon),
            groundColor = SceneEditing.Components(light.GroundColor), light.ShadowDistance,
            light.CloudCoverage, light.CloudDensity, light.CloudAltitude, light.CloudThickness, light.CloudShadowStrength, light.CloudShadowSoftness, light.CumulusClouds,
            windVelocity = new[] { light.WindVelocity.X, light.WindVelocity.Y },
            windGustiness = wind.Gustiness, windGustFrequency = wind.GustFrequency, windTurbulence = wind.Turbulence,
        };
    }

    private static object RenderingInfo(Scene scene)
    {
        var r = scene.Rendering;
        return new
        {
            skybox = r.SkyboxKey, r.Exposure, bloom = r.BloomStrength, godRays = r.GodRayStrength, lensFlare = r.LensFlareStrength,
            r.PostProcessing, scene.LightUiTheme, reflectionProbeFaces = r.ReflectionProbeFaceBudget, r.LodBias, r.ShadowLodOffset, r.TextureWaitSeconds,
            fog = new { r.Fog.Enabled, r.Fog.Density, r.Fog.HeightFalloff, r.Fog.BaseHeight, r.Fog.Anisotropy, r.Fog.NoiseStrength, r.Fog.FollowWind, r.Fog.LightChannels, beams = r.Fog.BeamQuality },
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
            r.Transparency, r.SpriteSort, r.SpriteLighting, r.SubsurfaceRadius, r.SubsurfaceStrength, r.WorldTextFogDensity,
            timeOfDay = r.TimeOfDay is { } clock ? new { clock.Hour, date = clock.Date.ToString("yyyy-MM-dd"), clock.Latitude, clock.Speed } : null,
        };
    }
}
