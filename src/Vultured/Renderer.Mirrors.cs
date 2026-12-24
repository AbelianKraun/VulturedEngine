using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private sealed class MirrorCapture
    {
        public RenderTarget? Color, Depth, ResolvedDepth, Msaa, Refraction;
        public VolumetricFogPass? Fog;
        public int FogSlot;
        public readonly MirrorBinding?[] Bindings = new MirrorBinding?[FramesInFlight];
        public Matrix4x4 Projection;
        public ulong Generation;
        public Extent2D Extent;
        public ulong NextFrame;

        public void RetireTargets()
        {
            Color?.Dispose();
            Depth?.Dispose();
            ResolvedDepth?.Dispose();
            Msaa?.Dispose();
            Refraction?.Dispose();
            Color = Depth = ResolvedDepth = Msaa = Refraction = null;
        }

        public void Retire()
        {
            RetireTargets();
            Fog?.Retire();
            foreach (var binding in Bindings) binding?.Dispose();
        }
    }

    private sealed class MirrorBinding(Renderer renderer, DescriptorPool pool, DescriptorSet set, GpuBuffer projection)
        : IDisposable
    {
        public DescriptorSet Set { get; } = set;
        private ulong _generation;

        public void Update(MirrorCapture capture)
        {
            if (_generation == capture.Generation) return;
            projection.Write(new ReadOnlySpan<Matrix4x4>(in capture.Projection));
            renderer.WriteImage(Set, 1, renderer._mirrorSampler, capture.Color!.View);
            _generation = capture.Generation;
        }

        public void Dispose()
        {
            renderer._gd.DeferDestroy(() => renderer._vk.DestroyDescriptorPool(renderer._gd.Device, pool, null));
            projection.Dispose();
        }
    }

    private readonly record struct MirrorPlan(Node Node, MirrorCapture Capture, Camera Camera,
        Matrix4x4 Projection, Vector4 ClipPlane, Vector4 LinearDepth, Extent2D Extent);

    private readonly DescriptorSetLayout _mirrorLayout;
    private readonly View _implicitMirrorView = new(new Camera());
    private readonly Dictionary<Node, MirrorCapture> _mirrors = [];
    private readonly HashSet<Node> _liveMirrors = [];
    private readonly HashSet<Node> _visibleMirrors = [];
    private readonly List<MirrorPlan> _mirrorPlans = [];
    private readonly List<PlanarReflection.Candidate> _mirrorCandidates = [];
    private readonly List<Node> _retiredMirrors = [];
    private MirrorBinding? _mirrorFallback;
    private Sampler _mirrorSampler;
    private bool _mirrorMipmaps, _sampleMirrors;
    private Pipeline _mirrorPipeline;
    private int _mirrorBudget;
    private ulong _mirrorFrame;

    public int VisibleMirrors => _visibleMirrors.Count;
    public int UpdatedMirrors { get; private set; }

    private void PrepareMirrors(ReadOnlySpan<RenderItem> items, int budget)
    {
        ++_mirrorFrame;
        _mirrorBudget = Math.Max(0, budget);
        UpdatedMirrors = 0;
        _visibleMirrors.Clear();
        _liveMirrors.Clear();
        _mirrorPlans.Clear();
        _mirrorCandidates.Clear();
        foreach (var item in items)
            if (item.MirrorNode is { } node) _liveMirrors.Add(node);
        _retiredMirrors.Clear();
        foreach (var (node, capture) in _mirrors)
        {
            if (_liveMirrors.Contains(node)) continue;
            capture.Retire();
            _retiredMirrors.Add(node);
        }
        foreach (var node in _retiredMirrors) _mirrors.Remove(node);
    }

    private void PlanMirrors(Camera source, Extent2D extent, ReadOnlySpan<RenderItem> items)
    {
        var sourceProjection = source.ViewProjection((float)extent.Width / extent.Height);
        foreach (var item in items)
        {
            if (item.MirrorNode is not { Mirror: { } settings } node ||
                !PlanarReflection.TryPlane(item.Transform, out var plane)) continue;
            var facing = source.Projection == ProjectionMode.Orthographic
                ? Vector3.Dot(-source.Forward, plane.Normal) : Plane.DotCoordinate(plane, source.Position);
            if (facing <= 0.002f) continue;
            var area = PlanarReflection.ScreenArea(item.Mesh.LocalBox, item.Transform * sourceProjection);
            if (!(area > 0)) continue;
            _visibleMirrors.Add(node);
            if (!_mirrors.TryGetValue(node, out var capture))
                _mirrors.Add(node, capture = new MirrorCapture());
            var scale = float.IsFinite(settings.ResolutionScale) ? Math.Clamp(settings.ResolutionScale, 0.125f, 1) : 0.5f;
            scale *= Tier.MirrorResolution;
            var size = new Extent2D(Math.Max(1, (uint)MathF.Round(extent.Width * scale)),
                Math.Max(1, (uint)MathF.Round(extent.Height * scale)));
            var camera = PlanarReflection.Reflect(source, plane);
            var projection = camera.ProjectionMatrix((float)size.Width / size.Height);
            plane.D -= 0.002f;
            if (!PlanarReflection.TryOblique(projection, Plane.Transform(plane, camera.ViewMatrix), out var oblique)) continue;
            if (!Matrix4x4.Invert(oblique, out var inverse)) continue;
            // After unprojection, perspective depth is 1/w. Orthographic depth is -z.
            var linearDepth = camera.Projection == ProjectionMode.Perspective
                ? new Vector4(inverse.M14, inverse.M24, inverse.M34, inverse.M44)
                : -new Vector4(inverse.M13, inverse.M23, inverse.M33, inverse.M43);
            var due = capture.Color is null || !capture.Extent.Equals(size) || _mirrorFrame >= capture.NextFrame;
            _mirrorCandidates.Add(new PlanarReflection.Candidate(_mirrorPlans.Count, area,
                Vector3.DistanceSquared(item.WorldBounds.Center, source.Position), due));
            _mirrorPlans.Add(new MirrorPlan(node, capture, camera, camera.ViewMatrix * oblique,
                new Vector4(plane.Normal, plane.D), linearDepth, size));
        }
    }

    private bool RecordMirrors(CommandBuffer cmd, Camera source, Extent2D extent, in FrameUniforms primary,
        in FrameLighting lighting, ReadOnlySpan<RenderItem> items, ReadOnlySpan<PointLight> pointLights,
        ReadOnlySpan<SpotLight> spotLights, ReadOnlySpan<RectLight> rectLights, ReadOnlySpan<ParticleEmitter> emitters,
        ReadOnlySpan<VolumetricFlame> flames, ReadOnlySpan<WorldText> texts, ReadOnlySpan<Vultured.Splines.TrailEmitter> trails, bool terrainVisible, ImageView prefiltered, ImageView irradiance, uint decalLayers)
    {
        PlanMirrors(source, extent, items);
        var selected = PlanarReflection.Select(_mirrorCandidates, _mirrorBudget);
        var scope = -1;
        var atmosphere = _atmosphereParameters;
        var physicalSunColor = _physicalSunColor;
        var exposure = _exposureMultiplier;
        foreach (var index in selected)
        {
            if (UpdatedMirrors == 0)
            {
                _profiler.SuppressPasses = false;
                scope = _profiler.Begin(cmd, "Planar reflections", includeInTotal: false);
                _profiler.SuppressPasses = true;
            }
            var (node, capture, camera, viewProjection, clipPlane, linearDepth, size) = _mirrorPlans[index];
            var viewIndex = _plannedViews.Count + UpdatedMirrors;
            var slot = viewIndex * FramesInFlight + _frameIndex;
            ref var frame = ref GetViewFrame(viewIndex);
            var set = frame.DescriptorSet;
            PrepareMirrorTargets(capture, size);
            WriteSceneDepthDescriptor(set, capture.Depth!, capture.ResolvedDepth);
            WriteIblImages(set, prefiltered, irradiance);
            WriteImage(set, 20, _whiteTexture.Sampler, _whiteTexture.View);
            WriteImage(set, 21, _whiteTexture.Sampler, _whiteTexture.View);
            WriteImage(set, 22, _weatherDepth is null ? _whiteTexture.Sampler : _sceneDepthSampler,
                _weatherDepth?.View ?? _whiteTexture.View);
            BindCloudShadows(set);
            BindGroundMarks(set);

            var reflectedLighting = ApplyWeather(PrepareAtmosphere(camera, in lighting, size));
            var uniforms = BuildUniforms(camera, size, slot, in reflectedLighting, pointLights, spotLights, rectLights, primary);
            WriteLocalShadowAtlas(set);
            BindRayScreenFallbacks(set);
            for (uint binding = 25; binding <= 27; binding++)
                WriteImage(set, binding, _whiteTexture.Sampler, _whiteTexture.View);
            SetAtmosphereUniforms(ref uniforms);
            if (_weather is not null)
                uniforms.PhysicalSunColor = new Vector4(uniforms.PhysicalSunColor.AsVector3() * _weatherState.SunIntensity,
                    uniforms.PhysicalSunColor.W);
            var regularProjection = uniforms.ViewProjection;
            uniforms.ViewProjection = viewProjection;
            uniforms.Weather = primary.Weather;
            uniforms.WeatherProjection = primary.WeatherProjection;
            uniforms.WeatherVolume = primary.WeatherVolume;
            uniforms.WeatherDrift = primary.WeatherDrift;
            uniforms.WeatherLook = primary.WeatherLook;
            uniforms.WeatherRegionCount = primary.WeatherRegionCount;
            uniforms.WeatherRegions = primary.WeatherRegions;
            uniforms.CloudShadow = primary.CloudShadow;
            uniforms.CloudShadowSun = primary.CloudShadowSun;
            uniforms.GroundMarks = primary.GroundMarks;
            uniforms.Lightning = primary.Lightning;
            uniforms.ShadowViewDepth = new Vector4(source.Forward, -Vector3.Dot(source.Forward, source.Position));
            uniforms.ReflectionClipPlane = clipPlane;
            uniforms.ReflectionDepth = linearDepth;
            var fog = capture.Fog;
            if (Fog.Enabled || _weatherState.FogDensity > 0)
                fog = capture.Fog ??= new VolumetricFogPass(_gd, _frameLayout, FramesInFlight, _fogDetail);
            WriteImage(set, 19, (fog ?? _fog).Sampler, (fog ?? _fog).View);
            if (fog is not null)
                uniforms.FogGrid = fog.Prepare(capture.FogSlot, Fog, in regularProjection,
                    camera.Near, camera.Far, uniforms.CloudWind, ViewWeather);
            var visibleDecals = PrepareDecals(ref frame, ref uniforms, camera.Position, decalLayers);
            var projectorsInView = PrepareProjectors(ref frame, ref uniforms, items, decalLayers);
            frame.Uniforms.Write(new ReadOnlySpan<FrameUniforms>(in uniforms));

            Classify(items, camera, viewProjection, size, capturingMirror: node);
            Stats = Stats with
            {
                VisibleDecals = visibleDecals, VisibleProjectors = projectorsInView.Visible,
                ProjectorShadowMaps = projectorsInView.ShadowMaps,
            };
            var refraction = PrepareRefraction(set, size, ref capture.Refraction, reflection: true);
            PrepareParticles(slot, camera, in viewProjection, emitters, flames);
            PrepareTrails(slot, camera, in viewProjection, trails);
            PrepareObjects(ref frame, prepareSkin: false);
            PrepareSprites(slot, camera, in viewProjection, decalLayers);
            _worldText.Prepare(slot, camera, in viewProjection, size.Height,
                new Vector4(reflectedLighting.SkyHorizon, Math.Max(0, WorldTextFogDensity)), texts);
            var frustum = new Frustum(viewProjection);
            if (terrainVisible) _terrain.Prepare(slot, camera.Position, in frustum, _cascadeViews, _weatherFrustum);

            if (_atmosphereParameters.View.Y > 0) RecordAtmosphere(cmd);
            if (projectorsInView.ShadowMaps > 0)
            {
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in set, 0, null);
                RecordProjectorShadows(cmd, in frame, in uniforms, terrainVisible);
            }
            if (fog is not null)
            {
                fog.Record(cmd, capture.FogSlot, set, _profiler);
                // Fog history alternates on captures. An update interval can always hit the same frame-in-flight slot.
                capture.FogSlot = (capture.FogSlot + 1) % FramesInFlight;
            }
            if (terrainVisible) _terrain.RecordGrassGeneration(cmd, in uniforms, _profiler, readCounts: false);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in set, 0, null);
            var drawProbeDebug = _drawProbeDebug;
            _drawProbeDebug = false;
            RecordScenePass(cmd, set, camera, capture.Color!, capture.Depth!, capture.Msaa, capture.ResolvedDepth,
                refraction, terrainVisible, mainView: false, reflection: true);
            _drawProbeDebug = drawProbeDebug;
            capture.Color!.ReadReflection(cmd);
            capture.Projection = viewProjection;
            capture.Generation++;
            capture.NextFrame = _mirrorFrame + (uint)Math.Max(1, node.Mirror!.UpdateInterval);
            ++UpdatedMirrors;
        }
        _atmosphereParameters = atmosphere;
        _physicalSunColor = physicalSunColor;
        _exposureMultiplier = exposure;
        if (UpdatedMirrors > 0 && atmosphere.View.Y > 0) RecordAtmosphere(cmd);
        _profiler.End(cmd, scope);
        return UpdatedMirrors > 0;
    }

    private void PrepareMirrorTargets(MirrorCapture capture, Extent2D extent, bool mipmaps = true)
    {
        if (capture.Color is not null && capture.Extent.Equals(extent)) return;
        capture.RetireTargets();
        capture.Extent = extent;
        EnsureMirrorSampler();
        var mips = mipmaps && _mirrorMipmaps ? (uint)System.Numerics.BitOperations.Log2(Math.Max(extent.Width, extent.Height)) + 1 : 1;
        capture.Color = RenderTarget.Reflection(_gd, extent, mips);
        capture.Depth = RenderTarget.Depth(_gd, extent, _samples, "Planar reflection depth");
        if (_samples == SampleCountFlags.Count1Bit) return;
        capture.Msaa = RenderTarget.MultisampledColor(_gd, extent, RenderTarget.HdrFormat, _samples, "Planar reflection MSAA");
        capture.ResolvedDepth = RenderTarget.DepthResolve(_gd, extent);
    }

    private void EnsureMirrorSampler()
    {
        if (_mirrorSampler.Handle != 0) return;
        _vk.GetPhysicalDeviceFormatProperties(_gd.PhysicalDevice, RenderTarget.HdrFormat, out var properties);
        const FormatFeatureFlags blit = FormatFeatureFlags.BlitSrcBit | FormatFeatureFlags.BlitDstBit
            | FormatFeatureFlags.SampledImageFilterLinearBit;
        _mirrorMipmaps = (properties.OptimalTilingFeatures & blit) == blit;
        var filter = (properties.OptimalTilingFeatures & FormatFeatureFlags.SampledImageFilterLinearBit) != 0
            ? Filter.Linear : Filter.Nearest;
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MinFilter = filter, MagFilter = filter,
            MipmapMode = _mirrorMipmaps ? SamplerMipmapMode.Linear : SamplerMipmapMode.Nearest,
            MaxLod = 32,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
        };
        _vk.CreateSampler(_gd.Device, in info, null, out _mirrorSampler).ThrowOnError("vkCreateSampler (planar reflection)");
        _gd.SetName(_mirrorSampler, "Planar reflection sampler");
    }

    private MirrorBinding CreateMirrorBinding()
    {
        var sizes = stackalloc DescriptorPoolSize[]
        {
            new(DescriptorType.UniformBuffer, 1),
            new(DescriptorType.CombinedImageSampler, 1),
        };
        var info = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = 1, PoolSizeCount = 2, PPoolSizes = sizes,
        };
        _vk.CreateDescriptorPool(_gd.Device, in info, null, out var pool).ThrowOnError("vkCreateDescriptorPool (planar reflection)");
        _gd.SetName(pool, "Planar reflection descriptors");
        var set = AllocateSet(_mirrorLayout, pool);
        _gd.SetName(set, "Planar reflection material");
        var buffer = new GpuBuffer(_gd, (ulong)sizeof(Matrix4x4), BufferUsageFlags.UniformBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "Planar reflection projection");
        buffer.Write<Matrix4x4>([default]);
        var descriptor = new DescriptorBufferInfo(buffer.Handle, 0, buffer.Size);
        var write = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = set, DstBinding = 0, DescriptorCount = 1,
            DescriptorType = DescriptorType.UniformBuffer, PBufferInfo = &descriptor,
        };
        _vk.UpdateDescriptorSets(_gd.Device, 1, in write, 0, null);
        WriteImage(set, 1, _whiteTexture.Sampler, _whiteTexture.View);
        return new MirrorBinding(this, pool, set, buffer);
    }

    private PipelineOptions MirrorOptions => _meshPipelineOptions with { FragmentShader = "mirror.frag" };

    private Pipeline MirrorPipeline() => _mirrorPipeline.Handle != 0 ? _mirrorPipeline
        : _mirrorPipeline = PipelineFactory.Create(_gd, _pipelineLayout,
            MirrorOptions, "Planar mirror PBR");

    private void BindMirror(CommandBuffer cmd, Node node)
    {
        MirrorBinding binding;
        if (_sampleMirrors && _visibleMirrors.Contains(node) && _mirrors[node] is { Color: not null } capture)
        {
            binding = capture.Bindings[_frameIndex] ??= CreateMirrorBinding();
            binding.Update(capture);
        }
        else binding = _mirrorFallback ??= CreateMirrorBinding();
        var set = binding.Set;
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 3, 1, in set, 0, null);
    }

    private void ReleaseMirrors()
    {
        foreach (var capture in _mirrors.Values) capture.Retire();
        _mirrors.Clear();
        _liveMirrors.Clear();
        _visibleMirrors.Clear();
        _retiredMirrors.Clear();
        _mirrorCandidates.Clear();
        _mirrorPlans.Clear();
        UpdatedMirrors = 0;
    }

    private void DisposeMirrorRendering()
    {
        ReleaseMirrors();
        _mirrorFallback?.Dispose();
        if (_mirrorPipeline.Handle != 0) _vk.DestroyPipeline(_gd.Device, _mirrorPipeline, null);
        if (_mirrorSampler.Handle != 0) _vk.DestroySampler(_gd.Device, _mirrorSampler, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _mirrorLayout, null);
    }
}
