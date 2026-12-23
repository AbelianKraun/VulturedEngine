using System.Numerics;

namespace Vultured.Editor;

internal static class ScenePresentationEditing
{
    public const float ToRadians = MathF.PI / 180;

    public static Lighting SetEnvironment(Scene scene, Lighting value)
    {
        Color(value.SkyZenith, "skyZenith");
        Color(value.SkyHorizon, "skyHorizon");
        Color(value.GroundColor, "groundColor");
        Positive(value.ShadowDistance, "shadowDistance");
        InRange(value.CloudCoverage, "cloudCoverage", 0, 1);
        InRange(value.CloudDensity, "cloudDensity", 0);
        InRange(value.CloudAltitude, "cloudAltitude", 0);
        Positive(value.CloudThickness, "cloudThickness");
        Vector(new Vector3(value.WindVelocity, 0), "windVelocity");
        return scene.Lighting = value;
    }

    /// <summary>Checks the rendering settings after an inspector or tool changed them in place.</summary>
    public static void ValidateRendering(SceneRendering value)
    {
        Positive(value.Exposure, "exposure");
        InRange(value.BloomStrength, "bloom", 0);
        InRange(value.GodRayStrength, "godRays", 0);
        InRange(value.LensFlareStrength, "lensFlare", 0);
        var post = value.PostProcessing;
        if (!Enum.IsDefined(post.ToneMapping)) throw new ArgumentException("Set toneMapping to Aces or Neutral.");
        InRange(post.Contrast, "contrast", 0, 2);
        InRange(post.Saturation, "saturation", 0, 2);
        InRange(post.Temperature, "temperature", -1, 1);
        InRange(post.Vignette, "vignette", 0, 1);
        InRange(post.FilmGrain, "filmGrain", 0, 1);
        InRange(post.FocusDistance, "focusDistance", 0.1f, 100000);
        InRange(post.Aperture, "aperture", 0.7f, 64);
        InRange(post.FocalLength, "focalLength", 1, 300);
        InRange(post.ShutterAngle, "shutterAngle", 0, 360);
        InRange(post.MotionBlurMaxRadius, "motionBlurMaxRadius", 0, PostProcessMath.MaxMotionRadius);
        InRange(post.BackgroundBlurRadius, "backgroundBlurRadius", 0, 96);
        InRange(value.SpotShadowBudget, "spotShadowBudget", 0, Renderer.MaxShadowedSpotLights);
        InRange(value.SpotShadowDistance, "spotShadowDistance", 0);
        if (!Enum.IsDefined(value.SpriteSort)) throw new ArgumentException("Set spriteSort to Depth or Y.");
        if (!Enum.IsDefined(value.SoftShadowQuality)) throw new ArgumentException("Choose a soft shadow quality.");
        var outlines = value.Outlines;
        InRange(outlines.Thickness, "outlineThickness", 0, 12);
        InRange(outlines.DepthThreshold, "outlineDepthThreshold", 0.001f, 1);
        InRange(outlines.NormalThreshold, "outlineNormalThreshold", 0.01f, 2);
        InRange(outlines.Color.X, "outlineColor.r", 0, 1);
        InRange(outlines.Color.Y, "outlineColor.g", 0, 1);
        InRange(outlines.Color.Z, "outlineColor.b", 0, 1);
        InRange(outlines.Color.W, "outlineColor.a", 0, 1);
        var fog = value.Fog;
        InRange(fog.Density, "fogDensity", 0);
        InRange(fog.HeightFalloff, "fogHeightFalloff", 0);
        InRange(fog.BaseHeight, "fogBaseHeight", float.MinValue);
        InRange(fog.Anisotropy, "fogAnisotropy", -0.95f, 0.95f);
        InRange(fog.NoiseStrength, "fogNoiseStrength", 0, 1);
        Color(fog.Albedo, "fogAlbedo");
        Vector(fog.Wind, "fogWind");
        var screen = value.ScreenSpace;
        InRange(screen.OcclusionRadius, "occlusionRadius", 0.05f, 20);
        InRange(screen.OcclusionStrength, "occlusionStrength", 0, 1);
        InRange(screen.ReflectionDistance, "reflectionDistance", 1, 100);
        InRange(screen.ReflectionThickness, "reflectionThickness", 0.01f, 2);
        InRange(value.SubsurfaceRadius, "subsurfaceRadius", 0);
        InRange(value.SubsurfaceStrength, "subsurfaceStrength", 0, 1);
        InRange(value.WorldTextFogDensity, "worldTextFogDensity", 0);
    }
    private static void Vector(Vector3 value, string name)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z))
            throw new ArgumentException($"{name} requires finite coordinates.");
    }

    private static void Color(Vector3 value, string name)
    {
        Vector(value, name);
        if (value.X < 0 || value.Y < 0 || value.Z < 0)
            throw new ArgumentException($"{name} requires nonnegative linear RGB.");
    }

    private static void Positive(float value, string name) => InRange(value, name, 0.0001f);

    private static void InRange(float value, string name, float minimum, float maximum = float.MaxValue)
    {
        if (!float.IsFinite(value) || value < minimum || value > maximum)
            throw new ArgumentException($"{name} is outside the supported range [{minimum}, {maximum}].");
    }
}
