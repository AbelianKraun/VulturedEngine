using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Vultured.Splines;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;
using Semaphore = Silk.NET.Vulkan.Semaphore;

namespace Vultured;

/// <summary>What the last frame drew, for diagnostics.</summary>
/// <param name="Submitted">Items handed to the renderer.</param>
/// <param name="Drawn">Items inside the camera's view.</param>
/// <param name="ShadowCasters">Items drawn into the shadow map.</param>
/// <param name="Particles">Particles drawn.</param>
/// <param name="DrawCalls">Mesh draw calls in the scene and shadow passes; instanced items share one.</param>
public readonly record struct RenderStats(int Submitted, int Drawn, int ShadowCasters, int Particles = 0, int DrawCalls = 0)
{
    /// <summary>Total live particles, including those beyond the renderer's instance limit.</summary>
    public int LiveParticles { get; init; }

    /// <summary>Live counts in the emitter order passed to the renderer for this frame.</summary>
    public ReadOnlyMemory<int> ParticlesPerEmitter { get; init; }
    public int TrailVertices { get; init; }
    public int TrailDraws { get; init; }
    /// <summary>Sprites in view.</summary>
    public int Sprites { get; init; }
    /// <summary>Tilemap chunks in view, over every layer.</summary>
    public int TileChunks { get; init; }
    /// <summary>Instanced draws the sprites and the tilemaps took, already part of <see cref="DrawCalls"/>.</summary>
    public int SpriteDraws { get; init; }
    /// <summary>2D lights that reach the view of lit sprites.</summary>
    public int Lights2D { get; init; }
    /// <summary>Edges of 2D shadow casters drawn into the shadow map of those lights.</summary>
    public int ShadowEdges2D { get; init; }
    public int VisibleDecals { get; init; }
    public int VisibleProjectors { get; init; }
    public int ProjectorShadowMaps { get; init; }
    public int OcclusionCulled { get; init; }
    public int LightmappedObjects { get; init; }
}

/// <summary>
/// Forward renderer. Each frame draws a sun shadow map, then the scene with PBR shading into a
/// multisampled HDR target (opaque surfaces, sky, then transparent surfaces back to front),
/// and finally applies bloom and tone mapping into the window.
/// </summary>
public sealed unsafe partial class Renderer : IDisposable
{
    internal const int FramesInFlight = 2;
    private const uint MaxMaterials = 1024;
    private const uint ShadowMapSize = 2048;

    /// <summary>Point, spot and rectangular lights shaded per frame; extra lights are ignored.</summary>
    public const int MaxLights = ClusteredLights.MaxLights;

    private struct Frame
    {
        public CommandBuffer Commands;
        public Semaphore ImageAvailable;
        public Fence InFlight;
        public GpuBuffer Uniforms;
        public GpuBuffer Objects; // ObjectData per instance, rewritten every frame.
        public int ObjectCapacity;
        public GpuBuffer? Decals, DecalTiles;
        public RenderTarget? ProjectorAtlas;
        public int ProjectorImages;
        public DescriptorSet DescriptorSet;
    }

    private static readonly long StartTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();

    /// <summary>
    /// Replaces the wall clock that drives cloud drift and sky-reflection refreshes. Set it each frame for
    /// reproducible images (see <see cref="ApplicationOptions.Deterministic"/>); null uses real time.
    /// </summary>
    public double? SimulatedSeconds { get; set; }

    private double Now => SimulatedSeconds ?? System.Diagnostics.Stopwatch.GetElapsedTime(StartTimestamp).TotalSeconds;

    /// <summary>App time since the previous frame, for water simulation and motion blur; null measures <see cref="Now"/>.</summary>
    internal float? FrameDeltaSeconds { get; set; }

    /// <summary>Layout of the Frame uniform block in common.glsl (std140).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct FrameUniforms
    {
        public Matrix4x4 ViewProjection;
        public Matrix4x4 InverseViewProjection;
        public CascadeMatrixArray LightViewProjection;
        public Vector4 CameraPosition;
        public Vector4 SunDirection;
        public Vector4 SunColor;
        public Vector4 SkyZenith;
        public Vector4 SkyHorizon;
        public Vector4 GroundColor;
        public Vector4 CascadeSplits;
        public Vector4 CascadeTexels;
        public Vector4 LightGrid;
        public Vector4 LightView;
        public Vector4 CloudShape;
        public Vector4 CloudWind;
        public Vector4 PhysicalSun;
        public Vector4 PhysicalMoon;
        public Vector4 PhysicalSunColor;
        public Vector4 FogGrid;
        public Vector4 ScreenSpace;
        public Matrix4x4 PreviousViewProjection;
        public Vector4 MotionHistory;
        public Matrix4x4 WeatherProjection;
        public Vector4 Weather;
        public Vector4 WeatherVolume;
        public Vector4 Lightning;
        public Vector4 WeatherDrift;
        public Vector4 ShadowViewDepth;
        public Vector4 ReflectionClipPlane;
        public Vector4 ReflectionDepth;
        public Vector4 RayEffects;
        public Vector4 ProbeOriginSpacing;
        public Vector4 ProbeCountsDistance;
        public Vector4 RayShadowLights;
        public Vector4 OrthographicViewDepth;
        public Vector4 DecalView;
        public Vector4 ProjectorView;
        public GpuProjectorArray Projectors;
        /// <summary>Blocker samples, filter samples.</summary>
        public Vector4 SoftShadows;
        public GpuShadowTileArray ShadowTiles;
        public GpuShadowArray LocalShadows;
        public Vector4 ReflectionProbeCount;
        public ReflectionProbeArray ReflectionProbes;
        public WindField Wind;
        public LightMasks LightMasks;
        public GpuUnderwater Underwater;

        internal static FrameUniforms ForCamera(Camera camera, Extent2D extent)
        {
            var projection = camera.ViewProjection((float)extent.Width / extent.Height);
            Matrix4x4.Invert(projection, out var inverse);
            return new FrameUniforms
            {
                ViewProjection = projection,
                InverseViewProjection = inverse,
                CameraPosition = new Vector4(camera.Position, 1),
                OrthographicViewDepth = camera.Projection == ProjectionMode.Orthographic
                    ? new Vector4(camera.Forward, -Vector3.Dot(camera.Position, camera.Forward)) : Vector4.Zero,
                LightView = new Vector4(extent.Width, extent.Height, camera.Near,
                    LightClusters.Slices / FogMath.LogDepthRange(camera.Near, camera.Far)),
            };
        }
    }

    [InlineArray(Vultured.ReflectionProbes.MaxVisible)]
    internal struct ReflectionProbeArray
    {
        private GpuReflectionProbe _first;
    }

    [InlineArray(ShadowCascades.Count)]
    internal struct CascadeMatrixArray
    {
        private Matrix4x4 _first;
    }

    /// <summary>Layout of the Object push constant block in common.glsl: what one batch of instances shares.</summary>
    [StructLayout(LayoutKind.Explicit)]
    private struct ObjectConstants
    {
        /// <summary>The first instance's, for custom shaders; the others read ObjectData.</summary>
        [FieldOffset(0)] public SurfaceConstants Values;
        [FieldOffset(16)] public Vector4 Surface;
        [FieldOffset(48)] public int ShadowCascade;
        [FieldOffset(52)] public uint Features;
        [FieldOffset(56)] public uint Attenuation;
        [FieldOffset(56)] public uint ReceiverMask;
        [FieldOffset(60)] public uint Refraction;
        [FieldOffset(64)] public Vector4 Coat;
        [FieldOffset(76)] public uint LayeredReceiverMask;
        [FieldOffset(80)] public Vector4 Sheen;
        [FieldOffset(96)] public Vector4 Transport;
        [FieldOffset(112)] public Vector4 Film;

        // The base and layered fragment shaders use separate layouts within the same Vulkan push range.
        [FieldOffset(64)] public Vector4 Toon;
        [FieldOffset(80)] public Vector4 Outline;
        [FieldOffset(96)] public Vector4 MirrorTint;
        [FieldOffset(112)] public Vector4 MirrorFallback;
    }

    private const uint EffectPushBytes = 128;
    private const uint BaseObjectPushBytes = 52;
    private const uint ToonObjectPushBytes = 96;
    private const uint ToonRampBinding = 5 + MaterialLayerMaps.Count;
    private const uint HeightMapBinding = ToonRampBinding + 1;
    private const int MaterialSamplerCount = (int)LightmapBindingSlot + 1;
    private const ShaderStageFlags AllStages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;

    private readonly GraphicsDevice _gd;
    private readonly IWindow _window;
    private readonly Vk _vk;
    private readonly Swapchain _swapchain;
    private readonly PostProcess _post;
    private readonly SampleCountFlags _samples;
    private readonly CommandPool _commandPool;
    private readonly DescriptorPool _descriptorPool;
    private readonly DescriptorSetLayout _frameLayout;
    private readonly DescriptorSetLayout _materialLayout;
    private readonly PipelineLayout _pipelineLayout;
    private readonly Pipeline _opaquePipeline;
    private readonly Pipeline _transparentPipeline;
    private readonly Pipeline _shadowPipeline;
    private readonly Pipeline _shadowMaskPipeline; // Alpha-tested casters: samples the albedo and discards.
    private readonly Pipeline _skyPipeline, _viewSkyPipeline;
    private readonly ParticleRenderer _particles;
    private readonly TrailRenderer _trails;
    private readonly DebugLineRenderer _debugLines;
    private readonly FlameRenderer _flames;
    private readonly WorldTextRenderer _worldText;
    private readonly TerrainRenderer _terrain;
    private RenderTarget _shadowMap;
    private readonly Sampler _shadowSampler;
    private readonly Sampler _sceneDepthSampler;
    private readonly Texture _flatNormalMap;
    private readonly Texture _whiteTexture; // Neutral default for metallic-roughness, occlusion and emissive.
    private readonly ClusteredLights _lights;
    private readonly GpuProfiler _profiler;
    private readonly LightImages _lightImages;
    private bool _disposed;
    private readonly RectLightQuads _rectQuads;
    private readonly Frame[] _frames = new Frame[FramesInFlight];
    private readonly SkinningPass _skinning;
    private RayGeometry? _rayGeometry;
    public bool SupportsRayQuery => _gd.SupportsRayQuery;
    private bool UseRayGeometry => SupportsRayQuery && (RayTracing.BuildGeometry || RayTracing.Shadows || UseDdgi || UseRayReflections);
    private readonly List<RenderItem> _opaque = [];
    private readonly List<RenderItem>[] _shadowCasters = new List<RenderItem>[ShadowCascades.Count];
    private readonly Frustum[] _cascadeViews = new Frustum[ShadowCascades.Count];
    private readonly List<(float DistanceSquared, RenderItem Item)> _transparent = [];
    private readonly List<RenderItem> _transparentItems = [];
    private readonly List<DrawBatch<RenderItem>> _opaqueBatches = [];
    private readonly List<DrawBatch<RenderItem>> _transparentBatches = [];
    private readonly List<DrawBatch<RenderItem>>[] _shadowBatches = new List<DrawBatch<RenderItem>>[ShadowCascades.Count];
    private RenderTarget _depth;
    private RenderTarget? _resolvedDepth;
    private RenderTarget? _multisampledColor;
    private Semaphore[] _renderFinished = [];
    private int _frameIndex;
    private bool _resized;
    private SunScreen _sun;

    /// <summary>The settings of the scene being drawn. <see cref="DrawFrame"/> takes them every frame.</summary>
    private SceneRendering _settings = new();
    /// <summary>What the Post volumes make of <see cref="_settings"/> for the camera of the view being drawn.</summary>
    private BlendedPost _blended = new();
    private float Exposure => _blended.Exposure;
    private float BloomStrength => _blended.BloomStrength;
    private float GodRayStrength => _blended.GodRayStrength;
    private float LensFlareStrength => _blended.LensFlareStrength;
    private PostProcessSettings PostProcessing => _blended.PostProcessing;

    /// <summary>The Post volumes of the loaded scenes, up to date for the frame.</summary>
    internal PostVolumes PostVolumes { get; } = new();

    /// <summary>The meter of every view through <see cref="MeterCamera"/>, the scene's main camera; other views have their own.</summary>
    internal ExposureMeter MainMeter { get; set; } = new();
    internal Camera? MeterCamera { get; set; }

    /// <summary>Seconds automatic exposure adapts over this frame.</summary>
    internal float AdaptationSeconds { get; set; } = 1 / 60f;
    private ulong _meterFrame;

    private Metering MeterFor(View? view) =>
        new(view is null || ReferenceEquals(view.Camera, MeterCamera) ? MainMeter : view.ExposureMeter, _frameIndex, AdaptationSeconds, _meterFrame);

    /// <summary>The exposure a view is drawn with, as far as automatic exposure had adapted by the last frame.</summary>
    private float AppliedExposure(View? view, PostProcessSettings settings) =>
        (view?.Exposure ?? Exposure) * MeterFor(view).Meter!.Multiplier * (settings.AutoExposure ? 1f : _exposureMultiplier);

    public RenderStats Stats { get; private set; }

    /// <summary>Terrain drawn in the scene and shadow passes. It must outlive every frame drawn with it.</summary>
    public Terrain? Terrain
    {
        get => _terrain.Terrain;
        set => _terrain.Terrain = value;
    }

    /// <summary>What the terrain passes drew last frame.</summary>
    public TerrainStats TerrainStats => _terrain.Stats;
    public (int Near, int Mid, int Far) GrassLodCounts => _terrain.GrassLodCounts;
    public int GrassOccludedTiles => _terrain.GrassOccludedTiles;
    internal void ApplySceneGrass(Scene scene) => _terrain.ApplySceneGrass(scene);

    /// <summary>Drawn over the tone-mapped picture when set.</summary>
    internal DebugUi? Overlay { get; set; }

    /// <summary>App UI, drawn after tone mapping and under <see cref="Overlay"/>.</summary>
    internal Canvas2D? Canvas { get; set; }

    internal Format OutputFormat => _swapchain.Format;

    private bool _vsync;
    /// <summary>Whether frames wait for the display. Set it between frames.</summary>
    internal bool VSync
    {
        get => _vsync;
        set
        {
            if (_vsync == value) return;
            _vsync = value;
            _swapchain.SetVSync(value);
            _resized = true;
        }
    }

    /// <summary>GPU time per pass and CPU time per phase of recent frames.</summary>
    public FrameTimings Timings { get; } = new();

    private static readonly string[] ShadowScopes = [.. Enumerable.Range(0, ShadowCascades.Count).Select(i => $"Shadow {i}")];

    /// <param name="samples">MSAA sample count; clamped to what the GPU supports. 1 disables antialiasing.</param>
    /// <param name="vsync">False presents without waiting for the display, so frame rate is not capped.</param>
    public Renderer(GraphicsDevice gd, IWindow window, int samples = 4, bool vsync = true)
    {
        _gd = gd;
        _window = window;
        _vk = gd.Vk;
        _samples = ChooseSceneSamples(samples);
        _swapchain = new Swapchain(gd, window.FramebufferSize, vsync);
        _vsync = vsync;
        _profiler = new GpuProfiler(gd, FramesInFlight, Timings);
        _pictureExtent = _swapchain.Extent;
        _post = new PostProcess(gd, _pictureExtent, _swapchain.Format, _profiler);
        CreateRenderTargets();
        _window.FramebufferResize += _ => _resized = true;

        var poolInfo = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex = gd.QueueFamily,
        };
        _vk.CreateCommandPool(gd.Device, in poolInfo, null, out _commandPool).ThrowOnError("vkCreateCommandPool");

        for (var i = 0; i < _shadowCasters.Length; i++) _shadowCasters[i] = [];
        for (var i = 0; i < _shadowBatches.Length; i++) _shadowBatches[i] = [];
        _shadowMap = RenderTarget.ShadowMap(gd, ShadowMapSize, ShadowCascades.Count);
        _shadowSampler = CreateShadowSampler();
        _sceneDepthSampler = CreateSceneDepthSampler();
        _flatNormalMap = Texture.SolidColor(gd, new Vector4(0.5f, 0.5f, 1f, 1f));
        _whiteTexture = Texture.SolidColor(gd, Vector4.One);
        _emptyLightmapUvs = GpuBuffer.CreateWithData<Vector2>(gd, [Vector2.Zero], BufferUsageFlags.StorageBufferBit, "Unused lightmap UV1");
        _emptyLayerData = GpuBuffer.CreateWithData(gd, new Vector4[LayerParameterCount + 1], BufferUsageFlags.StorageBufferBit, "Unused dynamic layers");

        var tessellationStages = gd.SupportsTessellation
            ? ShaderStageFlags.TessellationControlBit | ShaderStageFlags.TessellationEvaluationBit
            : ShaderStageFlags.None;
        _frameLayout = CreateSetLayout(
            (DescriptorType.UniformBuffer, AllStages | ShaderStageFlags.ComputeBit | tessellationStages),
            (DescriptorType.CombinedImageSampler, FogLightStages),
            (DescriptorType.StorageBuffer, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit | tessellationStages), // 2: per-object data (instancing).
            (DescriptorType.StorageBuffer, FogLightStages), // 3: lights.
            (DescriptorType.StorageBuffer, FogLightStages), // 4: cluster ranges.
            (DescriptorType.StorageBuffer, FogLightStages), // 5: cluster light indices.
            // Image-based lighting.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 6: opaque refraction snapshot.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 7: prefiltered specular cube.
            (DescriptorType.CombinedImageSampler, FogLightStages),                 // 8: irradiance cube.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 9: BRDF table.
            // Light cookies, area-light images and the LTC tables (see LightImages).
            (DescriptorType.CombinedImageSampler, FogLightStages),                 // 10: cookie and image array.
            (DescriptorType.CombinedImageSampler, FogLightStages),                 // 11: point cookie cube array.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 12: LTC matrix and magnitude tables.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 13: opaque scene depth.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 14: cloud shape noise volume.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 15: cloud detail noise volume.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 16: atmosphere sky view.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 17: aerial radiance.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 18: aerial transmittance.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 19: integrated fog volume.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 20: GTAO.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 21: SSR.
            (DescriptorType.CombinedImageSampler, AllStages),                      // 22: precipitation depth.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 23: RT shadow visibility.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 24: prepass depth for ray effects.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 25: probe irradiance.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 26: probe distance moments.
            (DescriptorType.CombinedImageSampler, AllStages),                     // 27: probe relocation and classification.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 28: RT reflections.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 29: point, spot and area shadow atlas.
            (DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit),         // 30: visible decals.
            (DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit),         // 31: decal tile lists.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 32: decal albedo layers.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 33: decal normal layers.
            (DescriptorType.CombinedImageSampler, FogLightStages),                 // 34: projector shadow atlas.
            (DescriptorType.CombinedImageSampler, FogLightStages),                 // 35–38: projector sources.
            (DescriptorType.CombinedImageSampler, FogLightStages),
            (DescriptorType.CombinedImageSampler, FogLightStages),
            (DescriptorType.CombinedImageSampler, FogLightStages),
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),  // 39: the shadow atlas as plain depth.
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit | ShaderStageFlags.ComputeBit), // 40: reflection probe pictures.
            (DescriptorType.StorageBuffer, FogLightStages)); // 41: light profile tables.
        var materialBindings = new (DescriptorType, ShaderStageFlags)[LayerDataBinding + 1];
        Array.Fill(materialBindings, (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit));
        for (var binding = 0; binding < 5; binding++)
            materialBindings[binding].Item2 = AllStages;
        materialBindings[HeightMapBinding].Item2 |= tessellationStages & ShaderStageFlags.TessellationEvaluationBit;
        materialBindings[LightmapUvsBindingSlot] = (DescriptorType.StorageBuffer, ShaderStageFlags.VertexBit);
        materialBindings[LayerDataBinding] = (DescriptorType.StorageBuffer, AllStages);
        _materialLayout = CreateSetLayout(materialBindings);
        _customParametersLayout = CreateCustomParametersLayout();
        CreateCustomPostLayout();
        _descriptorPool = CreateDescriptorPool();

        _lightImages = new LightImages(gd);
        _decalAlbedo = CreateDecalArray(Format.R8G8B8A8Srgb, "Decal albedo array");
        _decalNormals = CreateDecalArray(Format.R8G8B8A8Unorm, "Decal normal array");
        _emptyDecalBuffer = CreateDecalBuffer(16, "Empty decal buffer");
        _decalLayer = DecalLayer;
        _lights = new ClusteredLights(gd, FramesInFlight, _lightImages);
        for (var i = 0; i < FramesInFlight; i++) _frames[i] = CreateFrame(i);
        WriteSceneDepthDescriptors();
        _skinning = new SkinningPass(gd, FramesInFlight);
        _fog = CreateFog();
        CreateRenderFinishedSemaphores();

        // The flame block is the largest (mat4 + 4 vec4).
        var pushConstants = new PushConstantRange(AllStages, 0, EffectPushBytes);
        _mirrorLayout = CreateSetLayout((DescriptorType.UniformBuffer, ShaderStageFlags.FragmentBit),
            (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit));
        _gd.SetName(_mirrorLayout, "Planar reflection material layout");
        var setLayouts = stackalloc DescriptorSetLayout[] { _frameLayout, _materialLayout, _customParametersLayout, _mirrorLayout };
        var layoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 4,
            PSetLayouts = setLayouts,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &pushConstants,
        };
        _vk.CreatePipelineLayout(gd.Device, in layoutInfo, null, out _pipelineLayout)
            .ThrowOnError("vkCreatePipelineLayout");

        var mesh = new PipelineOptions(
            "mesh.vert", "mesh.frag", VertexInput.Full, RenderTarget.HdrFormat, _samples,
            CompareOp.Less, DepthWrite: true, CullModeFlags.BackBit);
        _opaquePipeline = PipelineFactory.Create(gd, _pipelineLayout, mesh);
        _meshPipelineOptions = mesh;
        _transparentOptions = mesh with { DepthWrite = false, Blend = BlendMode.Alpha, FragmentVariant = 2 };
        _debug = new DebugPipelines(gd);
        _outlineHull = PipelineFactory.Create(gd, _pipelineLayout, mesh with
        {
            VertexShader = "outline_hull.vert", FragmentShader = "outline_hull.frag",
            VertexInput = VertexInput.PositionNormalUvColor, CullMode = CullModeFlags.FrontBit,
        }, "Inverted hull outlines");
        _screenPrepass = PipelineFactory.Create(gd, _pipelineLayout, ScreenSpacePasses.PrepassOptions(mesh), "Mesh screen-space prepass");
        var skinnedPrepass = ScreenSpacePasses.PrepassOptions(mesh) with
        {
            VertexShader = "mesh_skin_motion.vert",
            VertexInput = VertexInput.FullWithPreviousPosition,
        };
        _screenSkinnedPrepass = PipelineFactory.Create(gd, _pipelineLayout, skinnedPrepass, "Skinned screen-space prepass");
        // Transparent surfaces are tested against depth but don't write it, so they never hide each other.
        _transparentPipeline = PipelineFactory.Create(gd, _pipelineLayout, _transparentOptions);
        _shadowOptions = new PipelineOptions(
            "shadow.vert", null, VertexInput.PositionOnly, ColorFormat: null, SampleCountFlags.Count1Bit,
            CompareOp.Less, DepthWrite: true, CullModeFlags.BackBit, DepthBias: true);
        _shadowPipeline = PipelineFactory.Create(gd, _pipelineLayout, _shadowOptions);
        _shadowMaskOptions = new PipelineOptions(
            "shadow_mask.vert", "shadow_mask.frag", VertexInput.PositionNormalUvColor, ColorFormat: null, SampleCountFlags.Count1Bit,
            CompareOp.Less, DepthWrite: true, CullModeFlags.BackBit, DepthBias: true);
        _shadowMaskPipeline = PipelineFactory.Create(gd, _pipelineLayout, _shadowMaskOptions);
        // The sky sits on the far plane, so it passes only where nothing was drawn.
        var skyOptions = new PipelineOptions(
            "sky.vert", "sky.frag", VertexInput.None, RenderTarget.HdrFormat, _samples, CompareOp.LessOrEqual, FragmentVariant: 0);
        _skyPipeline = PipelineFactory.Create(gd, _pipelineLayout, skyOptions);
        _viewSkyPipeline = PipelineFactory.Create(gd, _pipelineLayout, skyOptions with { FragmentVariant = 1 });
        CreateClouds();
        _particles = new ParticleRenderer(gd, _pipelineLayout, _samples, _debug, texture => CreateMaterial(texture));
        _trails = new TrailRenderer(gd, _pipelineLayout, _samples, _debug, _whiteTexture,
            () => AllocateSet(_materialLayout), ReleaseSet,
            (set, texture) => WriteImage(set, 0, texture.Sampler, texture.View));
        CreateSprites();
        _debugLines = new DebugLineRenderer(gd, _pipelineLayout, _samples);
        CreateIbl();
        CreateAtmosphere();
        _flames = new FlameRenderer(gd, _pipelineLayout, _samples, _debug);
        _worldText = new WorldTextRenderer(gd, _pipelineLayout, _samples, texture => CreateMaterial(texture));
        _terrain = new TerrainRenderer(gd, _pipelineLayout, _samples, _debug,
            () => AllocateSet(_materialLayout), ReleaseSet, (set, binding, sampler, view) => WriteImage(set, binding, sampler, view));
        _rectQuads = new RectLightQuads(gd, image =>
        {
            var material = CreateMaterial(_whiteTexture, new Vector4(0, 0, 0, 1), emissive: image);
            material.Roughness = 1f;
            material.AlphaMode = AlphaMode.Blend; // Blended surfaces cast no shadow, which suits a light's own surface.
            return material;
        });
    }

    /// <summary>Creates a material. The textures must outlive every frame drawn with it.</summary>
    /// <param name="normalMap">Tangent-space normal map, loaded with <c>srgb: false</c>.</param>
    /// <param name="metallicRoughness">glTF layout, loaded with <c>srgb: false</c>: G = roughness, B = metallic, scaled by the material's factors.</param>
    /// <param name="occlusion">Ambient occlusion in the R channel, loaded with <c>srgb: false</c>.</param>
    /// <param name="emissive">Glow colour, loaded with <c>srgb: true</c>, scaled by <see cref="Material.EmissiveColor"/>.</param>
    /// <param name="toonRamp">Optional one-row RGB ramp, sampled at mip zero with one texel per diffuse band.</param>
    public Material CreateMaterial(Texture albedo, Vector4? baseColor = null, Texture? normalMap = null,
        Texture? metallicRoughness = null, Texture? occlusion = null, Texture? emissive = null, MaterialLayerMaps? layerMaps = null,
        Texture? toonRamp = null, Texture? heightMap = null)
    {
        if (toonRamp is not null && toonRamp.Height != 1)
            throw new ArgumentException("The toon ramp must be a one-row texture.", nameof(toonRamp));
        var set = AllocateMaterialSet(albedo, normalMap, metallicRoughness, occlusion, emissive, layerMaps, toonRamp, heightMap);
        return new Material(albedo, normalMap, baseColor ?? Vector4.One, set, ReleaseSet)
        {
            ReplaceAlbedo = ReplaceMaterialAlbedo,
            LayerMaps = layerMaps, HeightMap = heightMap, ToonRamp = toonRamp, MetallicRoughnessMap = metallicRoughness, EmissiveMap = emissive,
        };
    }

    private DescriptorSet ReplaceMaterialAlbedo(DescriptorSet previous, Texture albedo)
    {
        if (!albedo.CanBind(_gd)) throw new ArgumentException("Expected a live texture from the same graphics device.", nameof(albedo));
        var set = AllocateSet(_materialLayout);
        WriteImage(set, 0, albedo.Sampler, albedo.View);
        var copies = stackalloc CopyDescriptorSet[MaterialSamplerCount - 1];
        for (uint binding = 1; binding < MaterialSamplerCount; binding++)
            copies[binding - 1] = new CopyDescriptorSet
            {
                SType = StructureType.CopyDescriptorSet,
                SrcSet = previous,
                SrcBinding = binding,
                DstSet = set,
                DstBinding = binding,
                DescriptorCount = 1,
            };
        _vk.UpdateDescriptorSets(_gd.Device, 0, null, MaterialSamplerCount - 1, copies);
        return set;
    }

    private DescriptorSet AllocateMaterialSet(Texture albedo, Texture? normalMap, Texture? metallicRoughness,
        Texture? occlusion, Texture? emissive, MaterialLayerMaps? layerMaps = null, Texture? toonRamp = null, Texture? heightMap = null)
    {
        var set = AllocateSet(_materialLayout);
        WriteImage(set, 0, albedo.Sampler, albedo.View);
        WriteImage(set, 1, (normalMap ?? _flatNormalMap).Sampler, (normalMap ?? _flatNormalMap).View);
        WriteImage(set, 2, (metallicRoughness ?? _whiteTexture).Sampler, (metallicRoughness ?? _whiteTexture).View);
        WriteImage(set, 3, (occlusion ?? _whiteTexture).Sampler, (occlusion ?? _whiteTexture).View);
        WriteImage(set, 4, (emissive ?? _whiteTexture).Sampler, (emissive ?? _whiteTexture).View);
        WriteLayerMaps(set, layerMaps);
        WriteToonRamp(set, toonRamp);
        WriteHeightMap(set, heightMap);
        return set;
    }

    /// <summary>Frees a material-layout descriptor set once the frames in flight are done with it.</summary>
    private void ReleaseSet(DescriptorSet set)
    {
        if (_disposed) return; // Destroying the pool already freed it.
        _gd.DeferDestroy(() =>
        {
            if (!_disposed) _vk.FreeDescriptorSets(_gd.Device, _descriptorPool, 1, in set);
        });
    }

    /// <summary>Records offscreen work after texture uploads and before the renderer binds its scene state.</summary>
    public event Action<CommandBuffer>? BeforeScene;

    /// <summary>The current in-flight slot. Its fence has signaled when <see cref="BeforeScene"/> runs.</summary>
    public int FrameSlot => _frameIndex;

    /// <summary>Releases view and text caches after the caller has cleared its scene.</summary>
    public void ReleaseSceneResources()
    {
        ReleaseMirrors();
        ReleaseReflectionProbes();
        ReleaseLightmaps();
        DisposeViews();
        ReleaseRayResources();
        _post.ReleaseCustomTargets();
        _worldText.Clear();
        _refractionSnapshot?.Dispose();
        _refractionSnapshot = null;
        _subsurface?.Retire();
        _subsurface = null;
        _fluidTargets?.Retire();
        _fluidTargets = null;
        ResetScreenSpaceHistory();
        _post.ReleaseLensEffects();
        ReleaseBackdrop();
        if (_screenPasses is { } screen)
        {
            _screenPasses = null;
            _gd.DeferDestroy(screen.Dispose);
        }
        Fog.ResetHistory();
        ResetCloudHistory();
        ReleaseLocalShadows();
        ReleaseProjectorShadows();
        ReleaseWeatherResources();
    }
    private float WorldTextFogDensity => _settings.WorldTextFogDensity;

    /// <summary>Draws one frame. Returns false when nothing was presented, e.g. while minimized.</summary>
    /// <param name="environment">Sky, clouds and shadow distance, usually <see cref="Scene.Lighting"/>.</param>
    /// <param name="sun">The directional light of the frame, or <see cref="DirectionalLight.None"/>.</param>
    /// <param name="rendering">The scene's image settings, usually <see cref="Scene.Rendering"/>.</param>
    public bool DrawFrame(
        Camera camera, in Lighting environment, in DirectionalLight sun, SceneRendering rendering,
        ReadOnlySpan<PointLight> pointLights, ReadOnlySpan<SpotLight> spotLights,
        ReadOnlySpan<RenderItem> items, ReadOnlySpan<ParticleEmitter> emitters = default,
        ReadOnlySpan<VolumetricFlame> flames = default, ReadOnlySpan<RectLight> rectLights = default,
        ReadOnlySpan<WorldText> worldTexts = default, ReadOnlySpan<View> views = default,
        WeatherSystem? weather = null, ReadOnlySpan<ElectricArcInstance> electricArcs = default, ReadOnlySpan<TrailEmitter> trails = default, int mirrorBudget = 3,
        ReadOnlySpan<DecalInstance> decals = default, ReadOnlySpan<ProjectorInstance> projectors = default)
    {
        UseSettings(rendering);
        _blended = PostVolumes.Blend(rendering, camera.Position);
        _meterFrame++;
        var lighting = FrameLighting.From(environment, sun);
        var size = _window.FramebufferSize;
        if (size.X == 0 || size.Y == 0) return false;
        UseTier(camera);

        _weather = weather;
        _weatherState = weather?.Current ?? default;
        PrepareWind(in environment, camera.Position);
        items = _rectQuads.Compose(items, rectLights);

        ref var frame = ref _frames[_frameIndex];
        var lap = System.Diagnostics.Stopwatch.GetTimestamp();
        _vk.WaitForFences(_gd.Device, 1, in frame.InFlight, true, ulong.MaxValue);
        lap = Timings.Lap("Wait for GPU", lap);
        _profiler.Collect(_frameIndex);
        uint imageIndex = 0;
        var acquired = _swapchain.Khr.AcquireNextImage(
            _gd.Device, _swapchain.Handle, ulong.MaxValue, frame.ImageAvailable, default, ref imageIndex);
        if (acquired == Result.ErrorOutOfDateKhr)
        {
            RecreateSwapchain();
            return false;
        }
        if (acquired != Result.SuboptimalKhr) acquired.ThrowOnError("vkAcquireNextImageKHR");
        lap = Timings.Lap("Acquire image", lap);

        BeginDecals(decals);
        _projectorCandidates.Clear();
        _projectorCandidates.AddRange(projectors);
        PrepareMirrors(items, mirrorBudget);
        PrepareReflectionProbes(camera, views);
        var useViews = !views.IsEmpty || _liveMirrors.Count != 0 || _probeFaces > 0 || camera.Flat?.Layout is { Upscale: true };
        if (useViews)
        {
            if (views.IsEmpty)
            {
                _implicitMirrorView.Camera = camera;
                PlanViews(new ReadOnlySpan<View>(in _implicitMirrorView));
            }
            else PlanViews(views);
        }
        PrepareObjectMotion(items, views);
        PointShadowFacesDrawn = SpotShadowMapsDrawn = 0;
        PlanLocalShadows(WeatherLights(pointLights, default, uint.MaxValue), spotLights, rectLights, camera.Position);
        FrameUniforms uniforms = default;
        if (!useViews)
        {
            WriteSceneDepthDescriptor(frame.DescriptorSet, _depth, _resolvedDepth);
            WriteImage(frame.DescriptorSet, 19, _fog.Sampler, _fog.View);
            var frameLighting = ApplyWeather(PrepareAtmosphere(camera, in lighting, _pictureExtent));
            var viewLights = WeatherLights(pointLights, electricArcs, uint.MaxValue);
            uniforms = BuildUniforms(camera, _pictureExtent, _frameIndex, in frameLighting, viewLights, spotLights, rectLights);
            PrepareLocalShadows(ref uniforms, frame.DescriptorSet, items, terrainVisible: true);
            SetAtmosphereUniforms(ref uniforms);
            PrepareWeather(ref uniforms, frame.DescriptorSet, camera);
            PrepareElectricity(_frameIndex, electricArcs);
            PrepareClouds(camera, in uniforms);
            var debugView = DebugViewOf(null);
            PrepareScreenSpace(camera, camera, frame.DescriptorSet, _post.Hdr,
                debugView.ShowsData() ? DebugViews.DataPicture : PostProcessing, debugView, ref uniforms);
            uniforms.ScreenSpace.W = 1f / MathF.Max(AppliedExposure(null, PostProcessing), 1e-4f);
            PrepareDdgi(frame.DescriptorSet, ref uniforms);
            uniforms.FogGrid = PrepareFog(camera, in uniforms);
            _sun = ProjectSun(in uniforms, _pictureExtent, GodRayStrength, LensFlareStrength);
            var visibleDecals = PrepareDecals(ref frame, ref uniforms, camera.Position, uint.MaxValue);
            var projectorsInView = PrepareProjectors(ref frame, ref uniforms, items, uint.MaxValue);
            UploadViewUniforms(in frame, in uniforms);
            lap = Timings.Lap("Uniforms, light clusters", lap);
            Classify(items, camera, uniforms.ViewProjection, _pictureExtent);
            PrepareParticles(_frameIndex, camera, uniforms.ViewProjection, emitters, flames);
            PrepareTrails(_frameIndex, camera, uniforms.ViewProjection, trails);
            PrepareObjects(ref frame, rayItems: UseRayGeometry ? items : default);
            PrepareSprites(_frameIndex, camera, in uniforms.ViewProjection, uint.MaxValue, debugView);
            var textDraws = _worldText.Prepare(_frameIndex, camera, uniforms.ViewProjection, _pictureExtent.Height,
                new Vector4(frameLighting.SkyHorizon, Math.Max(0, WorldTextFogDensity)), worldTexts);
            Stats = Stats with
            {
                DrawCalls = Stats.DrawCalls + textDraws, VisibleDecals = visibleDecals,
                VisibleProjectors = projectorsInView.Visible, ProjectorShadowMaps = projectorsInView.ShadowMaps,
            };
            PrepareIbl(in frameLighting);
            lap = Timings.Lap("Cull, batch, particles", lap);
            _terrain.Prepare(_frameIndex, camera.Position, new Frustum(uniforms.ViewProjection), _cascadeViews, _weatherFrustum);
            lap = Timings.Lap("Terrain prepare", lap);
        }
        else
        {
            var frameLighting = ApplyWeather(PrepareAtmosphere(camera, in lighting, _pictureExtent));
            PrepareIbl(in frameLighting);
            _skinning.Packing.Clear();
            foreach (var item in items) _skinning.Packing.Add(item);
            _skinning.Prepare(_frameIndex);
        }

        PrepareFluids();
        _vk.ResetFences(_gd.Device, 1, in frame.InFlight);
        _gd.AdvanceFrame(); // The slot's previous frame has finished; free what only it could use.
        PrepareCustomShaders();
        _vk.ResetCommandBuffer(frame.Commands, 0);
        var capture = _pendingScreenshot is null ? null : BeginCapture();
        if (!useViews) Record(in frame, imageIndex, capture, camera, items, in uniforms);
        else RecordViews(in frame, imageIndex, capture, in lighting, items, pointLights, spotLights, rectLights, emitters, flames, worldTexts, electricArcs, trails);
        lap = Timings.Lap("Record commands", lap);

        var waitStage = PipelineStageFlags.ColorAttachmentOutputBit;
        var imageAvailable = frame.ImageAvailable;
        var renderFinished = _renderFinished[imageIndex];
        var commands = frame.Commands;
        var submit = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &imageAvailable,
            PWaitDstStageMask = &waitStage,
            CommandBufferCount = 1,
            PCommandBuffers = &commands,
            SignalSemaphoreCount = 1,
            PSignalSemaphores = &renderFinished,
        };
        _vk.QueueSubmit(_gd.Queue, 1, in submit, frame.InFlight).ThrowOnError("vkQueueSubmit");
        if (capture is not null) FinishCapture(capture, in frame);
        lap = Timings.Lap("Submit", lap);

        var swapchain = _swapchain.Handle;
        var present = new PresentInfoKHR
        {
            SType = StructureType.PresentInfoKhr,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &renderFinished,
            SwapchainCount = 1,
            PSwapchains = &swapchain,
            PImageIndices = &imageIndex,
        };
        var presented = _swapchain.Khr.QueuePresent(_gd.Queue, in present);
        Timings.Lap("Present", lap);
        if (presented is Result.ErrorOutOfDateKhr or Result.SuboptimalKhr || _resized)
            RecreateSwapchain();
        else
            presented.ThrowOnError("vkQueuePresentKHR");

        _frameIndex = (_frameIndex + 1) % FramesInFlight;
        return true;
    }

    /// <summary>Sorts the frame's items into the lists each pass draws, dropping what no pass can see.</summary>
    private void Classify(ReadOnlySpan<RenderItem> items, Camera camera, Matrix4x4 viewProjection, Extent2D extent,
        Node? capturingMirror = null, bool countSceneOcclusion = true)
    {
        var cameraView = new Frustum(viewProjection);
        var cameraPosition = camera.Position;
        FindOccluded(items, camera, capturingMirror is null && camera.Projection == ProjectionMode.Perspective);
        var occlusionCulled = 0;
        var lightmaps = 0;
        Frustum? hullView = Outlines.InvertedHull ? ToonMath.HullFrustum(viewProjection, extent.Width, extent.Height) : null;
        _opaque.Clear();
        foreach (var casters in _shadowCasters) casters.Clear();
        _weatherOccluders.Clear();
        _transparent.Clear();
        _needsRefraction = _needsSubsurface = _needsSheen = false;
        var casterCount = 0;
        var sunShadows = _sunShadowChannels;
        ParallaxObjects = TessellatedObjects = 0;
        foreach (var item in items)
        {
            if (capturingMirror is not null && ReferenceEquals(item.MirrorNode, capturingMirror)) continue;
            var bounds = item.WorldBounds;
            if (item.Material is CustomMaterial custom)
                bounds = bounds with { Radius = bounds.Radius + Math.Max(0, custom.VertexBoundsPadding) };
            var relief = EffectiveDisplacement(item.Material);
            if (relief.W != 0)
                bounds = bounds with { Radius = bounds.Radius + relief.X * Math.Max(relief.Y, 1 - relief.Y) };
            var layers = item.MirrorNode is null && UsesMaterialLayers(item.Material) ? item.Material.Layers : MaterialLayers.Default;
            var refracts = layers.Refracts;
            var blended = item.MirrorNode is null && (item.Material.AlphaMode == AlphaMode.Blend || refracts);
            if (!blended && capturingMirror is null)
            {
                if (_weatherFrustum is { } weatherView && weatherView.Intersects(bounds)) _weatherOccluders.Add(item);
                var casts = false;
                for (var i = 0; i < _cascadeViews.Length; i++)
                {
                    if ((item.LightChannels & sunShadows) == 0 || !_cascadeViews[i].Intersects(bounds)) continue;
                    _shadowCasters[i].Add(item);
                    casts = true;
                }
                if (casts) casterCount++;
            }
            if (!cameraView.Intersects(bounds)
                && (hullView is not { } padded || blended || item.Outline.W == 0
                    || !padded.Intersects(bounds))) continue;
            if (item.MotionKey is Node node && _occludedNodes.Contains(node))
            {
                occlusionCulled++;
                if (countSceneOcclusion && item.BakeScene is { } scene) scene.OcclusionCulled++;
                continue;
            }
            if (item.Lightmap is not null) lightmaps++;
            if (relief.W == 3) TessellatedObjects++;
            else if (relief.W != 0) ParallaxObjects++;
            _needsRefraction |= refracts;
            _needsSheen |= layers.SheenColor != Vector3.Zero;
            _needsSubsurface |= !blended && layers.Subsurface;
            if (blended)
                _transparent.Add((Vector3.DistanceSquared(cameraPosition, bounds.Center), item));
            else
                _opaque.Add(item);
        }
        // Farthest first, so nearer transparent surfaces blend over the ones behind them.
        _transparent.Sort(static (a, b) => b.DistanceSquared.CompareTo(a.DistanceSquared));
        Stats = new RenderStats(items.Length, _opaque.Count + _transparent.Count, casterCount) { OcclusionCulled = occlusionCulled, LightmappedObjects = lightmaps };
    }

    /// <summary>
    /// Writes one <see cref="ObjectData"/> per drawn item (opaque, transparent, then each cascade's casters)
    /// and groups consecutive items with the same mesh and material into instanced batches.
    /// </summary>
    private void PrepareObjects(ref Frame frame, bool prepareSkin = true, ReadOnlySpan<RenderItem> rayItems = default)
    {
        if (prepareSkin) _skinning.Packing.Clear();
        _transparentItems.Clear();
        foreach (var (_, item) in _transparent) _transparentItems.Add(item);
        var total = _opaque.Count + _transparentItems.Count + _weatherOccluders.Count;
        foreach (var casters in _shadowCasters) total += casters.Count;
        foreach (var pass in _localShadowPasses) total += pass.Casters.Count;
        foreach (var pass in _projectorShadows) total += pass.Casters.Count;
        EnsureObjectCapacity(ref frame, total);

        var data = new Span<ObjectData>(frame.Objects.Map(), frame.ObjectCapacity);
        var next = 0;
        var drawCalls = AppendBatches(_opaque, _opaqueBatches, data, ref next)
            + AppendBatches(_transparentItems, _transparentBatches, data, ref next);
        for (var i = 0; i < _shadowCasters.Length; i++)
            drawCalls += AppendBatches(_shadowCasters[i], _shadowBatches[i], data, ref next);
        foreach (var pass in _localShadowPasses)
        {
            drawCalls += AppendBatches(pass.Casters, pass.Batches, data, ref next);
            pass.Casters.Clear();
        }
        foreach (var pass in _projectorShadows)
        {
            drawCalls += AppendBatches(pass.Casters, pass.Batches, data, ref next);
            pass.Casters.Clear();
        }
        drawCalls += AppendBatches(_weatherOccluders, _weatherBatches, data, ref next);
        if (DrawSubsurface)
            drawCalls += 2 + _opaqueBatches.Count(batch => UsesSubsurface(batch.Representative.Material));
        if (prepareSkin)
        {
            foreach (ref readonly var item in rayItems)
                if (RayGeometry.Includes(in item)) _skinning.Packing.Add(in item);
            _skinning.Prepare(_frameIndex);
        }
        Stats = Stats with { DrawCalls = drawCalls + PrepareOutlineBatches() };
    }

    private int AppendBatches(
        List<RenderItem> items, List<DrawBatch<RenderItem>> batches, Span<ObjectData> data, ref int next)
    {
        batches.Clear();
        var span = CollectionsMarshal.AsSpan(items);
        DrawBatching.Build(span, DrawBatching.SameMeshAndMaterial, batches, next);
        foreach (var item in span)
        {
            var previous = item.MotionKey is { } key && _previousModels.TryGetValue(key, out var model)
                ? model : item.Transform;
            var instance = ObjectData.From(item.Transform, previous);
            instance.NormalRow0.W = item.Lightmap is null ? 0 : 1;
            instance.NormalRow1.W = item.Layers is null ? 0 : 1;
            instance.NormalRow2.W = BitConverter.UInt32BitsToSingle(item.LightChannels);
            instance.Displacement = EffectiveDisplacement(item.Material);
            instance.Mapping = item.Mapping(Now);
            instance.Surface = SurfaceConstants.For(in item);
            instance.PreviousDisplacement = item.MotionKey is { } motionKey
                && _previousDisplacement.TryGetValue(motionKey, out var relief) && ReferenceEquals(relief.Map, item.Material.HeightMap)
                    ? relief.Parameters : instance.Displacement;
            data[next++] = instance;
            _skinning.Packing.Add(item);
        }
        return batches.Count;
    }

    /// <summary>Regrows the frame's object buffer. Safe because the frame's fence was waited on.</summary>
    private void EnsureObjectCapacity(ref Frame frame, int count)
    {
        if (count <= frame.ObjectCapacity) return;
        frame.Objects.Dispose();
        SetObjectBuffer(ref frame, Math.Max(count, frame.ObjectCapacity * 2));
    }

    private void SetObjectBuffer(ref Frame frame, int capacity)
    {
        frame.ObjectCapacity = capacity;
        frame.Objects = new GpuBuffer(_gd, (ulong)(capacity * sizeof(ObjectData)), BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
        var bufferInfo = new DescriptorBufferInfo(frame.Objects.Handle, 0, frame.Objects.Size);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = frame.DescriptorSet,
            DstBinding = 2,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &bufferInfo,
        };
        _vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
    }

    private FrameUniforms BuildUniforms(
        Camera camera, Extent2D extent, int bufferSlot, in FrameLighting lighting,
        ReadOnlySpan<PointLight> pointLights, ReadOnlySpan<SpotLight> spotLights,
        ReadOnlySpan<RectLight> rectLights, FrameUniforms? sharedShadows = null)
    {
        var sunDirection = Vector3.Normalize(lighting.SunDirection);
        var uniforms = FrameUniforms.ForCamera(camera, extent);
        uniforms.SunDirection = new Vector4(sunDirection, 0);
        uniforms.SunColor = new Vector4(lighting.SunColor, 1);
        uniforms.SkyZenith = new Vector4(lighting.SkyZenith, 1);
        uniforms.SkyHorizon = new Vector4(lighting.SkyHorizon, 1);
        uniforms.GroundColor = new Vector4(lighting.GroundColor, 1);
        uniforms.CloudShape = new Vector4(lighting.CloudCoverage, lighting.CloudDensity, lighting.CloudAltitude, lighting.CloudThickness);
        // Wrapped so float precision in the shader holds up over long sessions; clouds jump once per wrap.
        uniforms.CloudWind = new Vector4(lighting.WindVelocity, (float)(Now % 100000), lighting.CumulusClouds ? 1f : 0f);
        if (sharedShadows is { } source)
        {
            uniforms.LightViewProjection = source.LightViewProjection;
            uniforms.CascadeSplits = source.CascadeSplits;
            uniforms.CascadeTexels = source.CascadeTexels;
            uniforms.SoftShadows = source.SoftShadows;
            uniforms.ShadowTiles = source.ShadowTiles;
            uniforms.LocalShadows = source.LocalShadows;
        }
        else FillShadowUniforms(ref uniforms, camera, extent, lighting.ShadowDistance * Tier.ShadowDistance, sunDirection, _shadowMap.Extent.Width);

        var lightCount = _lights.Update(bufferSlot, camera, (float)extent.Width / extent.Height, pointLights, spotLights, rectLights, _localShadows);
        uniforms.LightGrid = new Vector4(LightClusters.TilesX, LightClusters.TilesY, LightClusters.Slices, lightCount);
        if (SupportsRayQuery && RayTracing.Shadows && sharedShadows is null)
            uniforms.RayShadowLights = SelectRayShadowLights(pointLights, spotLights, rectLights, lightCount);
        uniforms.ReflectionProbeCount.X = ReflectionProbes.Fill(camera.Position, _probeMaps.Mips, _capturingProbe, uniforms.ReflectionProbes);
        uniforms.Wind = _wind;
        uniforms.Underwater = PrepareUnderwater(camera, extent);
        uniforms.LightMasks = new(lighting.SunChannels, TerrainLayerMask, Fog.LightChannels, lighting.SunShadowChannels);
        _sunShadowChannels = lighting.SunShadowChannels;
        return uniforms;
    }

    internal static void FillShadowUniforms(ref FrameUniforms uniforms, Camera camera, Extent2D extent,
        float distance, Vector3 sunDirection, uint resolution = ShadowMapSize)
    {
        var shadowDistance = Math.Clamp(distance, camera.Near * 2, camera.Far);
        Span<float> splits = stackalloc float[ShadowCascades.Count];
        ShadowCascades.ComputeSplits(camera.Near, shadowDistance, splits);
        var aspect = (float)extent.Width / extent.Height;
        var sliceNear = camera.Near;
        for (var i = 0; i < splits.Length; i++)
        {
            var cascade = ShadowCascades.Fit(
                camera, aspect, sliceNear, splits[i], sunDirection, resolution, casterReach: shadowDistance);
            uniforms.LightViewProjection[i] = cascade.ViewProjection;
            uniforms.CascadeSplits[i] = splits[i];
            uniforms.CascadeTexels[i] = cascade.TexelSize;
            sliceNear = splits[i];
        }

    }

    private void UploadViewUniforms(in Frame frame, in FrameUniforms uniforms)
    {
        frame.Uniforms.Write(new ReadOnlySpan<FrameUniforms>(in uniforms));
        for (var i = 0; i < _cascadeViews.Length; i++) _cascadeViews[i] = new Frustum(uniforms.LightViewProjection[i]);
    }

    /// <summary>Finds the sun on screen and scales the effects down as it leaves the view.</summary>
    private static SunScreen ProjectSun(in FrameUniforms uniforms, Extent2D extent, float godRays, float lensFlare)
    {
        var physical = uniforms.PhysicalSun.W > 0;
        var towardSun = physical ? uniforms.PhysicalSun.AsVector3() : -uniforms.SunDirection.AsVector3();
        var irradianceFade = physical ? Math.Clamp(uniforms.PhysicalSunColor.AsVector3().Length(), 0, 1) : 1;
        return SunScreen.Project(uniforms.ViewProjection, towardSun, irradianceFade, (float)extent.Width / extent.Height,
            godRays, lensFlare, yUp: false);
    }

    private void Record(in Frame frame, uint imageIndex, GpuBuffer? capture, Camera camera, ReadOnlySpan<RenderItem> items,
        in FrameUniforms uniforms)
    {
        _ddgiRecorded = false;
        var cmd = frame.Commands;
        var beginInfo = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo };
        _vk.BeginCommandBuffer(cmd, in beginInfo).ThrowOnError("vkBeginCommandBuffer");
        _profiler.BeginFrame(cmd, _frameIndex);
        _terrain.RecordUploads(cmd, _frameIndex);
        _terrain.RecordGrassInteraction(cmd, _frameIndex, _motionSeconds, in _wind, _profiler);
        if (_gd.HasTextureUpdates)
        {
            var uploads = _profiler.Begin(cmd, "Texture uploads");
            _gd.RecordTextureUpdates(cmd, _frameIndex);
            _profiler.End(cmd, uploads);
        }
        _probeMaps.RecordChanges(cmd);
        BeforeScene?.Invoke(cmd);
        RecordWaterSimulation(cmd);

        RecordAtmosphere(cmd);
        var frameSet = frame.DescriptorSet;
        var refraction = PrepareRefraction(frameSet, _post.Hdr.Extent, ref _refractionSnapshot);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in frameSet, 0, null);
        var scope = _profiler.Begin(cmd, "IBL");
        RecordIbl(cmd);
        _profiler.End(cmd, scope);
        _skinning.Record(cmd, _frameIndex, _profiler);
        RecordRayGeometry(cmd, items);
        RecordDdgi(cmd, frame.DescriptorSet, _ddgi is not null);
        RecordLocalShadows(cmd);
        RecordProjectorShadows(cmd, in frame, in uniforms, terrainVisible: true);
        RecordShadowPass(cmd);
        RecordWeatherDepth(cmd);
        InitializeCloudTargets(cmd);
        _fog.Record(cmd, _frameIndex, frameSet, _profiler);
        RecordScreenSpace(cmd, frameSet, _pictureExtent, in uniforms);
        var debugView = DebugViewOf(null);
        RecordScenePass(cmd, frameSet, camera, _post.Hdr, _depth, _multisampledColor, _resolvedDepth, refraction, debugView: debugView);
        if (_screenSsr) _screenPasses!.CaptureHdr(cmd, _post.Hdr, _profiler);
        if (!debugView.ShowsData())
        {
            RecordScreenOutlines(cmd, _post.Hdr);
            RecordUnderwater(cmd, frameSet, _post.Hdr, _depth, _resolvedDepth, camera);
            RecordLensEffects(cmd, _post, PostProcessing, camera);
        }

        var colorRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
        var swapchainImage = _swapchain.Images[imageIndex];
        ImageCommands.Transition(_vk, cmd, swapchainImage, colorRange,
            ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal,
            PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.None,
            PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit);
        if (debugView.ShowsData())
            _post.Record(cmd, _swapchain.Views[imageIndex], _swapchain.Extent, 1f, 1f, 0f, DebugViews.DataPicture, default,
                metering: MeterFor(null) with { Meter = null });
        else
            _post.Record(cmd, _swapchain.Views[imageIndex], _swapchain.Extent, Exposure, _exposureMultiplier, BloomStrength,
                PostProcessing, in _sun, custom: GetCustomPostFrame(_resolvedDepth ?? _depth), lut: _blended.Lut, metering: MeterFor(null));
        FinishRecording(cmd, imageIndex, capture);
    }

    internal bool CanvasInViewOnly { get; set; }

    private void FinishRecording(CommandBuffer cmd, uint imageIndex, GpuBuffer? capture, RenderTarget? canvasTarget = null)
    {
        var swapchainImage = _swapchain.Images[imageIndex];
        var colorRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
        if (canvasTarget is not null || !CanvasInViewOnly)
        {
            var image = canvasTarget?.Image ?? swapchainImage;
            var view = canvasTarget?.View ?? _swapchain.Views[imageIndex];
            var extent = canvasTarget?.Extent ?? _swapchain.Extent;
            canvasTarget?.BeginWrite(cmd, keepContents: true);
            var backdrop = RecordBackdrop(cmd, image, extent);
            var canvasScope = _profiler.Begin(cmd, "Canvas 2D");
            Canvas?.Record(cmd, _frameIndex, image, view, extent, backdrop);
            _profiler.End(cmd, canvasScope);
            canvasTarget?.BeginRead(cmd);
        }
        if (Overlay is { } overlay)
        {
            var scope = _profiler.Begin(cmd, "ImGui");
            overlay.Record(cmd, _frameIndex, swapchainImage, _swapchain.Views[imageIndex], _swapchain.Extent);
            _profiler.End(cmd, scope);
        }
        if (capture is not null) RecordCapture(cmd, swapchainImage, capture);
        else
            ImageCommands.Transition(_vk, cmd, swapchainImage, colorRange,
                ImageLayout.ColorAttachmentOptimal, ImageLayout.PresentSrcKhr,
                PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit,
                PipelineStageFlags2.None, AccessFlags2.None);

        _profiler.EndFrame(cmd);
        _vk.EndCommandBuffer(cmd).ThrowOnError("vkEndCommandBuffer");
    }

    private void RecordShadowPass(CommandBuffer cmd, bool terrainVisible = true)
    {
        _shadowMap.BeginWrite(cmd);
        for (var cascade = 0; cascade < ShadowCascades.Count; cascade++)
        {
            var scope = _profiler.Begin(cmd, ShadowScopes[cascade]);
            BeginShadowFace(cmd, _shadowMap.LayerViews[cascade], new Rect2D(default, _shadowMap.Extent));
            DrawMeshBatches(cmd, _shadowBatches[cascade], MeshPass.Shadow, _shadowPipeline, cascade);
            DrawMeshBatches(cmd, _shadowBatches[cascade], MeshPass.ShadowMask, _shadowMaskPipeline, cascade);
            if (terrainVisible && (_sunShadowChannels & TerrainLayerMask) != 0) _terrain.RecordShadow(cmd, cascade);
            _vk.CmdEndRendering(cmd);
            _profiler.End(cmd, scope);
        }
        _shadowMap.BeginRead(cmd);
    }

    private void BeginShadowFace(CommandBuffer cmd, ImageView view, Rect2D area)
    {
        var depth = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = view,
            ImageLayout = ImageLayout.DepthAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue(depthStencil: new ClearDepthStencilValue(1f, 0)),
        };
        var renderingInfo = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = area,
            LayerCount = 1,
            PDepthAttachment = &depth,
        };
        _vk.CmdBeginRendering(cmd, in renderingInfo);
        SetViewport(cmd, area);
    }

    private void RecordScenePass(CommandBuffer cmd, DescriptorSet frameSet, Camera camera,
        RenderTarget hdr, RenderTarget depthTarget, RenderTarget? multisampledColor, RenderTarget? depthResolve, RenderTarget? refraction,
        bool terrainVisible = true, bool mainView = true, ViewTargets? viewTargets = null, bool reflection = false, bool showDebugLines = true,
        bool drawFluids = true, DebugView debugView = DebugView.Lit)
    {
        var data = debugView.ShowsData();
        // The edges are drawn over the lit surfaces at the end, and the motion vectors come from the prepass.
        _debug.View = debugView == DebugView.LitWireframe ? DebugView.Lit : debugView;
        var drawSurfaces = debugView != DebugView.MotionVectors;
        if (drawSurfaces) _lights2D.RecordShadows(cmd, _profiler);
        var scope = _profiler.Begin(cmd, (Stats.VisibleProjectors > 0, Stats.VisibleDecals > 0) switch
        {
            (true, true) => "Opaque with decals and projectors",
            (true, false) => "Opaque with projectors",
            (false, true) => "Opaque with decals",
            _ => HasDisplacedObjects ? "Opaque with displacement" : "Opaque",
        });
        var drawClouds = mainView && _drawClouds && !data;
        var drawSubsurface = !reflection && DrawSubsurface && _debug.View == DebugView.Lit;
        var drawEffects = (!data || debugView == DebugView.Overdraw)
            && (Stats.Particles > 0 || Stats.TrailDraws > 0 || _flames.HasInstances || HasWeatherEffects);
        var finalDepth = !reflection && (CustomPostPassCount > 0 || _underwater.Body is not null) && !data;
        var storeDepth = drawEffects || finalDepth;
        var water = !reflection && _water is { Active: true } activeWater ? activeWater : null;
        var fluids = !reflection && drawFluids && !data && _fluids is { Active: true } activeFluids ? activeFluids : null;
        var opaque = water is not null || fluids is not null ? OpaqueInputs : null;
        var sceneColor = multisampledColor ?? hdr;
        sceneColor.BeginWrite(cmd);
        depthTarget.BeginWrite(cmd);

        var color = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = sceneColor.MipView(0),
            ImageLayout = ImageLayout.ColorAttachmentOptimal,
            LoadOp = AttachmentLoadOp.DontCare, // The sky covers every pixel the scene leaves.
            StoreOp = AttachmentStoreOp.Store,
        };
        if (data)
        {
            color.LoadOp = AttachmentLoadOp.Clear;
            color.ClearValue = new ClearValue(debugView == DebugView.Overdraw ? Black : DataBackground);
        }
        if (!drawEffects) SetSceneColorResolve(cmd, hdr, multisampledColor, ref color);
        var depth = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = depthTarget.View,
            ImageLayout = ImageLayout.DepthAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = storeDepth ? AttachmentStoreOp.Store : AttachmentStoreOp.DontCare,
            ClearValue = new ClearValue(depthStencil: new ClearDepthStencilValue(1f, 0)),
        };
        // A post pass samples the final depth, including water. Resolve it in the last depth-writing pass.
        var snapshotOpaque = opaque is not null || refraction is not null;
        var splitOpaque = drawClouds || snapshotOpaque || drawSubsurface;
        var resolveInitialDepth = finalDepth ? !splitOpaque : drawEffects;
        if (resolveInitialDepth) SetSceneDepthResolve(cmd, depthResolve, ref depth);
        var renderingInfo = new RenderingInfo
        {
            SType = StructureType.RenderingInfo,
            RenderArea = new Rect2D(new Offset2D(0, 0), hdr.Extent),
            LayerCount = 1,
            ColorAttachmentCount = 1,
            PColorAttachments = &color,
            PDepthAttachment = &depth,
        };
        var finalColor = color;
        if (splitOpaque)
        {
            // Preserve the opaque scene while the cloud passes sample its depth. Resolve after the sky and transparents.
            color.ResolveMode = ResolveModeFlags.None;
            color.StoreOp = AttachmentStoreOp.Store;
            depth.StoreOp = AttachmentStoreOp.Store;
        }
        _vk.CmdBeginRendering(cmd, in renderingInfo);
        SetViewport(cmd, hdr.Extent);

        if (drawSurfaces) DrawSurfaceBatches(cmd, _opaqueBatches, transparent: false);
        _profiler.End(cmd, scope);

        if (terrainVisible && drawSurfaces) _terrain.Record(cmd, _profiler);
        if (!data) RecordOutlineHulls(cmd);

        if (splitOpaque)
        {
            _vk.CmdEndRendering(cmd);
            if (drawSubsurface)
            {
                ref var sss = ref (viewTargets is null ? ref _subsurface : ref viewTargets.Subsurface);
                PrepareSubsurface(hdr.Extent, ref sss);
                RecordSubsurface(cmd, frameSet, camera, sceneColor, depthTarget, sss!);
            }
            if (drawClouds) RecordClouds(cmd);
            (multisampledColor ?? hdr).BeginWrite(cmd, keepContents: true);
            depthTarget.BeginWrite(cmd, keepContents: true);
            color = finalColor;
            color.LoadOp = AttachmentLoadOp.Load;
            depth.LoadOp = AttachmentLoadOp.Load;
            depth.StoreOp = storeDepth ? AttachmentStoreOp.Store : AttachmentStoreOp.DontCare;
            depth.ResolveMode = ResolveModeFlags.None;
            depth.ResolveImageView = default;
            depth.ResolveImageLayout = ImageLayout.Undefined;
            if (finalDepth && !snapshotOpaque) SetSceneDepthResolve(cmd, depthResolve, ref depth);
            if (opaque is not null)
                opaque.BeginOpaque(cmd, hdr.Extent, ref color, ref depth);
            else if (refraction is not null)
            {
                if (multisampledColor is not null)
                    SetSceneColorResolve(cmd, refraction, multisampledColor, ref color);
                color.StoreOp = AttachmentStoreOp.Store;
                depth.StoreOp = AttachmentStoreOp.Store;
            }
            _vk.CmdBeginRendering(cmd, in renderingInfo);
            SetViewport(cmd, hdr.Extent);
        }

        if (!data)
        {
            scope = _profiler.Begin(cmd, "Sky composite");
            DrawSky(cmd, filteredClouds: mainView);
            _profiler.End(cmd, scope);
        }

        if (snapshotOpaque)
        {
            scope = _profiler.Begin(cmd, water is not null ? "Water, opaque inputs"
                : opaque is not null ? "Opaque scene inputs" : "Opaque refraction snapshot");
            _vk.CmdEndRendering(cmd);
            if (opaque is not null)
                opaque.Read(cmd, hdr, depthTarget, multisampledColor);
            else
            {
                if (multisampledColor is null) hdr.CopyTo(cmd, refraction!);
                refraction!.BeginRead(cmd);
                sceneColor.BeginWrite(cmd, keepContents: true);
                depthTarget.BeginWrite(cmd, keepContents: true);
            }
            color = finalColor;
            depth.StoreOp = storeDepth ? AttachmentStoreOp.Store : AttachmentStoreOp.DontCare;
            depth.ResolveMode = ResolveModeFlags.None;
            depth.ResolveImageView = default;
            depth.ResolveImageLayout = ImageLayout.Undefined;
            color.LoadOp = depth.LoadOp = AttachmentLoadOp.Load;
            if (finalDepth) SetSceneDepthResolve(cmd, depthResolve, ref depth);
            ref var fluidTargets = ref (viewTargets is null ? ref _fluidTargets : ref viewTargets.Fluid);
            if (fluids is not null)
            {
                _profiler.End(cmd, scope);
                fluids.PrepareTargets(hdr.Extent, ref fluidTargets);
                fluids.RecordSurface(cmd, frameSet, opaque!.Set, camera, fluidTargets!, _profiler);
                scope = _profiler.Begin(cmd, water is not null ? "Water surfaces, liquid composite" : "Liquid composite");
            }
            _vk.CmdBeginRendering(cmd, in renderingInfo);
            SetViewport(cmd, hdr.Extent);
            if (opaque is not null && drawSurfaces) water?.RecordSurfaces(cmd, frameSet, opaque.Set, camera, _underwater);
            if (fluids is not null) fluids.RecordComposite(cmd, frameSet, opaque!.Set, camera, fluidTargets!);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in frameSet, 0, null);
            _profiler.End(cmd, scope);
        }

        scope = _profiler.Begin(cmd, "Transparent");
        if (drawSurfaces) DrawSurfaceBatches(cmd, _transparentBatches, transparent: true);
        _profiler.End(cmd, scope);
        if (drawSurfaces) RecordSprites(cmd);
        if (debugView == DebugView.LitWireframe) RecordEdges(cmd, terrainVisible);

        var drawText = !data || debugView == DebugView.Unlit;
        if (!drawEffects)
        {
            if (showDebugLines) _debugLines.Record(cmd);
            RecordProbeDebug(cmd, frameSet);
            if (drawText) _worldText.Record(cmd);
            if (showDebugLines) RecordDebugOverlay(cmd);
        }
        _vk.CmdEndRendering(cmd);
        if (!drawSurfaces) _screenPasses!.RecordMotionPicture(cmd, hdr);
        if (!drawEffects) return;

        // Store and reload the scene attachments across the barrier. Depth writes stay disabled
        // in this pass, so 1x MSAA can sample the same read-only depth used for testing.
        sceneColor.BeginWrite(cmd, keepContents: true);
        depthTarget.BeginDepthTests(cmd, resolved: depthResolve is not null);
        depthResolve?.BeginRead(cmd);
        color.LoadOp = AttachmentLoadOp.Load;
        SetSceneColorResolve(cmd, hdr, multisampledColor, ref color);
        depth.LoadOp = AttachmentLoadOp.Load;
        depth.StoreOp = AttachmentStoreOp.None;
        depth.ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal;
        depth.ResolveMode = ResolveModeFlags.None;
        depth.ResolveImageView = default;
        depth.ResolveImageLayout = ImageLayout.Undefined;
        _vk.CmdBeginRendering(cmd, in renderingInfo);

        scope = _profiler.Begin(cmd, "Flames");
        RecordFlames(cmd);
        _profiler.End(cmd, scope);
        RecordWeatherEffects(cmd);
        if (Stats.TrailDraws > 0)
        {
            scope = _profiler.Begin(cmd, "Trail ribbons");
            _trails.Record(cmd);
            _profiler.End(cmd, scope);
        }
        scope = _profiler.Begin(cmd, "Particles, world text, MSAA resolve");
        RecordParticles(cmd);
        if (showDebugLines) _debugLines.Record(cmd);
        RecordProbeDebug(cmd, frameSet);
        if (drawText) _worldText.Record(cmd);
        if (showDebugLines) RecordDebugOverlay(cmd);
        _vk.CmdEndRendering(cmd);
        _profiler.End(cmd, scope);
    }

    private void RecordDebugOverlay(CommandBuffer cmd)
    {
        if (!_debugLines.HasOverlay) return;
        var scope = _profiler.Begin(cmd, "Debug overlay");
        _debugLines.RecordOverlay(cmd);
        _profiler.End(cmd, scope);
    }

    private void SetSceneColorResolve(CommandBuffer cmd, RenderTarget hdr, RenderTarget? multisampledColor, ref RenderingAttachmentInfo color)
    {
        if (multisampledColor is null) return;
        hdr.BeginWrite(cmd);
        color.StoreOp = AttachmentStoreOp.DontCare;
        color.ResolveMode = ResolveModeFlags.AverageBit;
        color.ResolveImageView = hdr.MipView(0);
        color.ResolveImageLayout = ImageLayout.ColorAttachmentOptimal;
    }

    private static void SetSceneDepthResolve(CommandBuffer cmd, RenderTarget? resolvedDepth, ref RenderingAttachmentInfo depth)
    {
        if (resolvedDepth is null) return;
        resolvedDepth.BeginWrite(cmd);
        depth.ResolveMode = ResolveModeFlags.SampleZeroBit;
        depth.ResolveImageView = resolvedDepth.View;
        depth.ResolveImageLayout = ImageLayout.DepthAttachmentOptimal;
    }

    private void PrepareParticles(
        int bufferSlot, Camera camera, in Matrix4x4 viewProjection,
        ReadOnlySpan<ParticleEmitter> emitters, ReadOnlySpan<VolumetricFlame> flames)
    {
        _flames.Prepare(camera, in viewProjection, flames);
        if (bufferSlot == _frameIndex) _debugLines.Prepare(_frameIndex, in viewProjection);
        else _debugLines.SetView(in viewProjection);
        var count = _particles.Prepare(bufferSlot, camera, in viewProjection, emitters);
        var perEmitter = emitters.IsEmpty ? [] : new int[emitters.Length];
        var live = 0;
        for (var i = 0; i < emitters.Length; i++)
        {
            perEmitter[i] = emitters[i].Count;
            live += perEmitter[i];
        }
        Stats = Stats with { Particles = count, LiveParticles = live, ParticlesPerEmitter = perEmitter };
    }

    private void PrepareTrails(int slot, Camera camera, in Matrix4x4 viewProjection, ReadOnlySpan<TrailEmitter> trails)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        var (vertices, draws) = _trails.Prepare(slot, camera, in viewProjection, trails);
        Stats = Stats with { TrailVertices = vertices, TrailDraws = draws };
        if (!trails.IsEmpty) Timings.Lap("Prepare trail ribbons", start);
    }

    /// <summary>Drawn before the particles, so smoke blends over the fire.</summary>
    private void RecordFlames(CommandBuffer cmd) => _flames.Record(cmd);

    /// <summary>Particles blend over the sky and flames.</summary>
    private void RecordParticles(CommandBuffer cmd) => _particles.Record(cmd);

    private void DrawBatch(CommandBuffer cmd, in DrawBatch<RenderItem> batch, bool bindMaterial, ref Material? boundMaterial, ref Mesh? boundMesh, int cascade = 0, bool layered = false,
        MirrorPlane? mirror = null)
    {
        var item = batch.Representative;
        var material = item.Material;
        var overrideSet = item.Layers?.Set ?? item.Lightmap?.Set ?? item.Textures?.Set;
        if (bindMaterial && item.Parameters is { } parameters)
        {
            var set = ParameterSet(parameters);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 2, 1, in set, 0, null);
        }
        if (bindMaterial && (overrideSet is not null || !ReferenceEquals(material, boundMaterial)))
        {
            boundMaterial = overrideSet is null ? material : null;
            var materialSet = overrideSet ?? (material.ViewImage is { } view ? ViewMaterialSet(view) : material.DescriptorSet);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 1, 1, in materialSet, 0, null);
        }
        if (item.Skin is not null || !ReferenceEquals(item.Mesh, boundMesh))
        {
            var (vertexBuffer, offset) = item.Skin is null
                ? (item.Mesh.VertexBufferFor(_frameIndex).Handle, 0ul)
                : _skinning.Vertices(_frameIndex, in item);
            _vk.CmdBindVertexBuffers(cmd, 0, 1, in vertexBuffer, in offset);
            _vk.CmdBindIndexBuffer(cmd, item.Mesh.IndexBufferFor(_frameIndex).Handle, 0, IndexType.Uint32);
            boundMesh = item.Skin is null ? item.Mesh : null;
        }

        var constants = new ObjectConstants
        {
            Values = SurfaceConstants.For(in item),
            ShadowCascade = cascade,
            Features = item.NormalMap?.IsBc5 == true ? 512u : 0u,
            ReceiverMask = item.LayerMask,
            Toon = item.Toon,
            Outline = item.Outline,
        };
        var size = ToonObjectPushBytes;
        if (layered)
        {
            FillLayerConstants(material, ref constants);
            constants.LayeredReceiverMask = item.LayerMask;
            size = (uint)sizeof(ObjectConstants);
        }
        if (material.AlphaMode == AlphaMode.Blend || layered && material.Layers.Refracts)
            constants.Features |= 2048u; // Skip decals on blended and refractive surfaces.
        if (mirror is not null)
        {
            constants.MirrorTint = new Vector4(mirror.Tint, Math.Clamp(mirror.Reflectivity, 0, 1));
            constants.MirrorFallback = new Vector4(mirror.FallbackColor, Math.Clamp(mirror.Distortion, 0, 0.25f));
            constants.Outline.W = Math.Clamp(mirror.Roughness, 0, 1);
            size = (uint)sizeof(ObjectConstants);
        }
        _vk.CmdPushConstants(cmd, _pipelineLayout, AllStages, 0, size, &constants);
        _vk.CmdDrawIndexed(cmd, item.Mesh.IndexCount, (uint)batch.InstanceCount, 0, 0, (uint)batch.FirstInstance);
    }

    private void SetViewport(CommandBuffer cmd, Extent2D extent) => SetViewport(cmd, new Rect2D(default, extent));

    private void SetViewport(CommandBuffer cmd, Rect2D area)
    {
        var viewport = new Viewport(area.Offset.X, area.Offset.Y, area.Extent.Width, area.Extent.Height, 0, 1);
        _vk.CmdSetViewport(cmd, 0, 1, in viewport);
        _vk.CmdSetScissor(cmd, 0, 1, in area);
    }

    private Frame CreateFrame(int index)
    {
        var frame = new Frame();
        var allocInfo = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = _commandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1,
        };
        _vk.AllocateCommandBuffers(_gd.Device, in allocInfo, out frame.Commands)
            .ThrowOnError("vkAllocateCommandBuffers");
        frame.ImageAvailable = CreateSemaphore();

        var fenceInfo = new FenceCreateInfo
        {
            SType = StructureType.FenceCreateInfo,
            Flags = FenceCreateFlags.SignaledBit,
        };
        _vk.CreateFence(_gd.Device, in fenceInfo, null, out frame.InFlight).ThrowOnError("vkCreateFence");

        CreateViewFrame(ref frame, index, _descriptorPool);
        return frame;
    }

    private void CreateViewFrame(ref Frame frame, int index, DescriptorPool pool)
    {
        _lights.EnsureSlot(index);
        frame.Uniforms = new GpuBuffer(_gd, (ulong)sizeof(FrameUniforms), BufferUsageFlags.UniformBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"View uniform slot {index}");
        frame.DescriptorSet = AllocateSet(_frameLayout, pool);
        _gd.SetName(frame.DescriptorSet, $"View descriptor slot {index}");
        var bufferInfo = new DescriptorBufferInfo(frame.Uniforms.Handle, 0, (ulong)sizeof(FrameUniforms));
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = frame.DescriptorSet,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.UniformBuffer,
            PBufferInfo = &bufferInfo,
        };
        _vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
        WriteImage(frame.DescriptorSet, 1, _shadowSampler, _shadowMap.View);
        SetObjectBuffer(ref frame, 1024);
        var (lights, ranges, indices) = _lights.Buffers(index);
        WriteStorageBuffer(frame.DescriptorSet, 3, lights);
        WriteStorageBuffer(frame.DescriptorSet, 4, ranges);
        WriteStorageBuffer(frame.DescriptorSet, 5, indices);
        WriteImage(frame.DescriptorSet, 10, _lightImages.Sampler, _lightImages.ImagesView);
        WriteImage(frame.DescriptorSet, 11, _lightImages.Sampler, _lightImages.CubesView);
        WriteImage(frame.DescriptorSet, 12, _lightImages.LtcSampler, _lightImages.LtcView);
        BindDecalDescriptors(frame.DescriptorSet);
        BindProjectorFallbacks(frame.DescriptorSet);
    }

    private void WriteStorageBuffer(DescriptorSet set, uint binding, GpuBuffer buffer)
    {
        var bufferInfo = new DescriptorBufferInfo(buffer.Handle, 0, buffer.Size);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = binding,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.StorageBuffer,
            PBufferInfo = &bufferInfo,
        };
        _vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
    }

    private void WriteImage(DescriptorSet set, uint binding, Sampler sampler, ImageView view,
        ImageLayout layout = ImageLayout.ShaderReadOnlyOptimal)
    {
        var imageInfo = new DescriptorImageInfo(sampler, view, layout);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set,
            DstBinding = binding,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            PImageInfo = &imageInfo,
        };
        _vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
    }

    private Sampler CreateSceneDepthSampler()
    {
        var info = new SamplerCreateInfo { SType = StructureType.SamplerCreateInfo };
        _vk.CreateSampler(_gd.Device, in info, null, out var sampler).ThrowOnError("vkCreateSampler");
        _gd.SetName(sampler, "Scene depth sampler");
        return sampler;
    }

    private void WriteSceneDepthDescriptors()
    {
        foreach (var frame in _frames) WriteSceneDepthDescriptor(frame.DescriptorSet, _depth, _resolvedDepth);
    }

    private void WriteSceneDepthDescriptor(DescriptorSet set, RenderTarget depth, RenderTarget? resolvedDepth)
    {
        var layout = resolvedDepth is null ? ImageLayout.DepthStencilReadOnlyOptimal : ImageLayout.ShaderReadOnlyOptimal;
        WriteImage(set, 13, _sceneDepthSampler, (resolvedDepth ?? depth).View, layout);
    }

    /// <summary>Comparison sampler: each lookup returns the filtered result of a depth test.</summary>
    private Sampler CreateShadowSampler()
    {
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.ClampToBorder,
            AddressModeV = SamplerAddressMode.ClampToBorder,
            AddressModeW = SamplerAddressMode.ClampToBorder,
            BorderColor = BorderColor.FloatOpaqueWhite, // Outside the map counts as lit.
            CompareEnable = true,
            CompareOp = CompareOp.LessOrEqual,
        };
        _vk.CreateSampler(_gd.Device, in info, null, out var sampler).ThrowOnError("vkCreateSampler");
        return sampler;
    }

    private DescriptorSetLayout CreateSetLayout(params ReadOnlySpan<(DescriptorType Type, ShaderStageFlags Stages)> bindings)
    {
        var vkBindings = stackalloc DescriptorSetLayoutBinding[bindings.Length];
        for (var i = 0; i < bindings.Length; i++)
        {
            vkBindings[i] = new DescriptorSetLayoutBinding
            {
                Binding = (uint)i,
                DescriptorType = bindings[i].Type,
                DescriptorCount = 1,
                StageFlags = bindings[i].Stages,
            };
        }
        var info = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = (uint)bindings.Length,
            PBindings = vkBindings,
        };
        _vk.CreateDescriptorSetLayout(_gd.Device, in info, null, out var layout)
            .ThrowOnError("vkCreateDescriptorSetLayout");
        return layout;
    }

    private DescriptorPool CreateDescriptorPool()
    {
        var sizes = stackalloc DescriptorPoolSize[]
        {
            new(DescriptorType.UniformBuffer, FramesInFlight),
            new(DescriptorType.StorageBuffer, FramesInFlight * 7 + (MaxMaterials + 2) * 2), // Frame storage, lightmap coordinates and dynamic layer data.
            new(DescriptorType.CombinedImageSampler, FramesInFlight * (30 + MaxVisibleProjectors) + (MaxMaterials + 2) * (MaterialSamplerCount + LayerSamplerCount)),
        };
        var info = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            Flags = DescriptorPoolCreateFlags.FreeDescriptorSetBit, // Materials give their sets back when disposed.
            MaxSets = FramesInFlight + MaxMaterials + 2,
            PoolSizeCount = 3,
            PPoolSizes = sizes,
        };
        _vk.CreateDescriptorPool(_gd.Device, in info, null, out var pool).ThrowOnError("vkCreateDescriptorPool");
        return pool;
    }

    private DescriptorSet AllocateSet(DescriptorSetLayout layout, DescriptorPool pool = default)
    {
        var info = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = pool.Handle == 0 ? _descriptorPool : pool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout,
        };
        _vk.AllocateDescriptorSets(_gd.Device, in info, out var set).ThrowOnError("vkAllocateDescriptorSets");
        if (layout.Handle == _materialLayout.Handle)
        {
            WriteLightmapDescriptors(set, _whiteTexture, _emptyLightmapUvs);
            WriteLayerDescriptors(set, null);
        }
        return set;
    }

    [MemberNotNull(nameof(_depth))]
    private void CreateRenderTargets()
    {
        _depth = RenderTarget.Depth(_gd, _pictureExtent, _samples);
        _resolvedDepth = _samples == SampleCountFlags.Count1Bit ? null : RenderTarget.DepthResolve(_gd, _pictureExtent);
        _multisampledColor = _samples == SampleCountFlags.Count1Bit
            ? null
            : RenderTarget.MultisampledColor(_gd, _pictureExtent, RenderTarget.HdrFormat, _samples);
    }

    private void DestroyRenderTargets()
    {
        _depth.Dispose();
        _resolvedDepth?.Dispose();
        _multisampledColor?.Dispose();
    }

    private void RecreateSwapchain()
    {
        _resized = false;
        var size = _window.FramebufferSize;
        if (size.X == 0 || size.Y == 0) return;

        _swapchain.Recreate(size);
        // The next frame draws the picture at the size its tier asks for.
        _pictureExtent = _swapchain.Extent;
        ResizePicture();
        ReleaseBackdrop();
        DestroyRenderFinishedSemaphores();
        CreateRenderFinishedSemaphores();
    }

    private Semaphore CreateSemaphore()
    {
        var info = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };
        _vk.CreateSemaphore(_gd.Device, in info, null, out var semaphore).ThrowOnError("vkCreateSemaphore");
        return semaphore;
    }

    private void CreateRenderFinishedSemaphores()
    {
        _renderFinished = new Semaphore[_swapchain.Images.Length];
        for (var i = 0; i < _renderFinished.Length; i++) _renderFinished[i] = CreateSemaphore();
    }

    private void DestroyRenderFinishedSemaphores()
    {
        foreach (var semaphore in _renderFinished) _vk.DestroySemaphore(_gd.Device, semaphore, null);
        _renderFinished = [];
    }

    public void Dispose()
    {
        _disposed = true;
        _vk.DeviceWaitIdle(_gd.Device);
        DisposeCustomShaders();
        _screenPasses?.Dispose();
        ReleaseBackdrop();
        _vk.DestroyPipeline(_gd.Device, _screenPrepass, null);
        _vk.DestroyPipeline(_gd.Device, _outlineHull, null);
        _vk.DestroyPipeline(_gd.Device, _screenSkinnedPrepass, null);
        DisposeViews();
        foreach (var pipeline in _displacementPipelines.Values) _vk.DestroyPipeline(_gd.Device, pipeline, null);
        DisposeMirrorRendering();
        foreach (var pipeline in _layerPipelines.Values) _vk.DestroyPipeline(_gd.Device, pipeline, null);
        _refractionSnapshot?.Dispose();
        DisposeSubsurface();
        _debug.Dispose();
        _vk.DestroyPipeline(_gd.Device, _opaquePipeline, null);
        _vk.DestroyPipeline(_gd.Device, _transparentPipeline, null);
        _vk.DestroyPipeline(_gd.Device, _shadowPipeline, null);
        _vk.DestroyPipeline(_gd.Device, _shadowMaskPipeline, null);
        _vk.DestroyPipeline(_gd.Device, _skyPipeline, null);
        _vk.DestroyPipeline(_gd.Device, _viewSkyPipeline, null);
        DisposeClouds();
        _particles.Dispose();
        _trails.Dispose();
        _sprites.Dispose();
        _lights2D.Dispose();
        DisposeWeather();
        _debugLines.Dispose();
        _skinning.Dispose();
        ReleaseRayResources();
        if (_probeDebugPipeline.Handle != 0) _vk.DestroyPipeline(_gd.Device, _probeDebugPipeline, null);
        _fog.Dispose();
        _water?.Dispose();
        _fluids?.Dispose();
        _fluidTargets?.Retire();
        _opaqueInputs?.Dispose();
        _profiler.Dispose();
        DisposeIbl();
        _atmosphere.Dispose();
        _flames.Dispose();
        _worldText.Dispose();
        _terrain.Dispose();
        _vk.DestroyPipelineLayout(_gd.Device, _pipelineLayout, null);
        _vk.DestroyDescriptorPool(_gd.Device, _descriptorPool, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _frameLayout, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _materialLayout, null);
        DestroyRenderFinishedSemaphores();
        foreach (var frame in _frames)
        {
            _vk.DestroySemaphore(_gd.Device, frame.ImageAvailable, null);
            _vk.DestroyFence(_gd.Device, frame.InFlight, null);
            frame.Uniforms.Dispose();
            frame.Objects.Dispose();
            frame.Decals?.Dispose();
            frame.DecalTiles?.Dispose();
            frame.ProjectorAtlas?.Dispose();
        }
        _vk.DestroyCommandPool(_gd.Device, _commandPool, null);
        _vk.DestroySampler(_gd.Device, _shadowSampler, null);
        _vk.DestroySampler(_gd.Device, _sceneDepthSampler, null);
        _shadowMap.Dispose();
        ReleaseLocalShadows();
        _flatNormalMap.Dispose();
        ReleaseLightmaps();
        _emptyLightmapUvs.Dispose();
        ReleaseLayerSurfaces();
        foreach (var mesh in _hostedMeshes) mesh.ReleaseCopies();
        _emptyLayerData.Dispose();
        _whiteTexture.Dispose();
        _lights.Dispose();
        _decalAlbedo.Dispose();
        _decalNormals.Dispose();
        _emptyDecalBuffer.Dispose();
        _lightImages.Dispose();
        _rectQuads.Dispose();
        _post.Dispose();
        DestroyRenderTargets();
        _swapchain.Dispose();
    }
}
