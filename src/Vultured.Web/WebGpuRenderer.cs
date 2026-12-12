using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using Vultured.Player;
using StbImageSharp;

namespace Vultured.Web;

internal sealed partial class WebGpuRenderer(PackedAssets assets) : IDisposable
{
    internal const int ShadowSize = 1024;
    private const int MaxLights = 16;
    /// <summary>
    /// The side of the light image layers in webgpu.js, the layers for spot cookies and area-light images, and the point
    /// cookie cubes after them, six layers each.
    /// </summary>
    internal const int LightImageSize = 256, LightImageLayers = 8, LightCubeSlots = 4;
    private readonly Dictionary<string, Part> _meshes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SurfaceSettings> _materials = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Material> _materialAssets = new(StringComparer.Ordinal);
    private static int _canvasAtlas;
    private readonly Dictionary<(string, BuildAssetKind), int> _textures = [];
    private readonly Dictionary<string, ImportedModel> _models = new(StringComparer.Ordinal);
    private readonly Dictionary<Node, (string Asset, WebModelPose Pose)> _poses = [];
    private readonly HashSet<Node> _usedPoses = [];
    private readonly Dictionary<Node, (WebModelPose Pose, int Skin)> _skinned = [];
    private readonly LightGather _areaLights = new();
    private readonly Part[] _areaQuads = [new(RectLightQuad.Mesh(twoSided: false), new()), new(RectLightQuad.Mesh(twoSided: true), new())];

    private sealed class Part(MeshData data, SurfaceSettings material, ImportedModel? model = null, ImportedMaterial? maps = null)
    {
        public MeshData Data { get; } = data;
        public SurfaceSettings Material { get; } = material;
        public ImportedModel? Model { get; } = model;
        public ImportedMaterial? Maps { get; } = maps;
        public int Mesh { get; set; }
        public Aabb Bounds { get; } = Aabb.FromVertices(CollectionsMarshal.AsSpan(data.Vertices));
        public Vector3 Center => Bounds.Center;
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct Frame(Matrix4x4 ViewProjection, Matrix4x4 InverseViewProjection, Matrix4x4 SunProjection,
        Vector4 Eye, Vector4 SunDirection, Vector4 SunColor, Vector4 Horizon, Vector4 Zenith, Vector4 Ground,
        Vector4 View, Vector4 FogGrid, Matrix4x4 WeatherProjection, Vector4 Weather, Vector4 WeatherVolume,
        Vector4 WeatherDrift, Vector4 Lightning, Vector4 CloudShape, Vector4 CloudWind, Vector4 ScreenSpace);

    [StructLayout(LayoutKind.Sequential)]
    private record struct DrawData(Matrix4x4 World, Matrix4x4 Normals, Vector4 BaseColor, Vector4 Surface, Vector4 Emissive, Vector4 Layers);

    private static readonly LightGather Gathered = new();
    private static readonly List<WebLight> Selected = [];
    private static readonly FogHistory Fog = new();
    private static readonly CloudHistory Clouds = new();
    private static readonly ScreenSpaceHistory Screen = new();
    private static readonly WorldTextBatcher TextBatcher = new();
    private static readonly Dictionary<WorldTextFont, int> TextAtlases = [];
    private static readonly List<WorldText> WorldTexts = [];
    private static LayerCache<Texture> _lightImages = new(LightImageLayers);
    private static LayerCache<CubeTexture> _lightCubes = new(LightCubeSlots);
    private static long _frameNumber;
    private static bool _ltcUploaded;
    /// <summary>The lighting the environment maps were last baked for, and the time that bake started.</summary>
    private static FrameLighting? _environmentFor;
    private static double _environmentAt;

    /// <summary>
    /// Sends the frame's view, sun, weather, the local lights nearest the view, the volumetric fog and the post chain's
    /// values to WebGPU. The sun, the weather, the fog and the post settings come from the active scene, the lights from
    /// every loaded scene.
    /// </summary>
    internal static void BeginFrame(PackedAssets assets, Scene active, IEnumerable<Scene> scenes, int width, int height, double time)
    {
        var camera = active.MainCamera;
        var aspect = (float)width / height;
        var projection = WebSceneRendering.ViewProjection(camera, aspect);
        Matrix4x4.Invert(projection, out var inverse);
        Gathered.Clear();
        Gathered.Add(active, sun: true);
        foreach (var scene in scenes)
            if (scene != active) Gathered.Add(scene, sun: false);
        var weather = active.Weather;
        if (WeatherRendering.FlashLight(weather) is { } flash) Gathered.Points.Insert(0, flash);
        var sunLight = Gathered.Sun ?? DirectionalLight.None;
        var lighting = FrameLighting.From(active.Lighting, sunLight);
        if (weather is not null) lighting = WeatherRendering.Apply(in lighting, weather.Current);
        var sun = WebSceneRendering.SunProjection(camera, aspect, active.Lighting, sunLight.Direction, ShadowSize);
        if (!_ltcUploaded)
        {
            UploadLtc(MemoryMarshal.AsBytes([.. LtcTable.Texels(0), .. LtcTable.Texels(1)]).ToArray());
            _ltcUploaded = true;
        }

        _frameNumber++;
        _lightImages.BeginFrame();
        _lightCubes.BeginFrame();
        WebSceneRendering.SelectLights(Gathered, projection, camera.Position, MaxLights, Selected);
        var lights = new GpuLight[MaxLights];
        for (var i = 0; i < Selected.Count; i++)
        {
            var (type, index) = Selected[i];
            lights[i] = type switch
            {
                LightType.Point => LightPacking.Point(Gathered.Points[index], CubeLayer(Gathered.Points[index].Cookie)),
                LightType.Spot => LightPacking.Spot(Gathered.Spots[index], ImageLayer(assets, Gathered.Spots[index].Cookie)),
                _ => LightPacking.Rect(Gathered.Rects[index], ImageLayer(assets, Gathered.Rects[index].Image)),
            };
        }

        var seconds = (float)(time % 100000);
        var fogGrid = Fog.Prepare(active.Rendering.Fog, projection, camera.Near, camera.Far, seconds, weather?.Current, out var fog);
        var enabled = sun != default && lighting.SunColor.LengthSquared() > 0;
        var state = weather?.Current ?? default;
        var reaches = WeatherRendering.Reaches(state);
        var top = 0f;
        var weatherProjection = reaches ? WeatherRendering.Projection(camera.Position, vulkan: false, out top) : default;
        WeatherView = reaches ? new Frustum(weatherProjection) : null;
        ViewFrustum = new Frustum(projection);
        var drift = weather is null ? default : WeatherRendering.Drift(weather, lighting.CloudThickness);
        var cloudShape = new Vector4(lighting.CloudCoverage, lighting.CloudDensity, lighting.CloudAltitude, lighting.CloudThickness);
        var cloudWind = new Vector4(lighting.WindVelocity, seconds, 0);
        // Screen-space AO and reflections over the screen prepass, with their history (Renderer.PrepareScreenSpace).
        var screenSpace = active.Rendering.ScreenSpace;
        var parameters = screenSpace.Parameters;
        var ambientOcclusion = screenSpace.AmbientOcclusion && parameters.W > 0;
        var reflections = screenSpace.Reflections;
        byte[] screen = [];
        if (ambientOcclusion || reflections)
            screen = Bytes(Screen.Next(camera.ProjectionMatrix(aspect), camera.ViewMatrix, camera.Near, ambientOcclusion,
                reflections, parameters));
        else Screen.Reset();
        var frame = new Frame(projection, inverse, sun, new(camera.Position, Selected.Count), new(sunLight.Direction, enabled ? 1 : 0),
            new(lighting.SunColor, 0), new(lighting.SkyHorizon, 0), new(lighting.SkyZenith, 0), new(lighting.GroundColor, 0),
            new(width, height, camera.Near, 0), fogGrid, weatherProjection, WeatherRendering.Intensities(state),
            reaches ? new(top, WeatherRendering.DepthRange, 0, 0) : default, drift, WeatherRendering.Lightning(weather),
            cloudShape, cloudWind, new(ambientOcclusion ? parameters.W : 0, reflections ? 1 : 0, ScreenSpaceMath.ReflectionFadeEnd, 0));
        // The half-resolution cloud march and its history, as Renderer.Clouds.cs prepares them.
        byte[] clouds = [];
        var cloudWrite = 0;
        if (CloudHistory.Visible(cloudShape))
        {
            (var constants, cloudWrite) = Clouds.Prepare(projection, camera, cloudShape, cloudWind, drift);
            clouds = Bytes(constants);
        }
        else Clouds.Reset();
        var rendering = active.Rendering;
        var post = PostUniforms.Create(rendering.PostProcessing, rendering.Exposure, rendering.BloomStrength, (ulong)_frameNumber);
        var sunScreen = SunScreen.Project(projection, -sunLight.Direction, 1, aspect, rendering.GodRayStrength,
            rendering.LensFlareStrength, yUp: true);
        // The environment cube, its prefiltered copy and the irradiance follow the weathered lighting, as IblMaps does.
        var bakeEnvironment = _environmentFor is not { } built
            || IblSchedule.Due(!built.Equals(lighting), time - _environmentAt, lighting.CloudCoverage);
        if (bakeEnvironment)
        {
            _environmentFor = lighting;
            _environmentAt = time;
        }
        Begin(Bytes(frame), MemoryMarshal.AsBytes(lights.AsSpan()).ToArray(), enabled, fogGrid == default ? [] : Bytes(fog), Bytes(post),
            WeatherRendering.PrecipitationCounts(state), clouds, cloudWrite, Bytes(sunScreen), bakeEnvironment, screen);
    }

    /// <summary>The precipitation occlusion map's view this frame, or null while the weather leaves surfaces dry.</summary>
    private static Frustum? WeatherView { get; set; }

    /// <summary>The camera's view this frame, which culls the wet-shore masks.</summary>
    private static Frustum ViewFrustum { get; set; }

    /// <summary>
    /// The light image layer holding a cookie or area-light image, which the texture fills at <see cref="LightImageSize"/>
    /// squared when it gets the layer, as on desktop: later changes to a <see cref="DynamicTexture"/> do not reach it. With
    /// every layer taken, the image unused for longest gives up its layer. -1 without an image or a free layer.
    /// </summary>
    private static int ImageLayer(PackedAssets assets, Texture? texture)
    {
        if (texture is null or { IsDisposed: true }) return -1;
        var layer = _lightImages.Acquire(texture, out var assigned);
        if (assigned) LightImage(layer, LightImagePixels(assets, texture));
        return layer;
    }

    /// <summary>The first of the six layers (+X, -X, +Y, -Y, +Z, -Z) holding a point light's cube cookie; -1 without one.</summary>
    private static int CubeLayer(CubeTexture? cube)
    {
        if (cube is null) return -1;
        var slot = _lightCubes.Acquire(cube, out var assigned);
        if (slot < 0) return -1;
        var first = LightImageLayers + slot * CubeTexture.FaceCount;
        if (assigned)
            for (var face = 0; face < CubeTexture.FaceCount; face++)
                LightImage(first + face, WebSceneRendering.ResizeRgba(cube.Face(face), cube.Size, cube.Size, LightImageSize));
        return first;
    }

    /// <summary>A texture's pixels resampled to one sRGB light image layer: a package image, a script's pixels or a dynamic texture.</summary>
    private static byte[] LightImagePixels(PackedAssets assets, Texture texture)
    {
        byte[] pixels;
        if (texture is DynamicTexture dynamic)
            pixels = WebSceneRendering.ResizeRgba(dynamic.Rgba, texture.Width, texture.Height, LightImageSize);
        else if (texture.Pixels is { } rgba)
            pixels = WebSceneRendering.ResizeRgba(rgba, texture.Width, texture.Height, LightImageSize);
        else
        {
            using var stream = assets.OpenTexture(texture.AssetKey!, texture.Kind)
                ?? throw new FileNotFoundException($"Missing light image '{texture.AssetKey}'.");
            long position = stream.CanSeek ? stream.Position : 0;
            if (CookedTexture.ReadData(stream, out var prefix) is { } data)
            {
                // The smallest mip level that still covers a layer, so the resampling never skips texels.
                var level = 0;
                while (level + 1 < data.Levels.Length && CookedTexture.Dimension(data.Width, level + 1) >= LightImageSize
                    && CookedTexture.Dimension(data.Height, level + 1) >= LightImageSize) level++;
                pixels = WebSceneRendering.ResizeRgba(data.DecodeLevel(level), CookedTexture.Dimension(data.Width, level),
                    CookedTexture.Dimension(data.Height, level), LightImageSize);
            }
            else
            {
                var image = CookedTexture.ReadRaster(stream, position, prefix);
                pixels = WebSceneRendering.ResizeRgba(image.Data, image.Width, image.Height, LightImageSize);
            }
        }
        // The layers are sRGB, as on desktop, where the blit encodes a linear texture's values.
        if (!texture.Srgb) WebSceneRendering.EncodeSrgb(pixels);
        return pixels;
    }

    internal MeshData? FindMesh(string key) => ResolvePart(key).Data;

    internal WebModelPose? GetAnimator(Node node)
    {
        if (node.Components?.Animator is not { Asset: { } key } settings) return null;
        if (_poses.TryGetValue(node, out var entry) && entry.Asset == key) return entry.Pose;
        var pose = new WebModelPose(Model(key), node);
        pose.Update(settings, 0);
        _poses[node] = (key, pose);
        return pose;
    }

    internal void UpdateAnimations(Scene scene, float delta)
    {
        _usedPoses.Clear();
        _skinned.Clear();
        foreach (var node in WebPhysics.Nodes(scene.Root))
        {
            if (GetAnimator(node) is not { } pose) continue;
            _usedPoses.Add(node);
            pose.Update(node.Components!.Animator!, delta);
            foreach (var (renderer, skin) in pose.Skinned) _skinned[renderer] = (pose, skin);
        }
        foreach (var node in _poses.Keys.Where(node => !_usedPoses.Contains(node)).ToArray()) _poses.Remove(node);
    }

    /// <summary>The shared runtime material of a project .material.json path, which scripts edit through <c>App.Materials</c>.</summary>
    internal Material? MaterialAsset(string path)
    {
        if (_materialAssets.TryGetValue(path, out var material)) return material;
        return assets.Contains(path) ? _materialAssets[path] = new Material(assets.ReadMaterial(path), assets.OpenTexture) : null;
    }

    internal void DrawScene(Scene scene, Camera camera, WebMedia media, MaterialAssets materials)
    {
        foreach (var node in WebSceneRendering.VisibleNodes(scene.Root))
        {
            var world = node.WorldMatrix;
            var video = media.VideoId(node);
            if (node.Components?.MeshRenderer is { Mesh: { } key, Material: var materialKey })
            {
                var part = ResolvePart(key);
                var imported = materialKey?.StartsWith("glb:", StringComparison.Ordinal) == true
                    ? ResolvePart(materialKey) : part;
                var shared = node.Components.Surface is null && materialKey is not null
                    && !materialKey.StartsWith("glb:", StringComparison.Ordinal) ? materials.Resolve(materialKey) : null;
                var surface = node.Components.Surface ?? (materialKey is null ||
                    materialKey.StartsWith("glb:", StringComparison.Ordinal)
                    ? imported.Material : shared?.Surface ?? ResolveMaterial(materialKey));
                var runtime = new RuntimeMaps(shared?.AlbedoTexture, shared?.NormalTexture,
                    node.Components.DynamicLayers is not null ? node.Runtime.DynamicLayers : null);
                // A skinned primitive's joints place it in its Animator's space, as on desktop.
                if (_skinned.TryGetValue(node, out var skin) && part.Data.SkinWeights.Count == part.Data.Vertices.Count)
                    DrawPart(part, imported, surface, skin.Pose.Root.WorldMatrix, skin.Pose.Palette(skin.Skin), camera, video, runtime);
                else DrawPart(part, imported, surface, world, [], camera, video, runtime);
            }
        }
        // Each area light shows as its glowing rectangle, blended so it casts no sun shadow, as on desktop.
        _areaLights.Clear();
        _areaLights.Add(scene, sun: false);
        foreach (var light in _areaLights.Rects)
        {
            if (RectLightQuad.World(in light) is not { } world) continue;
            var quad = _areaQuads[light.TwoSided ? 1 : 0];
            var surface = new SurfaceSettings
            {
                BaseColor = new(0, 0, 0, 1), Metallic = 0, Roughness = 1, AlphaMode = AlphaMode.Blend,
                EmissiveColor = light.Color * light.Intensity,
            };
            DrawPart(quad, quad, surface, world, [], camera, "", new RuntimeMaps(null, null, null, light.Image));
        }
        ReleaseUnusedRuntime();
    }

    /// <summary>The script textures of the node's shared material, the node's Dynamic layers and an area light's image; any may be null.</summary>
    private readonly record struct RuntimeMaps(Texture? Albedo, Texture? Normal, DynamicLayerSurface? Layers, Texture? Emissive = null);

    private void DrawPart(Part part, Part imported, SurfaceSettings appearance, Matrix4x4 world, Matrix4x4[] palette,
        Camera camera, string video, RuntimeMaps runtime)
    {
        if (part.Mesh == 0) part.Mesh = Upload(part.Data);
        var mesh = part.Mesh;
        var layers = 0;
        var layerCount = 0;
        if (runtime.Layers is { } surface)
        {
            var gpu = PrepareLayers(surface);
            (layers, layerCount) = (gpu.Id, surface.Layers.Count);
            if (gpu.Mesh != 0) mesh = gpu.Mesh;
        }
        var maps = ReferenceEquals(appearance, imported.Material) ? imported.Maps : null;
        var normal = runtime.Normal is { IsDisposed: false } normalTexture ? TextureId(assets, normalTexture)
            : Texture(appearance.NormalMap, BuildAssetKind.Normal, maps?.NormalImage ?? -1);
        var mr = Texture(appearance.MetallicRoughnessMap, BuildAssetKind.Linear, maps?.MetallicRoughnessImage ?? -1);
        var occ = Texture(appearance.OcclusionMap, BuildAssetKind.Linear, maps?.OcclusionImage ?? -1);
        var emissive = runtime.Emissive is { IsDisposed: false } emissiveTexture ? TextureId(assets, emissiveTexture)
            : Texture(appearance.EmissiveMap, BuildAssetKind.Color, maps?.EmissiveImage ?? -1);
        var albedo = runtime.Albedo is { IsDisposed: false } albedoTexture ? TextureId(assets, albedoTexture)
            : Texture(appearance.Albedo, BuildAssetKind.Color, maps?.BaseColorImage ?? -1);
        var cutoff = appearance.AlphaMode == AlphaMode.Mask ? appearance.AlphaCutoff : -1;
        var mirrored = world.GetDeterminant() < 0;
        var data = new DrawData(world, NormalMatrix.Compute(world), appearance.BaseColor,
            new(appearance.Metallic, appearance.Roughness, cutoff, normal == 0 ? 0 : appearance.NormalStrength),
            new(appearance.EmissiveColor, appearance.OcclusionStrength), new(layerCount, 0, 0, 0));
        var distance = -Vector3.Transform(Vector3.Transform(part.Center, world), camera.ViewMatrix).Z;
        var skinned = part.Data.SkinWeights.Count == part.Data.Vertices.Count;
        // Opaque surfaces inside the occlusion map's view keep rain and wetness off what lies beneath them, as on desktop.
        var occludes = WeatherView is { } weather && appearance.AlphaMode != AlphaMode.Blend
            && (skinned || weather.Intersects(part.Bounds.Transform(world)));
        Draw(mesh, albedo, normal, mr, occ, emissive, Bytes(data),
            skinned ? MemoryMarshal.AsBytes(palette.AsSpan()).ToArray() : [],
            mirrored, appearance.AlphaMode == AlphaMode.Blend, distance, video, occludes, layers);

        int Texture(string? key, BuildAssetKind kind, int image)
        {
            if (key is not null) return LoadTexture(key, kind);
            if (image < 0 || imported.Model is not { } model) return 0;
            var index = ($"embedded:{model.Name}:{image}", kind);
            if (_textures.TryGetValue(index, out var id)) return id;
            var content = model.Images[image].Content;
            if (CookedTexture.IsKtx2(content))
            {
                using var stream = new MemoryStream(content, writable: false);
                return _textures[index] = UploadCooked(CookedTexture.ReadData(stream), kind);
            }
            var decoded = ImageResult.FromMemory(content, ColorComponents.RedGreenBlueAlpha);
            return _textures[index] = AddTexture(decoded.Width, decoded.Height, kind == BuildAssetKind.Color, decoded.Data);
        }
    }

    /// <summary>
    /// Uploads the font atlas when it changed and hands the frame's Canvas2D triangles to the overlay pass. Each batch
    /// names the texture it samples: -1 for the font atlas, -2 for the blurred backdrop, or an image's <see cref="TextureId"/>.
    /// The backdrop radius is the active scene's, clamped as the desktop renderer clamps it.
    /// </summary>
    internal static void DrawCanvas(PackedAssets assets, CanvasGeometry canvas, PostProcessSettings post)
    {
        if (_canvasAtlas != canvas.AtlasVersion)
        {
            CanvasAtlas(canvas.Font.Width, canvas.Font.Height, canvas.Font.Pixels);
            _canvasAtlas = canvas.AtlasVersion;
        }
        var batches = new int[canvas.Batches.Count * 7];
        for (var i = 0; i < canvas.Batches.Count; i++)
        {
            var batch = canvas.Batches[i];
            var (x, y, width, height) = canvas.Scissor(batch, (int)MathF.Round(canvas.Size.X * canvas.Scale),
                (int)MathF.Round(canvas.Size.Y * canvas.Scale));
            var image = batch.Backdrop ? -2 : batch.Image is { } texture ? TextureId(assets, texture) : -1;
            ((ReadOnlySpan<int>)[batch.FirstVertex, batch.VertexCount, x, y, width, height, image]).CopyTo(batches.AsSpan(i * 7));
        }
        var backdrop = canvas.WantsBackdrop ? PostProcessMath.Clamp(post.BackgroundBlurRadius, 0, 96, 0) : 0;
        Canvas(MemoryMarshal.AsBytes(canvas.VertexSpan).ToArray(), MemoryMarshal.AsBytes(batches.AsSpan()).ToArray(), canvas.Scale,
            backdrop);
    }

    internal static void ForgetCanvasAtlas() => _canvasAtlas = 0;

    /// <summary>
    /// Hands the world text of every loaded scene to the blended pass, batched as <c>WorldTextRenderer</c> batches it,
    /// with the active scene's <see cref="SceneRendering.WorldTextFogDensity"/>. Each font's atlas uploads on first use.
    /// </summary>
    internal static void DrawWorldText(Scene active, IEnumerable<Scene> scenes, int height)
    {
        WorldTexts.Clear();
        foreach (var scene in scenes) WorldTexts.AddRange(scene.WorldTexts);
        if (WorldTexts.Count == 0) return;
        TextBatcher.Prepare(active.MainCamera, (uint)height, CollectionsMarshal.AsSpan(WorldTexts));
        WorldTexts.Clear();
        if (TextBatcher.Batches.Count == 0) return;
        var batches = new int[TextBatcher.Batches.Count * 4];
        for (var i = 0; i < TextBatcher.Batches.Count; i++)
        {
            var (font, first, count, onTop) = TextBatcher.Batches[i];
            if (!TextAtlases.TryGetValue(font, out var atlas))
                TextAtlases[font] = atlas = AddTexture(WorldTextFont.AtlasWidth, font.AtlasHeight, false, font.Pixels);
            ((ReadOnlySpan<int>)[atlas, first, count, onTop ? 1 : 0]).CopyTo(batches.AsSpan(i * 4));
        }
        var style = new Vector4(MathF.Max(0, active.Rendering.WorldTextFogDensity), WorldTextFont.Spread, 0, 0);
        DrawText(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(TextBatcher.Glyphs)).ToArray(),
            MemoryMarshal.AsBytes(batches.AsSpan()).ToArray(), Bytes(style));
    }

    /// <summary>The session ends: its fonts' atlases go with it.</summary>
    internal static void ReleaseWorldText()
    {
        foreach (var atlas in TextAtlases.Values) ReleaseTexture(atlas);
        TextAtlases.Clear();
        TextBatcher.Clear();
    }

    private ImportedModel Model(string key) =>
        _models.TryGetValue(key, out var model) ? model : _models[key] = assets.Read(key) with { Name = key };

    private Part ResolvePart(string key)
    {
        if (_meshes.TryGetValue(key, out var part)) return part;
        if (key.StartsWith("builtin:", StringComparison.Ordinal))
            return _meshes[key] = new(PrimitiveMeshes.PrimitiveMesh(key), ResolveMaterial("builtin:Default"));
        var split = key.IndexOf('#');
        if (!key.StartsWith("glb:", StringComparison.Ordinal) || split < 0)
            throw new InvalidDataException($"Unsupported mesh '{key}'.");
        var asset = key[4..split];
        var model = Model(asset);
        ModelHierarchy.CreateHierarchy(model, asset, part: (partKey, primitive) =>
            _meshes.TryAdd(partKey, ModelPart(model, primitive)));
        return _meshes.TryGetValue(key, out part) ? part : throw new InvalidDataException($"Missing model part '{key}'.");
    }

    private static Part ModelPart(ImportedModel model, ImportedPrimitive primitive)
    {
        var material = primitive.Material < 0 ? null : model.Materials[primitive.Material];
        var surface = material is null ? new SurfaceSettings() : new SurfaceSettings
        {
            BaseColor = material.BaseColor, Metallic = material.Metallic ?? 1, Roughness = material.Roughness ?? 1,
            AlphaMode = material.AlphaMode, AlphaCutoff = material.AlphaCutoff,
            OcclusionStrength = material.OcclusionStrength ?? 1, EmissiveColor = material.EmissiveColor ?? Vector3.Zero,
        };
        return new(primitive.Data, surface, model, material);
    }

    private SurfaceSettings ResolveMaterial(string key)
    {
        if (_materials.TryGetValue(key, out var material)) return material;
        return _materials[key] = key switch
        {
            "builtin:Ground" => new() { BaseColor = new(0.15f, 0.20f, 0.24f, 1) },
            "builtin:Default" => new() { BaseColor = new(0.16f, 0.60f, 0.77f, 1) },
            _ when key.StartsWith(PackedAssets.MaterialPrefix, StringComparison.Ordinal) => assets.ReadMaterial(key[PackedAssets.MaterialPrefix.Length..]),
            _ => throw new InvalidDataException($"Unsupported material '{key}'."),
        };
    }

    private int LoadTexture(string key, BuildAssetKind kind)
    {
        if (_textures.TryGetValue((key, kind), out var texture)) return texture;
        using var stream = assets.OpenTexture(key, kind) ?? throw new FileNotFoundException($"Missing texture '{key}'.");
        return _textures[(key, kind)] = UploadCooked(CookedTexture.ReadData(stream), kind);
    }

    /// <summary>Whether the adapter samples BC textures; without it the player decodes blocks to RGBA8 on the CPU.</summary>
    internal static bool BlockCompression { get; set; }

    /// <summary>Uploads every cooked mip level, block-compressed as the desktop build ships it when the adapter allows.</summary>
    private static int UploadCooked(CookedTexture.Data data, BuildAssetKind kind)
    {
        if (kind is BuildAssetKind.Color or BuildAssetKind.Linear or BuildAssetKind.Normal)
            data = data.WithColorSpace(kind == BuildAssetKind.Color);
        // WebGPU needs whole blocks at the base level of a block-compressed texture.
        var compressed = data.IsCompressed && BlockCompression && data.Width % 4 == 0 && data.Height % 4 == 0;
        var levels = Enumerable.Range(0, data.Levels.Length)
            .Select(level => compressed ? data.Levels[level] : data.DecodeLevel(level)).ToArray();
        var format = compressed ? data.Format switch
        {
            KtxFormat.BC7UnormBlock => "bc7-rgba-unorm",
            KtxFormat.BC7SrgbBlock => "bc7-rgba-unorm-srgb",
            KtxFormat.BC5UnormBlock => "bc5-rg-unorm",
            KtxFormat.BC3UnormBlock => "bc3-rgba-unorm",
            KtxFormat.BC3SrgbBlock => "bc3-rgba-unorm-srgb",
            KtxFormat.BC1RgbUnormBlock or KtxFormat.BC1RgbaUnormBlock => "bc1-rgba-unorm",
            KtxFormat.BC1RgbSrgbBlock or KtxFormat.BC1RgbaSrgbBlock => "bc1-rgba-unorm-srgb",
            _ => throw new InvalidDataException($"Unsupported cooked texture format {data.Format}."),
        } : data.IsSrgb ? "rgba8unorm-srgb" : "rgba8unorm";
        return AddTextureLevels(format, data.Width, data.Height, levels.SelectMany(level => level).ToArray(),
            levels.Select(level => level.Length).ToArray());
    }

    private static int Upload(MeshData mesh)
    {
        // The glTF ushort joint indices and float32 weights occupy the last 24 bytes of each vertex.
        var vertices = new SkinVertex[mesh.Vertices.Count];
        for (var i = 0; i < vertices.Length; i++)
            vertices[i] = new(mesh.Vertices[i], mesh.SkinWeights.Count == vertices.Length ? mesh.SkinWeights[i] : default);
        return AddMesh(MemoryMarshal.AsBytes(vertices.AsSpan()).ToArray(),
            MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(mesh.Indices)).ToArray());
    }

    public void Dispose()
    {
        foreach (var part in _meshes.Values)
            if (part.Mesh != 0) ReleaseMesh(part.Mesh);
        foreach (var texture in _textures.Values)
            if (texture != 0) ReleaseTexture(texture);
        foreach (var body in _water.Keys.ToArray()) ReleaseWater(body);
        ReleaseRuntime();
        ResetGpu();
    }

    internal void ResetGpu()
    {
        foreach (var part in _meshes.Values) part.Mesh = 0;
        _textures.Clear();
        ForgetRuntime();
        _water.Clear();
    }

    /// <summary>The device was replaced: the shared light images, LTC table and fog history are gone with it.</summary>
    internal static void ResetSharedGpu()
    {
        _lightImages = new(LightImageLayers);
        _lightCubes = new(LightCubeSlots);
        _ltcUploaded = false;
        _environmentFor = null;
        _oceanMesh = 0;
        _wavesUploaded = false;
        Fog.Invalidate();
        Clouds.Reset();
        Screen.Reset();
        TextAtlases.Clear();
        TextBatcher.Clear();
        ForgetParticleSprites();
        ForgetScriptTextures();
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct SkinVertex(Vertex Vertex, SkinWeights Skin);

    private static byte[] Bytes<T>(T value) where T : unmanaged =>
        MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value, 1)).ToArray();

    [JSImport("beginFrame", "vulturedWeb")]
    private static partial void Begin(byte[] frame, byte[] lights, bool shadow, byte[] fog, byte[] post, int[] precipitation,
        byte[] clouds, int cloudWrite, byte[] sun, bool environment, byte[] screen);
    [JSImport("lightImage", "vulturedWeb")]
    private static partial void LightImage(int layer, byte[] rgba);
    [JSImport("ltcTable", "vulturedWeb")]
    private static partial void UploadLtc(byte[] texels);
    [JSImport("addTextureLevels", "vulturedWeb")]
    private static partial int AddTextureLevels(string format, int width, int height, byte[] levels, int[] lengths);
    [JSImport("addMesh", "vulturedWeb")]
    private static partial int AddMesh(byte[] vertices, byte[] indices);
    [JSImport("addTexture", "vulturedWeb")]
    private static partial int AddTexture(int width, int height, bool srgb, byte[] rgba);
    [JSImport("drawMesh", "vulturedWeb")]
    private static partial void Draw(int mesh, int albedo, int normal, int mr, int occlusion, int emission,
        byte[] uniforms, byte[] palette, bool mirrored, bool blend, float distance, string video, bool occludes, int layers);
    [JSImport("releaseMesh", "vulturedWeb")]
    private static partial void ReleaseMesh(int mesh);
    [JSImport("releaseTexture", "vulturedWeb")]
    private static partial void ReleaseTexture(int texture);
    [JSImport("canvasAtlas", "vulturedWeb")]
    private static partial void CanvasAtlas(int width, int height, byte[] rgba);
    [JSImport("drawWorldText", "vulturedWeb")]
    private static partial void DrawText(byte[] instances, byte[] batches, byte[] style);
    [JSImport("drawCanvas", "vulturedWeb")]
    private static partial void Canvas(byte[] vertices, byte[] batches, float scale, float backdropRadius);
    [JSImport("endFrame", "vulturedWeb")]
    private static partial void Submit();
}
