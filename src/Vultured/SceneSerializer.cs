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
    public const int CurrentVersion = 4;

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
            Lighting = ToDto(scene.Lighting),
            Rendering = ToDto(scene.Rendering),
            Baking = scene.Baking == new SceneBakeSettings() ? null : scene.Baking,
            LightUiTheme = scene.LightUiTheme ? true : null,
            MirrorBudget = scene.MirrorBudget == 3 ? null : scene.MirrorBudget,
            DecalBudget = scene.DecalBudget == DecalSettings.DefaultBudget ? null : scene.DecalBudget,
            DebrisBudget = scene.DebrisBudget == Scene.DefaultDebrisBudget ? null : scene.DebrisBudget,
            DecalsEnabled = scene.DecalsEnabled ? null : false,
            Landscape = root is null && scene.Landscape is { } landscape ? landscape.WithoutSculpts() : scene.Landscape,
            Gravity2D = scene.Gravity2D == Scene.DefaultGravity2D ? null : scene.Gravity2D,
            SurfaceEffects = scene.SurfaceEffects.IsDefault ? null : scene.SurfaceEffects,
            Wind = scene.Wind.Settings == new WindSettings() ? null : scene.Wind.Settings,
            GroundMarks = scene.GroundMarks.Settings == new GroundMarkSettings() ? null : scene.GroundMarks.Settings,
            Timeline = scene.Timeline,
            StreamingZones = scene.StreamingZones.Length == 0 ? null : scene.StreamingZones,
            Cameras = scene.Cameras.Settings == new CameraDirectorSettings() ? null : scene.Cameras.Settings,
            Weather = scene.Weather is { } weather ? new(weather.Preset, weather.TransitionSeconds, weather.Seed, weather.SavedProfile, weather.Schedule) : null,
            Fluids = scene.Fluids == new FluidSceneSettings() ? null : scene.Fluids,
        };

    /// <summary>Everything but the nodes and the <see cref="TerrainSculpt"/> of the landscape and its layers, which can be far larger than the rest.</summary>
    internal static JsonElement SaveSettings(Scene scene) => JsonSerializer.SerializeToElement(Describe(scene, null), CompactOptions);

    internal static string SaveNodeFields(Node node) => JsonSerializer.Serialize(ToDto(node, includeChildren: false), CompactOptions);

    private static readonly JsonSerializerOptions CompactOptions = new(Options) { WriteIndented = false };

#endif
    /// <summary>
    /// Rebuilds a scene. A resolver that returns null leaves the node's mesh or material unset,
    /// but the key is kept so the scene can be saved again. Light cookies and area-light images come from the
    /// texture resolvers by the key in the light's settings; without one (or when it returns null) the light has none.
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
        {
            version = probe.RootElement.ValueKind == JsonValueKind.Object
                && probe.RootElement.TryGetProperty("version", out var v) && v.TryGetInt32(out var n) ? n : null;
            if (version == CurrentVersion && probe.RootElement.TryGetProperty("root", out var root)) RejectRemovedComponents(root);
        }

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
        if (document.Lighting is { } lighting) scene.Lighting = FromDto(lighting);
        if (document.Baking is { } baking) scene.Baking = baking;
        if (document.Rendering is { } rendering) scene.Rendering = FromDto(rendering);
        scene.LightUiTheme = document.LightUiTheme == true;
        scene.MirrorBudget = document.MirrorBudget ?? 3;
        scene.DecalBudget = document.DecalBudget ?? DecalSettings.DefaultBudget;
        scene.DebrisBudget = document.DebrisBudget ?? Scene.DefaultDebrisBudget;
        scene.DecalsEnabled = document.DecalsEnabled ?? true;
        scene.Landscape = document.Landscape;
        scene.Gravity2D = document.Gravity2D ?? Scene.DefaultGravity2D;
        if (document.SurfaceEffects is { } surfaces) scene.SurfaceEffects = surfaces;
        if (document.Wind is { } wind) scene.Wind.Settings = wind;
        if (document.GroundMarks is { } marks) scene.GroundMarks.Settings = marks;
        scene.Timeline = document.Timeline;
        scene.StreamingZones = document.StreamingZones ?? [];
        if (document.Cameras is { } cameras) scene.Cameras.Settings = cameras;
        if (document.Weather is { } weather)
            scene.Weather = (weather.Profile is { Length: > 0 } profile ? new(profile, weather.Seed) : new WeatherSystem(weather.Preset, weather.Seed)).Loaded(weather.TransitionSeconds, weather.Schedule);
        scene.Fluids = document.Fluids ?? new();
        if (document.ElectricArcs is { Count: > 0 } arcs) MigrateElectricArcs(scene, arcs);
#if !VULTURED_BROWSER
        if (resolveTexture is not null || resolveCube is not null)
            foreach (var node in Scene.AuthoredNodes(scene.Root))
                node.Runtime.Light?.Refresh(resolveTexture is null ? null : (key, _) => resolveTexture(key), resolveCube);
#endif
        return scene;
    }

    /// <summary>The linked glTF component (<c>model</c>) is gone: a glTF is nodes with Mesh Renderers plus an Animator.</summary>
    private static void RejectRemovedComponents(JsonElement node)
    {
        if (node.ValueKind != JsonValueKind.Object) return;
        foreach (var property in node.EnumerateObject())
            if (property.NameEquals("components") && property.Value.ValueKind == JsonValueKind.Object
                && property.Value.EnumerateObject().Any(component => component.Name.Equals("model", StringComparison.OrdinalIgnoreCase)))
                throw new JsonException($"Node '{(node.TryGetProperty("name", out var name) ? name.GetString() : "")}' uses the removed "
                    + "'model' component. Instantiate the glTF instead: its nodes get Mesh Renderers, and an Animator plays its skins and clips.");
            else if (property.NameEquals("children") && property.Value.ValueKind == JsonValueKind.Array)
                foreach (var child in property.Value.EnumerateArray()) RejectRemovedComponents(child);
    }

    private static void Apply(NodeDto dto, Node node
#if !VULTURED_BROWSER
        , Func<string, Mesh?> resolveMesh, Func<string, Material?> resolveMaterial
#endif
    )
    {
        node.Name = dto.Name;
        if (dto.Id is { } id && id != Guid.Empty) node.Id = id;
        node.Behaviours.AddRange(dto.Behaviours ?? []);
        node.BehaviourFields = dto.BehaviourFields;
        node.Components = dto.Components;
        node.Prefab = dto.Prefab;
        node.PrefabSource = dto.PrefabSource;
        node.Visible = dto.Visible;
        node.LayerMask = dto.LayerMask ?? 1;
        node.Tag = dto.Tag;
        node.ScatterGroup = dto.ScatterGroup;
        node.Transform.Position = Vec(dto.Position);
        node.Transform.Rotation = new Quaternion(dto.Rotation.X, dto.Rotation.Y, dto.Rotation.Z, dto.Rotation.W);
        node.Transform.Scale = Vec(dto.Scale);
#if !VULTURED_BROWSER
        if (dto.Components?.MeshRenderer is { } renderer)
        {
            node.MeshRenderer!.Mesh = renderer.Mesh is { } mesh ? resolveMesh(mesh) : null;
            node.MeshRenderer.Material = renderer.Material is { } material ? resolveMaterial(material) : null;
        }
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
        BehaviourFields = node.BehaviourFields,
        Components = node.Components,
        Prefab = node.Prefab,
        PrefabSource = node.Prefab is null ? node.PrefabSource : null,
        Visible = node.ShownByAuthor,
        LayerMask = node.LayerMask == 1 ? null : node.LayerMask,
        Tag = node.Tag,
        ScatterGroup = node.ScatterGroup,
        Position = Vec(node.Transform.Position),
        Rotation = new QuatDto(node.Transform.Rotation.X, node.Transform.Rotation.Y, node.Transform.Rotation.Z, node.Transform.Rotation.W),
        Scale = Vec(node.Transform.Scale),
        Children = includeChildren ? node.Children.Where(child => !child.Transient).Select(ToDto).ToList() : null,
    };

    internal static JsonObject SaveSubtree(Node node) => JsonSerializer.SerializeToNode(ToDto(node), Options)!.AsObject();

    internal static Node LoadSubtree(JsonObject data)
    {
        using (var probe = JsonDocument.Parse(data.ToJsonString())) RejectRemovedComponents(probe.RootElement);
        var node = new Node();
        Apply(data.Deserialize<NodeDto>(Options) ?? throw new JsonException("Invalid node."), node, _ => null, _ => null);
        return node;
    }

    internal static PrefabLink ReadPrefabLink(JsonNode data) =>
        data.Deserialize<PrefabLink>(Options) ?? throw new JsonException("Invalid prefab link.");

    internal static JsonNode SavePrefabLink(PrefabLink link) => JsonSerializer.SerializeToNode(link, Options)!;

#endif
    // Lighting fields beyond the constructor (ShadowDistance, clouds) are mapped here and in FromDto below;
    // if Lighting renames one, adapt the matching line in each.
    private static LightingDto ToDto(Lighting l) => new(
        Vec(l.SkyZenith), Vec(l.SkyHorizon), Vec(l.GroundColor), l.ShadowDistance,
        l.CloudCoverage, l.CloudDensity, l.CloudAltitude, l.CloudThickness, l.WindVelocity.X, l.WindVelocity.Y, l.CumulusClouds ? true : null,
        l.CloudShadowStrength > 0 ? l.CloudShadowStrength : null, l.CloudShadowSoftness != Lighting.Default.CloudShadowSoftness ? l.CloudShadowSoftness : null);

    // Fields added after version 1 are nullable in the DTO, so older files fall back to the Lighting defaults.
    private static Lighting FromDto(LightingDto l)
    {
        var d = Lighting.Default;
        return new Lighting(Vec(l.SkyZenith), Vec(l.SkyHorizon), Vec(l.GroundColor))
        {
            ShadowDistance = l.ShadowDistance ?? d.ShadowDistance,
            CloudCoverage = l.CloudCoverage ?? d.CloudCoverage,
            CloudDensity = l.CloudDensity ?? d.CloudDensity,
            CloudAltitude = l.CloudAltitude ?? d.CloudAltitude,
            CloudThickness = l.CloudThickness ?? d.CloudThickness,
            CumulusClouds = l.CumulusClouds ?? d.CumulusClouds,
            CloudShadowStrength = l.CloudShadowStrength ?? d.CloudShadowStrength,
            CloudShadowSoftness = l.CloudShadowSoftness ?? d.CloudShadowSoftness,
            WindVelocity = new Vector2(l.WindX ?? d.WindVelocity.X, l.WindZ ?? d.WindVelocity.Y),
        };
    }

    // Runtime objects (the skybox image and custom passes) are not saved; SkyboxKey names the skybox asset instead.
#if !VULTURED_BROWSER
    private static RenderingDto ToDto(SceneRendering r) => new()
    {
        Exposure = r.Exposure, BloomStrength = r.BloomStrength, GodRayStrength = r.GodRayStrength, LensFlareStrength = r.LensFlareStrength,
        PointShadowBudget = r.PointShadowBudget, PointShadowDistance = r.PointShadowDistance,
        SpotShadowBudget = r.SpotShadowBudget, SpotShadowDistance = r.SpotShadowDistance, SoftShadowQuality = r.SoftShadowQuality,
        ReflectionProbeFaceBudget = r.ReflectionProbeFaceBudget, RayTracing = r.RayTracing,
        PostProcessing = r.PostProcessing, ScreenSpace = r.ScreenSpace, Outlines = r.Outlines, Transparency = r.Transparency, SpriteSort = r.SpriteSort, SpriteLighting = r.SpriteLighting,
        Fog = new FogDto
        {
            Enabled = r.Fog.Enabled, Density = r.Fog.Density, HeightFalloff = r.Fog.HeightFalloff, BaseHeight = r.Fog.BaseHeight,
            Albedo = Vec(r.Fog.Albedo), Anisotropy = r.Fog.Anisotropy, Wind = Vec(r.Fog.Wind), NoiseStrength = r.Fog.NoiseStrength,
            FollowWind = r.Fog.FollowWind, LightChannels = r.Fog.LightChannels == LightChannels.Default ? null : r.Fog.LightChannels, BeamQuality = r.Fog.BeamQuality,
            Volumes = r.Fog.Volumes.IsEmpty ? null : [.. r.Fog.Volumes.ToArray().Select(v => v.Blend == FogVolumeBlend.Clear
                ? new FogVolumeDto(Vec(v.Center), Vec(v.HalfExtents), 0, v.IsSphere, v.Amount)
                : new FogVolumeDto(Vec(v.Center), Vec(v.HalfExtents), v.Amount, v.IsSphere))],
        },
        LodBias = r.LodBias, ShadowLodOffset = r.ShadowLodOffset,
        TextureWaitSeconds = r.TextureWaitSeconds == new SceneRendering().TextureWaitSeconds ? null : r.TextureWaitSeconds,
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
            SpotShadowBudget = r.SpotShadowBudget, SpotShadowDistance = r.SpotShadowDistance, SoftShadowQuality = r.SoftShadowQuality,
            ReflectionProbeFaceBudget = r.ReflectionProbeFaceBudget, RayTracing = r.RayTracing ?? new(),
            PostProcessing = r.PostProcessing ?? new(), ScreenSpace = r.ScreenSpace ?? new(), Outlines = r.Outlines ?? new(), Transparency = r.Transparency, SpriteSort = r.SpriteSort, SpriteLighting = r.SpriteLighting,
            LodBias = r.LodBias, ShadowLodOffset = r.ShadowLodOffset, TextureWaitSeconds = r.TextureWaitSeconds ?? new SceneRendering().TextureWaitSeconds,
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
            target.FollowWind = fog.FollowWind;
            target.LightChannels = fog.LightChannels ?? LightChannels.Default;
            target.BeamQuality = fog.BeamQuality;
            target.SetVolumes([.. (fog.Volumes ?? []).Select(v => (v.Sphere, v.Clearing) switch
            {
                (true, { } clearing) => FogVolume.ClearSphere(Vec(v.Center), v.HalfExtents.X, clearing),
                (false, { } clearing) => FogVolume.ClearBox(Vec(v.Center), Vec(v.HalfExtents), clearing),
                (true, null) => FogVolume.Sphere(Vec(v.Center), v.HalfExtents.X, v.Density),
                (false, null) => FogVolume.Box(Vec(v.Center), Vec(v.HalfExtents), v.Density),
            })]);
        }
        return rendering;
    }

    private static Vec3Dto Vec(Vector3 v) => new(v.X, v.Y, v.Z);
    private static Vector3 Vec(Vec3Dto v) => new(v.X, v.Y, v.Z);

    private readonly record struct Vec3Dto(float X, float Y, float Z);
    private readonly record struct QuatDto(float X, float Y, float Z, float W);
    private sealed record LightingDto(
        Vec3Dto SkyZenith, Vec3Dto SkyHorizon, Vec3Dto GroundColor, float? ShadowDistance,
        float? CloudCoverage, float? CloudDensity, float? CloudAltitude, float? CloudThickness, float? WindX, float? WindZ, bool? CumulusClouds,
        float? CloudShadowStrength = null, float? CloudShadowSoftness = null);
    private sealed record WeatherDto(WeatherPreset Preset, float TransitionSeconds, int Seed, string? Profile = null, WeatherSchedule? Schedule = null);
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
        public int SpotShadowBudget { get; set; } = Defaults.SpotShadowBudget;
        public int ReflectionProbeFaceBudget { get; set; } = Defaults.ReflectionProbeFaceBudget;
        public float SpotShadowDistance { get; set; } = Defaults.SpotShadowDistance;
        public SoftShadowQuality SoftShadowQuality { get; set; } = Defaults.SoftShadowQuality;
        public RayTracingSettings? RayTracing { get; set; }
        public FogDto? Fog { get; set; }
        public ScreenSpaceSettings? ScreenSpace { get; set; }
        public OutlineSettings? Outlines { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public TransparencyMode Transparency { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public SpriteSortMode SpriteSort { get; set; }
        public SpriteLighting SpriteLighting { get; set; }
        public float LodBias { get; set; } = Defaults.LodBias;
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int ShadowLodOffset { get; set; }
        /// <summary>Null for the default.</summary>
        public float? TextureWaitSeconds { get; set; }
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
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool FollowWind { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public uint? LightChannels { get; set; }
        public FogBeamQuality BeamQuality { get; set; } = Defaults.BeamQuality;
        public List<FogVolumeDto>? Volumes { get; set; }
    }

    // Clearing is set only on clear volumes: the fraction of fog they remove. Density is then unused.
    private sealed record FogVolumeDto(Vec3Dto Center, Vec3Dto HalfExtents, float Density, bool Sphere, float? Clearing = null);
    private sealed record TimeOfDayDto(double Hour, DateOnly Date, double Latitude, double Speed);

    private sealed class NodeDto
    {
        public string Name { get; set; } = "Node";
        public Guid? Id { get; set; }
        public List<string>? Behaviours { get; set; }
        public Dictionary<string, JsonObject>? BehaviourFields { get; set; }
        public NodeComponents? Components { get; set; }
        public PrefabLink? Prefab { get; set; }
        /// <summary>What <see cref="Prefab"/> comes down to in a game package, where nothing merges with the asset any more.</summary>
        public string? PrefabSource { get; set; }
        public bool Visible { get; set; } = true;
        public uint? LayerMask { get; set; }
        public string? Tag { get; set; }
        public string? ScatterGroup { get; set; }
        public Vec3Dto Position { get; set; }
        public QuatDto Rotation { get; set; } = new(0, 0, 0, 1);
        public Vec3Dto Scale { get; set; } = new(1, 1, 1);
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
        public LightingDto? Lighting { get; set; }
        public SceneBakeSettings? Baking { get; set; }
        public RenderingDto? Rendering { get; set; }
        public bool? LightUiTheme { get; set; }
        public int? MirrorBudget { get; set; }
        public int? DecalBudget { get; set; }
        public int? DebrisBudget { get; set; }
        public bool? DecalsEnabled { get; set; }
        public LandscapeSettings? Landscape { get; set; }
        public Vector2? Gravity2D { get; set; }
        public SurfaceEffectSettings? SurfaceEffects { get; set; }
        /// <summary>Gusts of the global wind; its velocity is in the lighting, where scenes always had it.</summary>
        public WindSettings? Wind { get; set; }
        public GroundMarkSettings? GroundMarks { get; set; }
        public SceneSequence? Timeline { get; set; }
        public StreamingZone[]? StreamingZones { get; set; }
        public CameraDirectorSettings? Cameras { get; set; }
        public WeatherDto? Weather { get; set; }
        public FluidSceneSettings? Fluids { get; set; }
        public List<ElectricArcDto>? ElectricArcs { get; set; }
    }
}
