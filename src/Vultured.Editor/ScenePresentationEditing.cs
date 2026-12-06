using System.Numerics;

namespace Vultured.Editor;

internal enum LightKind { Point, Spot, Rectangle }

internal sealed record LightSettings(Vector3 Position, Vector3 Color, float Range)
{
    public Vector3 Direction { get; init; } = -Vector3.UnitY;
    public Vector3 Right { get; init; } = Vector3.UnitX;
    public Vector3 Up { get; init; } = Vector3.UnitZ;
    public float InnerDegrees { get; init; } = 20;
    public float OuterDegrees { get; init; } = 35;
    public float Intensity { get; init; } = 1;
    public bool TwoSided { get; init; }
    public string? Image { get; init; }
    public string[]? CubeFaces { get; init; }
    public bool CastShadows { get; init; }
    public PointShadowResolution ShadowResolution { get; init; }
    public float ShadowBias { get; init; } = 1f;
}

internal static class ScenePresentationEditing
{
    public const float ToRadians = MathF.PI / 180;
    public static LightSettings DefaultLight { get; } = new(new(0, 3, 0), new(5, 5, 5), 10);

    public static void SetLens(Camera camera, ProjectionMode projection, float fovDegrees, float orthographicSize, float near, float far)
    {
        InRange(fovDegrees, "fovDegrees", 1, 175);
        Positive(orthographicSize, "orthographicSize");
        Positive(near, "near");
        Positive(far, "far");
        if (far <= near) throw new ArgumentException("far must be greater than near.");
        camera.Projection = projection;
        camera.FieldOfView = fovDegrees * ToRadians;
        camera.OrthographicSize = orthographicSize;
        camera.Near = near;
        camera.Far = far;
    }

    public static Lighting SetEnvironment(Scene scene, Lighting value)
    {
        Direction(value.SunDirection, "sunDirection");
        Color(value.SunColor, "sunColor");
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
    public static int Count(Scene scene, LightKind kind) => kind switch
    {
        LightKind.Point => scene.PointLights.Count,
        LightKind.Spot => scene.SpotLights.Count,
        LightKind.Rectangle => scene.RectLights.Count,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static LightSettings ReadLight(Scene scene, LightKind kind, int index)
    {
        CheckIndex(scene, kind, index);
        return kind switch
        {
            LightKind.Point => Describe(scene.PointLights[index]),
            LightKind.Spot => Describe(scene.SpotLights[index]),
            LightKind.Rectangle => Describe(scene.RectLights[index]),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    public static int SaveLight(Scene scene, ProjectAssets assets, LightKind kind, int? index, LightSettings value)
    {
        if (index is { } existing) CheckIndex(scene, kind, existing);
        else if (scene.PointLights.Count + scene.SpotLights.Count + scene.RectLights.Count >= Renderer.MaxLights)
            throw new InvalidOperationException($"A scene can have at most {Renderer.MaxLights} lights.");
        Vector(value.Position, "position");
        Color(value.Color, "color");
        Positive(value.Range, "range");
        switch (kind)
        {
            case LightKind.Point:
            {
                var previous = index is { } n ? scene.PointLights[n] : default;
                var key = value.CubeFaces is { Length: > 0 } faces ? string.Join(';', faces) : null;
                var oldKey = previous.Cookie?.Key ?? previous.CookieKey;
                if (key is not null && key != oldKey) assets.LoadCube(key);
                return Replace(scene.PointLights, index, new PointLight(value.Position, value.Color, value.Range,
                    key == oldKey ? previous.Cookie : null)
                {
                    CookieKey = key, CastShadows = value.CastShadows, ShadowResolution = value.ShadowResolution,
                    ShadowBias = Math.Clamp(value.ShadowBias, 0f, 10f),
                });
            }
            case LightKind.Spot:
            {
                var previous = index is { } n ? scene.SpotLights[n] : default;
                var oldKey = previous.Cookie?.Key ?? previous.CookieKey;
                Direction(value.Direction, "direction");
                InRange(value.OuterDegrees, "outerDegrees", 0.1f, 89);
                InRange(value.InnerDegrees, "innerDegrees", 0, value.OuterDegrees);
                if (value.Image is { } key && key != oldKey) assets.ValidateImage(key);
                return Replace(scene.SpotLights, index, new SpotLight(value.Position, value.Direction, value.Color, value.Range,
                    value.InnerDegrees * ToRadians, value.OuterDegrees * ToRadians,
                    value.Image == oldKey ? previous.Cookie : null) { CookieKey = value.Image });
            }
            case LightKind.Rectangle:
            {
                var previous = index is { } n ? scene.RectLights[n] : default;
                var oldKey = previous.Image?.Key ?? previous.ImageKey;
                Direction(value.Right, "right");
                Direction(value.Up, "up");
                if (MathF.Abs(Vector3.Dot(Vector3.Normalize(value.Right), Vector3.Normalize(value.Up))) > 0.001f)
                    throw new ArgumentException("right and up must be perpendicular.");
                InRange(value.Intensity, "intensity", 0);
                if (value.Image is { } key && key != oldKey) assets.ValidateImage(key);
                return Replace(scene.RectLights, index, new RectLight(value.Position, value.Right, value.Up, value.Color,
                    value.Intensity, value.Range, value.TwoSided, value.Image == oldKey ? previous.Image : null)
                    { ImageKey = value.Image });
            }
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }

    public static void RemoveLight(Scene scene, LightKind kind, int index)
    {
        CheckIndex(scene, kind, index);
        switch (kind)
        {
            case LightKind.Point: scene.PointLights.RemoveAt(index); break;
            case LightKind.Spot: scene.SpotLights.RemoveAt(index); break;
            case LightKind.Rectangle: scene.RectLights.RemoveAt(index); break;
        }
    }

    private static LightSettings Describe(PointLight light) => new(light.Position, light.Color, light.Range)
    {
        CubeFaces = (light.Cookie?.Key ?? light.CookieKey)?.Split(';'),
        CastShadows = light.CastShadows, ShadowResolution = light.ShadowResolution, ShadowBias = light.ShadowBias,
    };

    private static LightSettings Describe(SpotLight light) => new(light.Position, light.Color, light.Range)
    {
        Direction = light.Direction, InnerDegrees = light.InnerAngle / ToRadians, OuterDegrees = light.OuterAngle / ToRadians,
        Image = light.Cookie?.Key ?? light.CookieKey,
    };

    private static LightSettings Describe(RectLight light) => new(light.Position, light.Color, light.Range)
    {
        Right = light.Right, Up = light.Up, Intensity = light.Intensity, TwoSided = light.TwoSided,
        Image = light.Image?.Key ?? light.ImageKey,
    };

    private static void CheckIndex(Scene scene, LightKind kind, int index)
    {
        if ((uint)index >= (uint)Count(scene, kind)) throw new ArgumentException($"{kind} light {index} does not exist.");
    }

    private static int Replace<T>(List<T> list, int? index, T value)
    {
        if (index is { } existing)
        {
            list[existing] = value;
            return existing;
        }
        list.Add(value);
        return list.Count - 1;
    }

    private static void Vector(Vector3 value, string name)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z))
            throw new ArgumentException($"{name} requires finite coordinates.");
    }

    private static void Direction(Vector3 value, string name)
    {
        Vector(value, name);
        if (!float.IsFinite(value.LengthSquared()) || value.LengthSquared() < 1e-8f)
            throw new ArgumentException($"{name} must have a nonzero, finite length.");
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
