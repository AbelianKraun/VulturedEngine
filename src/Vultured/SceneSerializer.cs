using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>
/// Saves and loads a <see cref="Scene"/> as JSON. Meshes and materials are GPU objects, so nodes
/// store string keys and loading resolves them through caller-supplied functions.
/// </summary>
public static partial class SceneSerializer
{
    public const int CurrentVersion = 1;

#if !VULTURED_BROWSER
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        IncludeFields = true,
    };

    public static string Save(Scene scene) => JsonSerializer.Serialize(Describe(scene, ToDto(scene.Root)), Options);

    private static SceneDto Describe(Scene scene, NodeDto? root) =>
        new()
        {
            Version = CurrentVersion,
            Root = root,
            Camera = ToDto(scene.Camera),
            Lighting = ToDto(scene.Lighting),
            Rendering = ToDto(scene.Rendering),
            Baking = scene.Baking == new SceneBakeSettings() ? null : scene.Baking,
            LightUiTheme = scene.LightUiTheme ? true : null,
            Ocean = scene.Ocean,
            MirrorBudget = scene.MirrorBudget == 3 ? null : scene.MirrorBudget,
            DecalBudget = scene.DecalBudget == DecalSettings.DefaultBudget ? null : scene.DecalBudget,
            DecalsEnabled = scene.DecalsEnabled ? null : false,
            Landscape = scene.Landscape,
            Weather = scene.Weather is { } weather ? new(weather.Preset, weather.TransitionSeconds, weather.Seed) : null,
            PointLights = scene.PointLights.ConvertAll(l => new PointLightDto(
                Vec(l.Position), Vec(l.Color), l.Range, KeyOf(l.Cookie, l.Cookie is null ? l.CookieKey : l.Cookie.Key),
                l.CastShadows, l.ShadowResolution, l.ShadowBias)),
            SpotLights = scene.SpotLights.ConvertAll(l => new SpotLightDto(
                Vec(l.Position), Vec(l.Direction), Vec(l.Color), l.Range, l.InnerAngle, l.OuterAngle, KeyOf(l.Cookie, l.Cookie is null ? l.CookieKey : l.Cookie.Key))),
            RectLights = scene.RectLights.ConvertAll(l => new RectLightDto(
                Vec(l.Position), Vec(l.Right), Vec(l.Up), Vec(l.Color), l.Intensity, l.Range, l.TwoSided, KeyOf(l.Image, l.Image is null ? l.ImageKey : l.Image.Key))),
        };

    internal static JsonElement SaveSettings(Scene scene) => JsonSerializer.SerializeToElement(Describe(scene, null), CompactOptions);

    internal static string SaveNodeFields(Node node) => JsonSerializer.Serialize(ToDto(node, includeChildren: false), CompactOptions);

    private static readonly JsonSerializerOptions CompactOptions = new(Options) { WriteIndented = false };

    /// <summary>The key of a light's texture, or null (with a warning) when the texture has none and cannot be saved.</summary>
    private static string? KeyOf(object? texture, string? key)
    {
        if (texture is not null && key is null)
            Log.Warning("A light uses a texture without a Key; the scene is saved without it.");
        return key;
    }

#endif
    /// <summary>
    /// Rebuilds a scene. A resolver that returns null leaves the node's mesh or material unset,
    /// but the key is kept so the scene can be saved again. Light cookies and area-light images come from the
    /// texture resolvers by their <see cref="Texture.Key"/>; without one (or when it returns null) the light has none.
    /// </summary>
    /// <exception cref="NotSupportedException">The document's format version is missing or not supported.</exception>
    /// <exception cref="JsonException">The document is not valid scene JSON.</exception>
#if VULTURED_BROWSER
    public static Scene Load(string json)
#else
    public static Scene Load(
        string json, Func<string, Mesh?> resolveMesh, Func<string, Material?> resolveMaterial,
        Func<string, Texture?>? resolveTexture = null, Func<string, CubeTexture?>? resolveCube = null)
#endif
    {
        int? version;
        using (var probe = JsonDocument.Parse(json))
            version = probe.RootElement.ValueKind == JsonValueKind.Object
                && probe.RootElement.TryGetProperty("version", out var v) && v.TryGetInt32(out var n) ? n : null;

        if (version != CurrentVersion)
            throw new NotSupportedException(
                $"Unsupported scene format version {(version?.ToString() ?? "(missing)")}; this build reads version {CurrentVersion}.");

#if VULTURED_BROWSER
        var document = JsonSerializer.Deserialize(json, SceneJson.Default.SceneDto)
#else
        var document = JsonSerializer.Deserialize<SceneDto>(json, Options)
#endif
            ?? throw new JsonException("Scene document is empty.");

        var scene = new Scene();
        Apply(document.Root ?? throw new JsonException("Scene document has no root node."), scene.Root
#if !VULTURED_BROWSER
            , resolveMesh, resolveMaterial
#endif
        );
        if (document.Camera is { } camera) scene.Camera = FromDto(camera);
        if (document.Lighting is { } lighting) scene.Lighting = FromDto(lighting);
        if (document.Baking is { } baking) scene.Baking = baking;
        if (document.Rendering is { } rendering) scene.Rendering = FromDto(rendering);
        scene.LightUiTheme = document.LightUiTheme == true;
        scene.Ocean = document.Ocean;
        scene.MirrorBudget = document.MirrorBudget ?? 3;
        scene.DecalBudget = document.DecalBudget ?? DecalSettings.DefaultBudget;
        scene.DecalsEnabled = document.DecalsEnabled ?? true;
        scene.Landscape = document.Landscape;
        if (document.Weather is { } weather)
            scene.Weather = new WeatherSystem(weather.Preset, weather.Seed) { TransitionSeconds = weather.TransitionSeconds };
        if (document.ElectricArcs is { Count: > 0 } arcs) MigrateElectricArcs(scene, arcs);
        foreach (var light in document.PointLights ?? [])
        {

#if !VULTURED_BROWSER
            var cookie = Resolve(light.Cookie, resolveCube);
#endif
            scene.PointLights.Add(new PointLight(
                Vec(light.Position), Vec(light.Color), light.Range
#if !VULTURED_BROWSER
                , cookie
#endif
            )
            {
#if VULTURED_BROWSER
                CookieKey = light.Cookie,
#else
                CookieKey = cookie is null ? light.Cookie : null,
#endif
                CastShadows = light.CastShadows, ShadowResolution = light.ShadowResolution, ShadowBias = light.ShadowBias,
            });
        }
        foreach (var light in document.SpotLights ?? [])
        {
#if !VULTURED_BROWSER
            var cookie = Resolve(light.Cookie, resolveTexture);
#endif
            scene.SpotLights.Add(new SpotLight(
                Vec(light.Position), Vec(light.Direction), Vec(light.Color), light.Range, light.InnerAngle, light.OuterAngle
#if !VULTURED_BROWSER
                , cookie
#endif
                )
            {
#if VULTURED_BROWSER
                CookieKey = light.Cookie,
#else
                CookieKey = cookie is null ? light.Cookie : null,
#endif
            });
        }
        foreach (var light in document.RectLights ?? [])
        {
#if !VULTURED_BROWSER
            var image = Resolve(light.Image, resolveTexture);
#endif
            scene.RectLights.Add(new RectLight(
                Vec(light.Position), Vec(light.Right), Vec(light.Up), Vec(light.Color), light.Intensity, light.Range,
                light.TwoSided
#if !VULTURED_BROWSER
                , image
#endif
                )
            {
#if VULTURED_BROWSER
                ImageKey = light.Image,
#else
                ImageKey = image is null ? light.Image : null,
#endif
            });
        }
        return scene;
    }

#if !VULTURED_BROWSER
    private static T? Resolve<T>(string? key, Func<string, T?>? resolver) where T : class =>
        key is null ? null : resolver?.Invoke(key);

#endif
    private static void Apply(NodeDto dto, Node node
#if !VULTURED_BROWSER
        , Func<string, Mesh?> resolveMesh, Func<string, Material?> resolveMaterial
#endif
    )
    {
        node.Name = dto.Name;
        if (dto.Id is { } id && id != Guid.Empty) node.Id = id;
        node.Behaviours.AddRange(dto.Behaviours ?? []);
        node.Components = dto.Components;
        node.Prefab = dto.Prefab;
        node.Visible = dto.Visible;
        node.LayerMask = dto.LayerMask ?? 1;
        node.Tag = dto.Tag;
        node.RayMask = dto.RayMask ?? byte.MaxValue;
        node.Transform.Position = Vec(dto.Position);
        node.Transform.Rotation = new Quaternion(dto.Rotation.X, dto.Rotation.Y, dto.Rotation.Z, dto.Rotation.W);
        node.Transform.Scale = Vec(dto.Scale);
        node.MeshKey = dto.MeshKey;
        node.MaterialKey = dto.MaterialKey;
#if !VULTURED_BROWSER
        if (dto.MeshKey is not null) node.Mesh = resolveMesh(dto.MeshKey);
        if (dto.MaterialKey is not null) node.Material = resolveMaterial(dto.MaterialKey);
#endif
        foreach (var child in dto.Children ?? [])
            Apply(child, node.Add(new Node())
#if !VULTURED_BROWSER
                , resolveMesh, resolveMaterial
#endif
            );
    }

#if !VULTURED_BROWSER
    private static NodeDto ToDto(Node node) => ToDto(node, includeChildren: true);

    private static NodeDto ToDto(Node node, bool includeChildren) => new()
    {
        Name = node.Name,
        Id = node.Id,
        Behaviours = node.Behaviours.Count == 0 ? null : [.. node.Behaviours],
        Components = node.Components,
        Prefab = node.Prefab,
        Visible = node.Visible,
        LayerMask = node.LayerMask == 1 ? null : node.LayerMask,
        Tag = node.Tag,
        RayMask = node.RayMask == byte.MaxValue ? null : node.RayMask,
        Position = Vec(node.Transform.Position),
        Rotation = new QuatDto(node.Transform.Rotation.X, node.Transform.Rotation.Y, node.Transform.Rotation.Z, node.Transform.Rotation.W),
        Scale = Vec(node.Transform.Scale),
        MeshKey = node.MeshKey,
        MaterialKey = node.MaterialKey,
        Children = includeChildren ? node.Children.Where(child => !child.Transient).Select(ToDto).ToList() : null,
    };

    internal static JsonObject SaveSubtree(Node node) => JsonSerializer.SerializeToNode(ToDto(node), Options)!.AsObject();

    internal static Node LoadSubtree(JsonObject data)
    {
        var node = new Node();
        Apply(data.Deserialize<NodeDto>(Options) ?? throw new JsonException("Invalid node."), node, _ => null, _ => null);
        return node;
    }

    internal static PrefabLink ReadPrefabLink(JsonNode data) =>
        data.Deserialize<PrefabLink>(Options) ?? throw new JsonException("Invalid prefab link.");

    internal static JsonNode SavePrefabLink(PrefabLink link) => JsonSerializer.SerializeToNode(link, Options)!;

#endif
    private static CameraDto ToDto(Camera c) => new(Vec(c.Position), c.Yaw, c.Pitch, c.FieldOfView, c.Near, c.Far,
        c.Projection, c.OrthographicSize, c.Viewport);

    private static Camera FromDto(CameraDto c) => new()
    {
        Position = Vec(c.Position), Yaw = c.Yaw, Pitch = c.Pitch, FieldOfView = c.FieldOfView, Near = c.Near, Far = c.Far,
        Projection = c.Projection ?? ProjectionMode.Perspective, OrthographicSize = c.OrthographicSize ?? 5,
        Viewport = c.Viewport ?? ViewportRect.Full,
    };

    // Lighting fields beyond the constructor (ShadowDistance, clouds) are mapped here and in FromDto below;
    // if Lighting renames one, adapt the matching line in each.
    private static LightingDto ToDto(Lighting l) => new(
        Vec(l.SunDirection), Vec(l.SunColor), Vec(l.SkyZenith), Vec(l.SkyHorizon), Vec(l.GroundColor), l.ShadowDistance,
        l.CloudCoverage, l.CloudDensity, l.CloudAltitude, l.CloudThickness, l.WindVelocity.X, l.WindVelocity.Y);

    // Fields added after version 1 are nullable in the DTO, so older files fall back to the Lighting defaults.
    private static Lighting FromDto(LightingDto l)
    {
        var d = Lighting.Default;
        return new Lighting(Vec(l.SunDirection), Vec(l.SunColor), Vec(l.SkyZenith), Vec(l.SkyHorizon), Vec(l.GroundColor))
        {
            ShadowDistance = l.ShadowDistance ?? d.ShadowDistance,
            CloudCoverage = l.CloudCoverage ?? d.CloudCoverage,
            CloudDensity = l.CloudDensity ?? d.CloudDensity,
            CloudAltitude = l.CloudAltitude ?? d.CloudAltitude,
            CloudThickness = l.CloudThickness ?? d.CloudThickness,
            WindVelocity = new Vector2(l.WindX ?? d.WindVelocity.X, l.WindZ ?? d.WindVelocity.Y),
        };
    }

    // Runtime objects (the skybox image and custom passes) are not saved; SkyboxKey names the skybox asset instead.
#if !VULTURED_BROWSER
    private static RenderingDto ToDto(SceneRendering r) => new()
    {
        Exposure = r.Exposure, BloomStrength = r.BloomStrength, GodRayStrength = r.GodRayStrength, LensFlareStrength = r.LensFlareStrength,
        PointShadowBudget = r.PointShadowBudget, PointShadowDistance = r.PointShadowDistance,
        RayTracing = r.RayTracing,
        PostProcessing = r.PostProcessing, ScreenSpace = r.ScreenSpace, Outlines = r.Outlines,
        Fog = new FogDto
        {
            Enabled = r.Fog.Enabled, Density = r.Fog.Density, HeightFalloff = r.Fog.HeightFalloff, BaseHeight = r.Fog.BaseHeight,
            Albedo = Vec(r.Fog.Albedo), Anisotropy = r.Fog.Anisotropy, Wind = Vec(r.Fog.Wind), NoiseStrength = r.Fog.NoiseStrength,
            Volumes = r.Fog.Volumes.IsEmpty ? null : [.. r.Fog.Volumes.ToArray().Select(v => new FogVolumeDto(
                Vec(v.CenterDensity.AsVector3()), Vec(v.ExtentsShape.AsVector3()), v.CenterDensity.W, v.ExtentsShape.W > 0))],
        },
        SubsurfaceRadius = r.SubsurfaceRadius, SubsurfaceStrength = r.SubsurfaceStrength, WorldTextFogDensity = r.WorldTextFogDensity,
        TimeOfDay = r.TimeOfDay is { } clock ? new TimeOfDayDto(clock.Hour, clock.Date, clock.Latitude, clock.Speed) : null,
        Skybox = r.SkyboxKey,
    };

#endif
    private static SceneRendering FromDto(RenderingDto r)
    {
        var rendering = new SceneRendering
        {
            Exposure = r.Exposure, BloomStrength = r.BloomStrength, GodRayStrength = r.GodRayStrength, LensFlareStrength = r.LensFlareStrength,
            PointShadowBudget = r.PointShadowBudget, PointShadowDistance = r.PointShadowDistance,
            RayTracing = r.RayTracing ?? new(),
            PostProcessing = r.PostProcessing ?? new(), ScreenSpace = r.ScreenSpace ?? new(), Outlines = r.Outlines ?? new(),
            SubsurfaceRadius = r.SubsurfaceRadius, SubsurfaceStrength = r.SubsurfaceStrength, WorldTextFogDensity = r.WorldTextFogDensity,
            TimeOfDay = r.TimeOfDay is { } clock
                ? new TimeOfDay { Date = clock.Date, Hour = clock.Hour, Latitude = clock.Latitude, Speed = clock.Speed } : null,
            SkyboxKey = r.Skybox,
        };
        if (r.Fog is { } fog)
        {
            var target = rendering.Fog;
            target.Enabled = fog.Enabled;
            target.Density = fog.Density;
            target.HeightFalloff = fog.HeightFalloff;
            target.BaseHeight = fog.BaseHeight;
            target.Albedo = Vec(fog.Albedo);
            target.Anisotropy = fog.Anisotropy;
            target.Wind = Vec(fog.Wind);
            target.NoiseStrength = fog.NoiseStrength;
            target.SetVolumes([.. (fog.Volumes ?? []).Select(v => v.Sphere
                ? FogVolume.Sphere(Vec(v.Center), v.HalfExtents.X, v.Density)
                : FogVolume.Box(Vec(v.Center), Vec(v.HalfExtents), v.Density))]);
        }
        return rendering;
    }

    private static Vec3Dto Vec(Vector3 v) => new(v.X, v.Y, v.Z);
    private static Vector3 Vec(Vec3Dto v) => new(v.X, v.Y, v.Z);

    private readonly record struct Vec3Dto(float X, float Y, float Z);
    private readonly record struct QuatDto(float X, float Y, float Z, float W);
    private sealed record CameraDto(Vec3Dto Position, float Yaw, float Pitch, float FieldOfView, float Near, float Far,
        ProjectionMode? Projection, float? OrthographicSize, ViewportRect? Viewport);
    private sealed record LightingDto(
        Vec3Dto SunDirection, Vec3Dto SunColor, Vec3Dto SkyZenith, Vec3Dto SkyHorizon, Vec3Dto GroundColor, float? ShadowDistance,
        float? CloudCoverage, float? CloudDensity, float? CloudAltitude, float? CloudThickness, float? WindX, float? WindZ);
    private sealed record WeatherDto(WeatherPreset Preset, float TransitionSeconds, int Seed);
    private static void MigrateElectricArcs(Scene scene, List<ElectricArcDto> arcs)
    {
        var root = scene.Root;
        var nodes = Scene.AuthoredNodes(root).ToLookup(node => node.Id);
        for (var i = 0; i < arcs.Count; i++)
        {
            var arc = arcs[i];
            var start = arc.StartNode is { } startId ? nodes[startId].FirstOrDefault() : null;
            var end = arc.EndNode is { } endId ? nodes[endId].FirstOrDefault() : null;
            var node = (start ?? root).Add(new Node($"Electric arc {i + 1}"));
            node.Transform.Position = start is null ? ToLocal(root, Vec(arc.Start)) : Vec(arc.Start);
            var endWorld = Vec(arc.End);
            var endOffset = end is null ? Vector3.Zero : endWorld;
            if (start is not null && end is null)
            {
                end = root.Add(new Node($"Electric arc {i + 1} endpoint"));
                end.Transform.Position = ToLocal(root, endWorld);
            }
            node.ElectricArc = new ElectricArcSettings
            {
                EndNode = end?.Id.ToString(), EndOffset = ToLocal(node, endWorld), EndNodeOffset = endOffset,
                Color = Vec(arc.Color), Width = arc.Width, Intensity = arc.Intensity, LightRange = arc.LightRange,
                RefreshSeconds = arc.RefreshSeconds, Sparks = arc.Sparks, LayerMask = arc.LayerMask, Seed = arc.Seed,
            };
        }

        static Vector3 ToLocal(Node node, Vector3 world) =>
            Matrix4x4.Invert(node.WorldMatrix, out var inverse) ? Vector3.Transform(world, inverse) : world;
    }

    private sealed record ElectricArcDto(Vec3Dto Start, Vec3Dto End, Guid? StartNode, Guid? EndNode,
        Vec3Dto Color, float Width, float Intensity, float LightRange, float RefreshSeconds, bool Sparks, uint LayerMask, int Seed);
    private sealed record PointLightDto(Vec3Dto Position, Vec3Dto Color, float Range, string? Cookie = null,
        bool CastShadows = false, PointShadowResolution ShadowResolution = PointShadowResolution.Medium, float ShadowBias = 1f);
    private sealed record SpotLightDto(
        Vec3Dto Position, Vec3Dto Direction, Vec3Dto Color, float Range, float InnerAngle, float OuterAngle, string? Cookie = null);
    private sealed record RectLightDto(
        Vec3Dto Position, Vec3Dto Right, Vec3Dto Up, Vec3Dto Color, float Intensity, float Range, bool TwoSided, string? Image = null);

    // Missing members keep the SceneRendering defaults.
    private sealed class RenderingDto
    {
        private static readonly SceneRendering Defaults = new();
        public float Exposure { get; set; } = Defaults.Exposure;
        public float BloomStrength { get; set; } = Defaults.BloomStrength;
        public float GodRayStrength { get; set; } = Defaults.GodRayStrength;
        public float LensFlareStrength { get; set; } = Defaults.LensFlareStrength;
        public PostProcessSettings? PostProcessing { get; set; }
        public int PointShadowBudget { get; set; } = Defaults.PointShadowBudget;
        public float PointShadowDistance { get; set; } = Defaults.PointShadowDistance;
        public RayTracingSettings? RayTracing { get; set; }
        public FogDto? Fog { get; set; }
        public ScreenSpaceSettings? ScreenSpace { get; set; }
        public OutlineSettings? Outlines { get; set; }
        public float SubsurfaceRadius { get; set; } = Defaults.SubsurfaceRadius;
        public float SubsurfaceStrength { get; set; } = Defaults.SubsurfaceStrength;
        public float WorldTextFogDensity { get; set; }
        public TimeOfDayDto? TimeOfDay { get; set; }
        public string? Skybox { get; set; }
    }

    private sealed class FogDto
    {
        private static readonly VolumetricFogSettings Defaults = new();
        public bool Enabled { get; set; }
        public float Density { get; set; } = Defaults.Density;
        public float HeightFalloff { get; set; } = Defaults.HeightFalloff;
        public float BaseHeight { get; set; }
        public Vec3Dto Albedo { get; set; } = Vec(Defaults.Albedo);
        public float Anisotropy { get; set; } = Defaults.Anisotropy;
        public Vec3Dto Wind { get; set; } = Vec(Defaults.Wind);
        public float NoiseStrength { get; set; } = Defaults.NoiseStrength;
        public List<FogVolumeDto>? Volumes { get; set; }
    }

    private sealed record FogVolumeDto(Vec3Dto Center, Vec3Dto HalfExtents, float Density, bool Sphere);
    private sealed record TimeOfDayDto(double Hour, DateOnly Date, double Latitude, double Speed);

    private sealed class NodeDto
    {
        public string Name { get; set; } = "Node";
        public Guid? Id { get; set; }
        public List<string>? Behaviours { get; set; }
        public NodeComponents? Components { get; set; }
        public PrefabLink? Prefab { get; set; }
        public bool Visible { get; set; } = true;
        public uint? LayerMask { get; set; }
        public string? Tag { get; set; }
        public byte? RayMask { get; set; }
        public Vec3Dto Position { get; set; }
        public QuatDto Rotation { get; set; } = new(0, 0, 0, 1);
        public Vec3Dto Scale { get; set; } = new(1, 1, 1);
        public string? MeshKey { get; set; }
        public string? MaterialKey { get; set; }
        public List<NodeDto>? Children { get; set; }
    }

#if VULTURED_BROWSER
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, IncludeFields = true, PropertyNameCaseInsensitive = true,
        GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(SceneDto))]
    private sealed partial class SceneJson : JsonSerializerContext;
#endif

    private sealed class SceneDto
    {
        public int Version { get; set; }
        public NodeDto? Root { get; set; }
        public CameraDto? Camera { get; set; }
        public LightingDto? Lighting { get; set; }
        public SceneBakeSettings? Baking { get; set; }
        public RenderingDto? Rendering { get; set; }
        public bool? LightUiTheme { get; set; }
        public OceanSettings? Ocean { get; set; }
        public int? MirrorBudget { get; set; }
        public int? DecalBudget { get; set; }
        public bool? DecalsEnabled { get; set; }
        public LandscapeSettings? Landscape { get; set; }
        public WeatherDto? Weather { get; set; }
        public List<ElectricArcDto>? ElectricArcs { get; set; }
        public List<PointLightDto>? PointLights { get; set; }
        public List<SpotLightDto>? SpotLights { get; set; }
        public List<RectLightDto>? RectLights { get; set; }
    }
}
