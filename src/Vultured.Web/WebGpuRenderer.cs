using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.JavaScript;
using Vultured.Player;
using StbImageSharp;

namespace Vultured.Web;

internal sealed partial class WebGpuRenderer(PackedAssets assets) : IDisposable
{
    /// <summary>Texels along the sun's shadow map before a quality tier scales it.</summary>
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
    private readonly LightGather _areaLights = new();
    private readonly Part[] _areaQuads = [new(RectLightQuad.Mesh(twoSided: false), new()), new(RectLightQuad.Mesh(twoSided: true), new())];

    private sealed class Part(MeshData data, SurfaceSettings material, ImportedModel? model = null, ImportedMaterial? maps = null)
    {
        public MeshData Data { get; } = data;
        public SurfaceSettings Material { get; } = material;
        public ImportedModel? Model { get; } = model;
        public ImportedMaterial? Maps { get; } = maps;
        /// <summary>What the glTF node of the part gives its morph targets.</summary>
        public IReadOnlyList<float> MorphWeights { get; init; } = [];
        public int Mesh { get; set; }
        public Aabb Bounds { get; } = Aabb.FromVertices(CollectionsMarshal.AsSpan(data.Vertices));
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct Frame(Matrix4x4 ViewProjection, Matrix4x4 InverseViewProjection, Matrix4x4 SunProjection,
        Vector4 Eye, Vector4 SunDirection, Vector4 SunColor, Vector4 Horizon, Vector4 Zenith, Vector4 Ground,
        Vector4 View, Vector4 FogGrid, Matrix4x4 WeatherProjection, Vector4 Weather, Vector4 WeatherVolume,
        Vector4 WeatherDrift, Vector4 Lightning, Vector4 CloudShape, Vector4 CloudWind, Vector4 ScreenSpace, LightMasks LightMasks,
        CloudShadowMap CloudShadow, Vector4 WeatherLook, Vector4 WeatherRegionCount, WeatherRegionArray WeatherRegions,
        Vector4 GroundMarks, Vector4 GroundCamera);

    [StructLayout(LayoutKind.Sequential)]
    private record struct DrawData(Matrix4x4 World, Matrix4x4 Normals, Vector4 BaseColor, Vector4 Surface, Vector4 Emissive, Vector4 Layers,
        Vector4 Toon, Vector4 Outline, Vector4 Coat, Vector4 Sheen, Vector4 Relief, TextureMapping Mapping);

    /// <summary>What the player of the session chose about the picture.</summary>
    internal static PlayerOptions Options
    {
        get;
        set => Volumes.Options = field = value;
    } = new();

    private static double _seconds;
    private static readonly LightGather Gathered = new();
    private static readonly List<WebLight> Selected = [];
    private static readonly FogHistory Fog = new();
    private static FogDetail _fogDetail;
    private static readonly CloudHistory Clouds = new();
    private static readonly ScreenSpaceHistory Screen = new();
    private static readonly WorldTextBatcher TextBatcher = new();
    private static readonly Dictionary<WorldTextFont, int> TextAtlases = [];
    private static readonly HashSet<WorldTextFont> TextFonts = [];
    private static readonly List<WorldText> WorldTexts = [];
    private static LayerCache<Texture> _lightImages = new(LightImageLayers);
    private static LayerCache<CubeTexture> _lightCubes = new(LightCubeSlots);
    private static LightProfileTables _lightProfiles = new();
    private static long _frameNumber;
    private static bool _ltcUploaded;
    /// <summary>The lighting the environment maps were last baked for, and the time that bake started.</summary>
    private static FrameLighting? _environmentFor;
    private static double _environmentAt;
    /// <summary>Whether the active scene draws inverted hull outlines (<c>Rendering.Outlines.InvertedHull</c>) this frame.</summary>
    private static bool _invertedHulls;

    /// <summary>
    /// Sends the frame's view, sun, weather, the local lights nearest the view, the volumetric fog and the post chain's
    /// values to WebGPU. The sun, the weather, the fog and the post settings come from the active scene, the lights from
    /// every loaded scene.
    /// </summary>
    /// <param name="camera">The main camera, or the one <see cref="FitPicture"/> gives in its place.</param>
    internal static void BeginFrame(PackedAssets assets, Scene active, IEnumerable<Scene> scenes, Camera camera, int width, int height, double time)
    {
        _frameSize = (width, height);
        var elapsed = (float)Math.Clamp(time - _seconds, 0, 0.1);
        _seconds = time;
        RefreshVolumes(active, scenes);
        SendReflectionProbes(camera.Position);
        var look = Volumes.Blend(active.Rendering, camera.Position);
        _invertedHulls = active.Rendering.Outlines.InvertedHull;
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
        // The camera's own place decides what it sees through; the ground and the rain follow the regions they are in.
        var here = weather?.At(camera.Position);
        if (here is { } local) lighting = WeatherRendering.Apply(in lighting, local);
        var tier = Options.Graphics.Active;
        var shadowSide = tier.SunShadowSize(ShadowSize);
        var (fogWidth, fogHeight) = FogMath.Size(tier.Fog);
        PictureDetail(shadowSide, (int)fogWidth, (int)fogHeight);
        // The new grid starts empty.
        if (_fogDetail != tier.Fog) Fog.Invalidate();
        _fogDetail = tier.Fog;
        var sun = WebSceneRendering.SunProjection(camera, aspect,
            active.Lighting with { ShadowDistance = active.Lighting.ShadowDistance * tier.ShadowDistance }, sunLight.Direction, shadowSide);
        if (!_ltcUploaded)
        {
            UploadLtc(MemoryMarshal.AsBytes([.. LtcTable.Texels(0), .. LtcTable.Texels(1)]).ToArray());
            _ltcUploaded = true;
        }

        _frameNumber++;
        _lightImages.BeginFrame();
        _lightCubes.BeginFrame();
        _lightProfiles.BeginFrame();
        var newProfiles = false;
        WebSceneRendering.SelectLights(Gathered, projection, camera.Position, MaxLights, Selected);
        var lights = new GpuLight[MaxLights];
        for (var i = 0; i < Selected.Count; i++)
        {
            var (type, index) = Selected[i];
            lights[i] = type switch
            {
                LightType.Point => LightPacking.Point(Gathered.Points[index], CubeLayer(Gathered.Points[index].Cookie),
                    profileSlot: Profile(Gathered.Points[index].Profile)),
                LightType.Spot => LightPacking.Spot(Gathered.Spots[index], ImageLayer(assets, Gathered.Spots[index].Cookie),
                    profileSlot: Profile(Gathered.Spots[index].Profile)),
                _ => LightPacking.Rect(Gathered.Rects[index], ImageLayer(assets, Gathered.Rects[index].Image)),
            };
        }

        if (newProfiles) LightProfiles(MemoryMarshal.AsBytes(_lightProfiles.Words.AsSpan()).ToArray());

        int Profile(LightProfile? profile)
        {
            var slot = _lightProfiles.Slot(profile, out var changed);
            newProfiles |= changed;
            return slot;
        }

        var seconds = (float)(time % 100000);
        var fogGrid = Fog.Prepare(look.Fog, projection, camera.Near, camera.Far, seconds, here, out var fog, lighting.WindVelocity);
        var enabled = sun != default && lighting.SunColor.LengthSquared() > 0;
        var peak = weather is null ? default : WeatherRendering.Peak(weather);
        var reaches = WeatherRendering.Reaches(peak);
        var top = 0f;
        var weatherProjection = reaches ? WeatherRendering.Projection(camera.Position, vulkan: false, out top) : default;
        WeatherView = reaches ? new Frustum(weatherProjection) : null;
        var drift = weather is null ? default : WeatherRendering.Drift(weather, lighting.CloudThickness);
        var cloudShape = new Vector4(lighting.CloudCoverage, lighting.CloudDensity, lighting.CloudAltitude, lighting.CloudThickness);
        var cloudWind = new Vector4(lighting.WindVelocity, seconds, 0);
        var cloudShadow = CloudShadowMap.Create(active.Lighting, cloudShape, drift.Z, -sunLight.Direction, here?.SunIntensity ?? 1, camera.Position);
        var regionArray = new WeatherRegionArray();
        var regions = WeatherRendering.Regions(weather, camera.Position, regionArray);
        // Screen-space AO and reflections over the screen prepass, with their history (Renderer.PrepareScreenSpace).
        var screenSpace = Options.Reduce(active.Rendering).ScreenSpace;
        var parameters = screenSpace.Parameters;
        var ambientOcclusion = screenSpace.AmbientOcclusion && parameters.W > 0;
        var reflections = screenSpace.Reflections;
        byte[] screen = [];
        if (ambientOcclusion || reflections)
            screen = Bytes(Screen.Next(camera.ProjectionMatrix(aspect), camera.ViewMatrix, camera.Near, ambientOcclusion,
                reflections, parameters));
        else Screen.Reset();
        var debugView = BrowserDebugView(active.Rendering.DebugView);
        DrawWeighted(WeightedTransparency.Applies(look.Transparency, debugView));
        var (groundMarks, groundCamera) = PrepareGroundMarks(active.GroundMarks, camera.Position);
        var frame = new Frame(projection, inverse, sun, new(camera.Position, Selected.Count), new(sunLight.Direction, enabled ? 1 : 0),
            new(lighting.SunColor, (float)debugView), new(lighting.SkyHorizon, 0), new(lighting.SkyZenith, 0), new(lighting.GroundColor, 0),
            WebSceneRendering.Viewport(camera, width, height), fogGrid, weatherProjection, WeatherRendering.Intensities(weather?.Current ?? default),
            reaches ? new(top, WeatherRendering.DepthRange, 0, 0) : default, drift, WeatherRendering.Lightning(weather),
            cloudShape, cloudWind, new(ambientOcclusion ? parameters.W : 0, reflections ? 1 : 0, ScreenSpaceMath.ReflectionFadeEnd, 0),
            new(lighting.SunChannels, LightChannels.Default, look.Fog.LightChannels, lighting.SunShadowChannels),
            cloudShadow, new(here?.SkyTint ?? Vector3.One, weather?.Current.Puddles ?? 1), new(regions, 0, 0, 0), regionArray, groundMarks, groundCamera);
        // The half-resolution cloud march and its history, as Renderer.Clouds.cs prepares them.
        byte[] clouds = [];
        var cloudWrite = 0;
        if (CloudHistory.Visible(cloudShape))
        {
            (var constants, cloudWrite) = Clouds.Prepare(projection, camera, cloudShape, cloudWind, drift);
            clouds = Bytes(constants);
        }
        else Clouds.Reset();
        var data = debugView.ShowsData();
        var (lut, lutSize) = LutTexture(assets, look.Lut);
        var post = data ? DataPost() : PostUniforms.Create(look.PostProcessing, look.Exposure * AdaptExposure(active.ExposureMeter, look.PostProcessing, elapsed),
            look.BloomStrength, (ulong)_frameNumber, lutSize);
        post = post with { Effects = post.Effects with { W = _meterKey } };
        var sunScreen = SunScreen.Project(projection, -sunLight.Direction, 1, aspect, data ? 0 : look.GodRayStrength,
            data ? 0 : look.LensFlareStrength, yUp: true);
        // The environment cube, its prefiltered copy and the irradiance follow the weathered lighting, as IblMaps does.
        var bakeEnvironment = _environmentFor is not { } built
            || IblSchedule.Due(!built.Equals(lighting), time - _environmentAt, lighting.CloudCoverage);
        if (bakeEnvironment)
        {
            _environmentFor = lighting;
            _environmentAt = time;
        }
        _frame = frame;
        // The waters follow the lights in the shader's Frame.
        Begin(Bytes(frame), [.. MemoryMarshal.AsBytes(lights.AsSpan()), .. Bytes(PrepareUnderwater(scenes, camera, aspect))], enabled, fogGrid == default ? [] : Bytes(fog), Bytes(post),
            WeatherRendering.PrecipitationCounts(peak), clouds, cloudWrite, Bytes(sunScreen), bakeEnvironment, screen, lut);
    }

    /// <summary>
    /// The camera and size in pixels of the frame's picture on a canvas of <paramref name="width"/> by <paramref name="height"/>.
    /// A 2D camera that upscales draws one pixel per art pixel, and the end of the post chain enlarges that, as
    /// Renderer.RecordViews does on desktop. Any other picture takes the resolution scale of the quality tier.
    /// </summary>
    internal static (Camera Camera, int Width, int Height) FitPicture(Camera camera, int width, int height, bool full = false)
    {
        if (camera.Flat is not { Layout: { } layout } flat || flat.Small(camera) is not { } small)
        {
            var (scaledWidth, scaledHeight) = full ? (width, height) : Options.Graphics.Active.PictureSize(width, height);
            // Every WebGPU device has textures of this size.
            var fit = Math.Min(1, 8192f / Math.Max(scaledWidth, scaledHeight));
            if (Math.Max(width, height) < 8192 && fit < 1) (scaledWidth, scaledHeight) = ((int)(scaledWidth * fit), (int)(scaledHeight * fit));
            full = (scaledWidth, scaledHeight) == (width, height);
            PixelPicture(full ? 0 : scaledWidth, full ? 0 : scaledHeight, 0, 0, 0);
            return (camera, scaledWidth, scaledHeight);
        }
        var (left, top) = layout.Origin(width, height);
        PixelPicture(layout.Width, layout.Height, left, top, layout.Scale);
        return (small, layout.Width, layout.Height);
    }

    /// <summary>
    /// Sizes the scene's targets: a small picture, where it starts on the canvas and its scale, which is zero for one that
    /// stretches over the canvas, or all zeros for the canvas itself.
    /// </summary>
    [JSImport("pixelPicture", "vulturedWeb")]
    private static partial void PixelPicture(int width, int height, int left, int top, int scale);

    /// <summary>Whether the main view averages its transparent layers (<see cref="TransparencyMode.WeightedBlended"/>).</summary>
    [JSImport("weightedTransparency", "vulturedWeb")]
    private static partial void DrawWeighted(bool on);

    /// <summary>Sizes the sun's shadow map and the fog grid.</summary>
    [JSImport("pictureDetail", "vulturedWeb")]
    private static partial void PictureDetail(int shadowSide, int fogWidth, int fogHeight);

    private static readonly HashSet<DebugView> _warnedDebugViews = [];

    /// <summary>The debug view the shaders draw: the lit picture for the ones the browser does not have.</summary>
    private static DebugView BrowserDebugView(DebugView asked)
    {
        var drawn = asked.ForBrowser();
        if (drawn != asked && _warnedDebugViews.Add(asked)) Log.Warning($"The browser has no {asked} debug view and draws the lit scene.");
        return drawn;
    }

    /// <summary>Post values that bring a debug view's numbers to the screen unchanged.</summary>
    private static PostUniforms DataPost() => PostUniforms.Create(DebugViews.DataPicture, exposure: 1, bloomStrength: 0, (ulong)_frameNumber);

    /// <summary>The main view's frame values, which the target views copy (<see cref="DrawViews"/>).</summary>
    private static Frame _frame;

    /// <summary>The precipitation occlusion map's view this frame, or null while the weather leaves surfaces dry.</summary>
    private static Frustum? WeatherView { get; set; }

    /// <summary>
    /// The light image layer holding a cookie or area-light image, which the texture fills at <see cref="LightImageSize"/>
    /// squared when it gets the layer, as on desktop: later changes to a <see cref="DynamicTexture"/> do not reach it. With
    /// every layer taken, the image unused for longest gives up its layer. -1 without an image or a free layer.
    /// </summary>
    private static int ImageLayer(PackedAssets assets, Texture? texture)
    {
        if (texture is null or { IsDisposed: true }) return -1;
        var layer = _lightImages.Acquire(texture, out var assigned);
        if (assigned) LightImage(layer, ImagePixels(assets, texture, LightImageSize));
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

    /// <summary>
    /// A texture's pixels resampled to a <paramref name="size"/> squared sRGB layer of the light or decal images: a package
    /// image, a script's pixels or a dynamic texture. A linear texture, such as a normal map, is sRGB-encoded so that
    /// sampling the layer returns its values.
    /// </summary>
    private static byte[] ImagePixels(PackedAssets assets, Texture texture, int size)
    {
        byte[] pixels;
        if (texture is DynamicTexture dynamic)
            pixels = WebSceneRendering.ResizeRgba(dynamic.Rgba, texture.Width, texture.Height, size);
        else if (texture.Pixels is { } rgba)
            pixels = WebSceneRendering.ResizeRgba(rgba, texture.Width, texture.Height, size);
        else
        {
            using var stream = assets.OpenTexture(texture.AssetKey!, texture.Kind)
                ?? throw new FileNotFoundException($"Missing image '{texture.AssetKey}'.");
            long position = stream.CanSeek ? stream.Position : 0;
            if (CookedTexture.ReadData(stream, out var prefix) is { } data)
            {
                // The smallest mip level that still covers a layer, so the resampling never skips texels.
                var level = 0;
                while (level + 1 < data.Levels.Length && CookedTexture.Dimension(data.Width, level + 1) >= size
                    && CookedTexture.Dimension(data.Height, level + 1) >= size) level++;
                pixels = WebSceneRendering.ResizeRgba(data.DecodeLevel(level), CookedTexture.Dimension(data.Width, level),
                    CookedTexture.Dimension(data.Height, level), size);
            }
            else
            {
                var image = CookedTexture.ReadRaster(stream, position, prefix);
                pixels = WebSceneRendering.ResizeRgba(image.Data, image.Width, image.Height, size);
            }
        }
        // The layers are sRGB, as on desktop, where the blit encodes a linear texture's values.
        if (!texture.Srgb) WebSceneRendering.EncodeSrgb(pixels);
        return pixels;
    }

    /// <summary>The geometry of a Mesh Renderer key, which the player wraps in the shared read-only <see cref="Mesh"/> of that key.</summary>
    internal MeshData FindMesh(string key) => ResolvePart(key).Data;

    internal IReadOnlyList<float> FindMorphWeights(string key) => ResolvePart(key).MorphWeights;

    /// <summary>
    /// The appearance a built-in or glTF material key names, for the shared <see cref="Material"/> of that key: a glTF
    /// material's own maps come from its part as it draws.
    /// </summary>
    internal SurfaceSettings KeySurface(string key) =>
        key.StartsWith("glb:", StringComparison.Ordinal) ? ResolvePart(key).Material : ResolveMaterial(key);

    /// <summary>The shared runtime material of a project .material.json path, which scripts edit through <c>App.Materials</c>.</summary>
    internal Material? MaterialAsset(string path)
    {
        if (_materialAssets.TryGetValue(path, out var material)) return material;
        if (!assets.Contains(path)) return null;
        // The package holds an instance's values resolved, so one whose parent is missing still draws.
        var surface = assets.ReadMaterial(path);
        return _materialAssets[path] = surface.Parent is { } key && MaterialAsset(key) is { } parent
            ? new Material(parent, surface, assets.OpenTexture) : new Material(surface, assets.OpenTexture);
    }

    /// <summary>
    /// Draws every visible node's <see cref="MeshRenderer"/>: the mesh of its key, or a mesh a script assigned, with its
    /// material. A node's Surface component overrides the material. Without a material the mesh draws with its own (the
    /// glTF primitive's, or the default), where the desktop draws nothing.
    /// </summary>
    internal void DrawScene(Scene scene, Camera camera, VideoService videos)
    {
        foreach (var node in WebSceneRendering.VisibleNodes(scene.Root))
        {
            if (DrawWorldCanvas(node, camera) || node.MeshRenderer is not { } renderer || node.IsInPieces
                || node.Components?.Water is { Shape: WaterShape.Mesh }) continue;
            var cable = node.Runtime.Cable;
            if ((cable is null ? renderer.Mesh : cable.Draw(scene.Cables.Alpha)) is not { IsDisposed: false, IndexCount: > 0 } mesh) continue;
            var material = renderer.Material;
            var part = mesh.AssetKey is { } key ? ResolvePart(key) : null;
            var authored = node.Components!.Surface;
            // A glTF material draws its part's images; with no material the mesh's own part does.
            var imported = authored is not null ? null
                : material?.Key is { } materialKey && materialKey.StartsWith("glb:", StringComparison.Ordinal) ? ResolvePart(materialKey)
                : material is null ? part : null;
            var surface = renderer.Override(authored ?? material?.Surface ?? part?.Material ?? ResolveMaterial("builtin:Default"));
            var parameters = surface.Shader is null ? null : renderer.ParametersFor(scene);
            var overrides = renderer.Overrides;
            var shared = authored is null ? material : null;
            // A texture key among the node's overrides replaces the material's runtime texture too.
            var runtime = new RuntimeMaps(overrides?.AlbedoTexture ?? (overrides?.Albedo is null ? shared?.AlbedoTexture : null),
                overrides?.NormalTexture ?? (overrides?.NormalMap is null ? shared?.NormalTexture : null),
                node.Components.DynamicLayers is not null ? node.Runtime.DynamicLayers : null,
                shared?.ViewOutput is { IsDisposed: false } output ? output.Image
                    : overrides?.EmissiveTexture ?? (overrides?.EmissiveMap is null ? shared?.EmissiveTexture : null),
                shared?.HeightTexture,
                overrides?.MetallicRoughnessTexture ?? (overrides?.MetallicRoughnessMap is null ? shared?.MetallicRoughnessTexture : null),
                overrides?.OcclusionTexture ?? (overrides?.OcclusionMap is null ? shared?.OcclusionTexture : null));
            var video = videos.ScreenId(node);
            var morph = cable is null ? renderer.RefreshMorphs() : null;
            var lod = LodRanges.Of(renderer, mesh);
            if (part is null)
            {
                DrawPart(morph is null ? ScriptMesh(mesh) : MorphedMesh(morph, mesh.VertexVersion, mesh.Geometry), Reached(mesh.LocalBox, morph), false, imported, surface, cable is null ? node.WorldMatrix : Matrix4x4.Identity, [], camera, video, runtime, node.LayerMask, LightChannels.Of(node), parameters, renderer.GroundMarks, lod);
                continue;
            }
            if (part.Mesh == 0 && morph is null) part.Mesh = Upload(part.Data);
            var drawn = morph is null ? part.Mesh : MorphedMesh(morph, mesh.VertexVersion, part.Data);
            var bounds = Reached(part.Bounds, morph);
            var skinned = part.Data.SkinWeights.Count == part.Data.Vertices.Count;
            // A skinned primitive's joints place it in its Animator's space, as on desktop.
            if (renderer is { Skin: { } skin, SkinSpace: { } space } && skinned)
                DrawPart(drawn, bounds, true, imported, surface, space.WorldMatrix, skin.JointMatrices, camera, video, runtime, node.LayerMask, LightChannels.Of(node), parameters, renderer.GroundMarks, lod);
            else DrawPart(drawn, bounds, skinned, imported, surface, node.WorldMatrix, [], camera, video, runtime, node.LayerMask, LightChannels.Of(node), parameters, renderer.GroundMarks, lod);
        }
        // Visible area light planes blend over the scene and cast no sun shadow, as on desktop.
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
            if (quad.Mesh == 0) quad.Mesh = Upload(quad.Data);
            DrawPart(quad.Mesh, quad.Bounds, false, null, surface, world, [], camera, "", new RuntimeMaps(null, null, null, light.Image), uint.MaxValue, LightChannels.All);
        }
        ReleaseUnusedRuntime();
    }

    /// <summary>
    /// The script textures of the node or of its shared material, the node's Dynamic layers, and the emission of an area light's
    /// image or a monitor material's view; any may be null.
    /// </summary>
    private readonly record struct RuntimeMaps(Texture? Albedo, Texture? Normal, DynamicLayerSurface? Layers, Texture? Emissive = null,
        Texture? Height = null, Texture? MetallicRoughness = null, Texture? Occlusion = null);

    /// <param name="imported">The glTF part whose images fill the maps the appearance has no key for; null for none.</param>
    /// <param name="layerMask">
    /// The node's layers: the views whose layer mask shares one draw the surface, and the decals of those layers land on it
    /// (blended surfaces receive none, as on desktop).
    /// </param>
    /// <param name="lightChannels">The lights that shine on the surface, and the sun's shadow that it casts (<see cref="LightChannels"/>).</param>
    /// <param name="parameters">The values of the appearance's custom shader; null without one.</param>
    /// <param name="groundMarks">Whether it shows the marks in the ground.</param>
    private void DrawPart(int mesh, Aabb bounds, bool skinned, Part? imported, SurfaceSettings appearance, Matrix4x4 world,
        ReadOnlySpan<Matrix4x4> palette, Camera camera, string video, RuntimeMaps runtime, uint layerMask, uint lightChannels, ShaderParameters? parameters = null,
        bool groundMarks = false, LodRanges lod = default)
    {
        var shader = 0;
        if (parameters is not null)
        {
            var translucent = appearance.AlphaMode == AlphaMode.Blend;
            if (CustomShader(appearance.Shader!, new(translucent, world.GetDeterminant() < 0,
                _invertedHulls && !translucent && appearance.OutlineWidth > 0)) is not { } compiled) return;
            // The custom layout gives the bindings of these to the shader's own textures.
            if ((shader = compiled) != 0)
                (runtime, appearance) = (runtime with { Layers = null, Height = null }, PlainSurface(appearance));
        }
        var layers = 0;
        var layerCount = 0;
        if (runtime.Layers is { } surface)
        {
            var gpu = PrepareLayers(surface);
            (layers, layerCount) = (gpu.Id, surface.Layers.Count);
            if (gpu.Mesh != 0) (mesh, lod) = (gpu.Draw(surface.Node.MeshRenderer), default);
        }
        var maps = imported?.Maps;
        var normal = runtime.Normal is { IsDisposed: false } normalTexture ? TextureId(assets, normalTexture)
            : Texture(appearance.NormalMap, BuildAssetKind.Normal, maps?.NormalImage ?? -1);
        var mr = runtime.MetallicRoughness is { IsDisposed: false } mrTexture ? TextureId(assets, mrTexture)
            : Texture(appearance.MetallicRoughnessMap, BuildAssetKind.Linear, maps?.MetallicRoughnessImage ?? -1);
        var occ = runtime.Occlusion is { IsDisposed: false } occlusionTexture ? TextureId(assets, occlusionTexture)
            : Texture(appearance.OcclusionMap, BuildAssetKind.Linear, maps?.OcclusionImage ?? -1);
        var emissive = runtime.Emissive is { IsDisposed: false } emissiveTexture ? TextureId(assets, emissiveTexture)
            : Texture(appearance.EmissiveMap, BuildAssetKind.Color, maps?.EmissiveImage ?? -1);
        var albedo = runtime.Albedo is { IsDisposed: false } albedoTexture ? TextureId(assets, albedoTexture)
            : Texture(appearance.Albedo, BuildAssetKind.Color, maps?.BaseColorImage ?? -1);
        var height = runtime.Height is { IsDisposed: false } heightTexture ? TextureId(assets, heightTexture)
            : Texture(appearance.HeightMap, BuildAssetKind.Linear, -1);
        var ramp = appearance.ShadingModel == ShadingModel.Toon ? Texture(appearance.ToonRamp, BuildAssetKind.Linear, -1) : 0;
        var cutoff = appearance.AlphaMode == AlphaMode.Mask ? appearance.AlphaCutoff : -1;
        var mirrored = world.GetDeterminant() < 0;
        var blended = appearance.AlphaMode == AlphaMode.Blend;
        var data = new DrawData(world, NormalMatrix.Compute(world), appearance.BaseColor,
            new(appearance.Metallic, appearance.Roughness, cutoff, normal == 0 ? 0 : appearance.NormalStrength),
            new(appearance.EmissiveColor, appearance.OcclusionStrength),
            new(layerCount, BitConverter.UInt32BitsToSingle(blended ? 0 : layerMask), GraphRow(appearance.Graph), BitConverter.UInt32BitsToSingle(lightChannels)),
            ShadingConstants.Toon(appearance, ramp != 0),
            new(appearance.OutlineColor, _invertedHulls && !blended ? ToonMath.Width(appearance.OutlineWidth) : 0),
            ShadingConstants.Coat(appearance), ShadingConstants.Sheen(appearance),
            ShadingConstants.Relief(appearance, height != 0) with { Z = lod.Level }, ShadingConstants.Mapping(appearance, _seconds).WithGroundMarks(groundMarks));
        var distance = -Vector3.Transform(Vector3.Transform(bounds.Center, world), camera.ViewMatrix).Z;
        // Opaque surfaces inside the occlusion map's view keep rain and wetness off what lies beneath them, as on desktop.
        var occludes = WeatherView is { } weather && appearance.AlphaMode != AlphaMode.Blend
            && (skinned || weather.Intersects(bounds.Transform(world)));
        if (shader != 0) UseShader(shader, parameters!);
        Draw(mesh, albedo, normal, mr, occ, emissive, height, ramp, Bytes(data),
            skinned ? MemoryMarshal.AsBytes(palette).ToArray() : [],
            mirrored, appearance.AlphaMode == AlphaMode.Blend, distance, video, occludes, layers, (int)layerMask,
            lod.First, lod.Count, lod.ShadowFirst, lod.ShadowCount);

        int Texture(string? key, BuildAssetKind kind, int image)
        {
            if (key is not null) return LoadTexture(key, kind);
            if (image < 0 || imported?.Model is not { } model) return 0;
            var index = ($"embedded:{model.Name}:{image}:{maps?.Sampling}", kind);
            if (_textures.TryGetValue(index, out var id)) return id;
            var content = model.Images[image].Content;
            if (CookedTexture.IsKtx2(content))
            {
                using var stream = new MemoryStream(content, writable: false);
                var cooked = CookedTexture.ReadData(stream);
                return _textures[index] = UploadCooked(maps?.Sampling is { } drawn ? cooked.WithSampling(drawn) : cooked, kind);
            }
            var decoded = ImageResult.FromMemory(content, ColorComponents.RedGreenBlueAlpha);
            return _textures[index] = AddTexture(decoded.Width, decoded.Height, kind == BuildAssetKind.Color, decoded.Data, maps?.Sampling);
        }
    }

    /// <summary>
    /// Uploads the font atlas when it changed and hands the frame's Canvas2D triangles to the overlay pass. Each batch
    /// names the texture it samples: -1 for the font atlas, -2 for the blurred backdrop, or an image's <see cref="TextureId"/>.
    /// The backdrop radius is the active scene's, clamped as the desktop renderer clamps it.
    /// </summary>
    internal static void DrawCanvas(PackedAssets assets, CanvasGeometry canvas, PostProcessSettings post)
    {
        UploadCanvasAtlas(canvas);
        var batches = PackBatches(assets, canvas, (int)MathF.Round(canvas.Size.X * canvas.Scale), (int)MathF.Round(canvas.Size.Y * canvas.Scale));
        var backdrop = canvas.WantsBackdrop ? PostProcessMath.Clamp(post.BackgroundBlurRadius, 0, 96, 0) : 0;
        Canvas(MemoryMarshal.AsBytes(canvas.VertexSpan).ToArray(), batches, canvas.Scale, backdrop);
    }

    private static void UploadCanvasAtlas(CanvasGeometry canvas)
    {
        if (_canvasAtlas == canvas.AtlasVersion) return;
        CanvasAtlas(canvas.Font.Width, canvas.Font.Height, canvas.Font.Pixels);
        _canvasAtlas = canvas.AtlasVersion;
    }

    private static byte[] PackBatches(PackedAssets assets, CanvasGeometry canvas, int targetWidth, int targetHeight)
    {
        var batches = new int[canvas.Batches.Count * 7];
        for (var i = 0; i < canvas.Batches.Count; i++)
        {
            var batch = canvas.Batches[i];
            var (x, y, width, height) = canvas.Scissor(batch, targetWidth, targetHeight);
            var image = batch.Backdrop ? -2 : batch.Image is { } texture ? TextureId(assets, texture) : -1;
            ((ReadOnlySpan<int>)[batch.FirstVertex, batch.VertexCount, x, y, width, height, image]).CopyTo(batches.AsSpan(i * 7));
        }
        return MemoryMarshal.AsBytes(batches.AsSpan()).ToArray();
    }

    internal static void ForgetCanvasAtlas() => _canvasAtlas = 0;

    /// <summary>
    /// Hands the world text of every loaded scene to the blended pass, batched as <c>WorldTextRenderer</c> batches it,
    /// with the active scene's <see cref="SceneRendering.WorldTextFogDensity"/>. Each font's atlas uploads on first use.
    /// </summary>
    internal static void DrawWorldText(PackedAssets assets, Scene active, IEnumerable<Scene> scenes, Camera camera, int height)
    {
        WorldTexts.Clear();
        foreach (var scene in scenes) WorldTexts.AddRange(scene.WorldTexts);
        if (WorldTexts.Count == 0) return;
        WorldTextBatcher.AddGlyphs(CollectionsMarshal.AsSpan(WorldTexts), TextFonts, static _ => { });
        TextBatcher.Prepare(camera, (uint)height, CollectionsMarshal.AsSpan(WorldTexts));
        WorldTexts.Clear();
        if (TextBatcher.Batches.Count == 0) return;
        var batches = new int[TextBatcher.Batches.Count * 4];
        for (var i = 0; i < TextBatcher.Batches.Count; i++)
        {
            var (font, first, count, onTop, page) = TextBatcher.Batches[i];
            var atlas = page is null ? 0 : TextureId(assets, page);
            if (page is null && !TextAtlases.TryGetValue(font, out atlas))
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

    internal ImportedModel Model(string key) =>
        _models.TryGetValue(key, out var model) ? model : _models[key] = assets.Read(key) with { Name = key };

    private Part ResolvePart(string key)
    {
        if (_meshes.TryGetValue(key, out var part)) return part;
        if (key.StartsWith("builtin:", StringComparison.Ordinal))
            return _meshes[key] = new(PrimitiveMeshes.PrimitiveMesh(key), ResolveMaterial("builtin:Default"));
        if (!ModelPartKey.TryParse(key, out var name)) throw new InvalidDataException($"Unsupported mesh '{key}'.");
        var model = Model(name.Asset);
        ModelHierarchy.CreateHierarchy(model, name.Asset, (partKey, primitive, node) =>
        {
            _meshes.TryAdd(partKey, ModelPart(model, primitive, node, null));
            if (name.Variant is not null && partKey == (name with { Variant = null }).ToString()) _meshes.TryAdd(key, ModelPart(model, primitive, node, name.Variant));
        });
        return _meshes.TryGetValue(key, out part) ? part : throw new InvalidDataException($"Missing model part '{key}'.");
    }

    /// <summary>The project material the import settings draw in place of a part's own, or null.</summary>
    internal string? PartAsset(string key) => key.StartsWith("glb:", StringComparison.Ordinal) ? ResolvePart(key).Maps?.Asset : null;

    private static Part ModelPart(ImportedModel model, ImportedPrimitive primitive, ImportedNode node, string? variant)
    {
        var index = primitive.MaterialFor(model, variant);
        var material = index < 0 ? null : model.Materials[index];
        var surface = material is null ? new SurfaceSettings() : new SurfaceSettings
        {
            BaseColor = material.BaseColor, Metallic = material.Metallic ?? 1, Roughness = material.Roughness ?? 1,
            AlphaMode = material.AlphaMode, AlphaCutoff = material.AlphaCutoff,
            NormalStrength = material.NormalStrength ?? 1, OcclusionStrength = material.OcclusionStrength ?? 1, EmissiveColor = material.EmissiveColor ?? Vector3.Zero,
            UvTiling = material.Uv.Tiling, UvOffset = material.Uv.Offset, UvRotation = material.Uv.Rotation,
            SeparateNormalUv = material.NormalUv is not null, NormalUvTiling = material.NormalUv?.Tiling ?? Vector2.One,
            NormalUvOffset = material.NormalUv?.Offset ?? default, NormalUvRotation = material.NormalUv?.Rotation ?? 0,
            Layers = material.Layers,
        };
        return new(primitive.Data, surface, model, material) { MorphWeights = node.MorphWeights };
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
        return Sample(AddTextureLevels(format, data.Width, data.Height, levels.SelectMany(level => level).ToArray(),
            levels.Select(level => level.Length).ToArray()), data.Sampling);
    }

    private static int AddTexture(int width, int height, bool srgb, byte[] rgba, TextureSampling? sampling = null) =>
        Sample(AddTexture(width, height, srgb, rgba, sampling?.Mipmaps != false), sampling ?? TextureSampling.Default);

    /// <summary>Gives the texture a sampler of its own unless each pass's default one already matches.</summary>
    private static int Sample(int texture, TextureSampling sampling)
    {
        if (sampling.Filter != TextureFilter.Linear || sampling.Wrap != TextureWrap.Repeat)
            TextureSampler(texture, sampling.Filter == TextureFilter.Point, sampling.Wrap switch
            {
                TextureWrap.Clamp => "clamp-to-edge",
                TextureWrap.Mirror => "mirror-repeat",
                _ => "repeat",
            });
        return texture;
    }

    public void Dispose()
    {
        foreach (var part in _meshes.Values)
            if (part.Mesh != 0) ReleaseMesh(part.Mesh);
        foreach (var texture in _textures.Values)
            if (texture != 0) ReleaseTexture(texture);
        foreach (var body in _water.Keys.ToArray()) ReleaseWater(body);
        ReleaseTerrain();
        ReleaseRuntime();
        ResetGpu();
    }

    internal void ResetGpu()
    {
        foreach (var part in _meshes.Values) part.Mesh = 0;
        _textures.Clear();
        ForgetRuntime();
        _water.Clear();
        _terrain = null;
    }

    /// <summary>The device was replaced: the shared light images, LTC table and fog history are gone with it.</summary>
    internal static void ResetSharedGpu()
    {
        _lightImages = new(LightImageLayers);
        _lightCubes = new(LightCubeSlots);
        _lightProfiles = new();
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
        ForgetTrailTextures();
        ForgetSprites();
        ForgetDecals();
        ForgetGraphs();
        ForgetShaders();
        ForgetReflections();
        ForgetScriptTextures();
        ScriptMeshes.Clear();
    }

    [StructLayout(LayoutKind.Sequential)]
    private record struct SkinVertex(Vertex Vertex, SkinWeights Skin);

    private static byte[] Bytes<T>(T value) where T : unmanaged =>
        MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value, 1)).ToArray();

    [JSImport("beginFrame", "vulturedWeb")]
    private static partial void Begin(byte[] frame, byte[] lights, bool shadow, byte[] fog, byte[] post, int[] precipitation,
        byte[] clouds, int cloudWrite, byte[] sun, bool environment, byte[] screen, int lut);
    [JSImport("lightImage", "vulturedWeb")]
    private static partial void LightImage(int layer, byte[] rgba);
    [JSImport("lightProfiles", "vulturedWeb")]
    private static partial void LightProfiles(byte[] tables);
    [JSImport("ltcTable", "vulturedWeb")]
    private static partial void UploadLtc(byte[] texels);
    [JSImport("addTextureLevels", "vulturedWeb")]
    private static partial int AddTextureLevels(string format, int width, int height, byte[] levels, int[] lengths);
    [JSImport("addMesh", "vulturedWeb")]
    private static partial int AddMesh(byte[] vertices, byte[] indices);
    [JSImport("addTexture", "vulturedWeb")]
    private static partial int AddTexture(int width, int height, bool srgb, byte[] rgba, bool mipmaps);
    [JSImport("textureSampler", "vulturedWeb")]
    private static partial void TextureSampler(int texture, bool point, string wrap);
    [JSImport("drawMesh", "vulturedWeb")]
    private static partial void Draw(int mesh, int albedo, int normal, int mr, int occlusion, int emission, int height, int ramp,
        byte[] uniforms, byte[] palette, bool mirrored, bool blend, float distance, string video, bool occludes, int layers, int viewMask,
        int firstIndex, int indexCount, int firstShadowIndex, int shadowIndexCount);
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
