using System.Numerics;
using System.Runtime.InteropServices;
using Vultured.Splines;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private readonly record struct PlannedView(View View, int Index, RenderTarget? Target);

    private sealed class ViewFrames
    {
        public readonly Frame[] Frames = new Frame[FramesInFlight];
        public DescriptorPool Pool;
    }

    private sealed class ViewTargets(GraphicsDevice gd, Extent2D extent, SampleCountFlags samples, PostProcess shared)
    {
        public PostProcess Post { get; } = shared.CreateForView(extent);
        public RenderTarget Depth { get; } = RenderTarget.Depth(gd, extent, samples, "View depth");
        public RenderTarget? ResolvedDepth { get; } = samples == SampleCountFlags.Count1Bit
            ? null : RenderTarget.DepthResolve(gd, extent);
        public RenderTarget? Refraction;
        public SubsurfaceTargets? Subsurface;
        public FluidRenderer.Targets? Fluid;
        public VolumetricFogPass? Fog { get; set; }
        public ScreenSpacePasses? Screen { get; set; }
        public RenderTarget? Color { get; } = samples == SampleCountFlags.Count1Bit
            ? null : RenderTarget.MultisampledColor(gd, extent, RenderTarget.HdrFormat, samples, "View MSAA colour");

        public void Retire()
        {
            Depth.Dispose();
            ResolvedDepth?.Dispose();
            Fog?.Retire();
            Refraction?.Dispose();
            Subsurface?.Retire();
            Fluid?.Retire();
            if (Screen is { } screen) gd.DeferDestroy(screen.Dispose);
            Color?.Dispose();
            Post.Dispose();
        }
    }

    private readonly List<PlannedView> _plannedViews = [];
    private readonly List<ViewFrames> _viewFrames = [];
    private readonly List<ViewTargets?> _viewTargets = [];
    private readonly List<RenderItem> _viewItems = [];
    private readonly HashSet<RenderTarget> _writtenTargets = [];

    /// <summary>Layer bits for terrain and vegetation. The sky and scene lights are visible to every view.</summary>
    public uint TerrainLayerMask { get; set; } = 1;

    /// <summary>Creates a resizable, sampled colour output in the renderer's output format.</summary>
    public ViewTexture CreateViewTexture(int width, int height, string name = "Camera output") =>
        new(_gd, _swapchain.Format, width, height, name);

    /// <summary>Creates an emissive monitor material that follows the current view texture size.</summary>
    public Material CreateViewMaterial(ViewTexture texture)
    {
        ArgumentNullException.ThrowIfNull(texture);
        var target = texture.GetTarget(_gd);
        var sets = new DescriptorSet[FramesInFlight];
        var binding = new Material.ViewBinding(texture, sets);
        for (var i = 0; i < sets.Length; i++)
        {
            var set = sets[i] = AllocateSet(_materialLayout);
            for (uint j = 0; j < 4; j++)
                WriteImage(set, j, _whiteTexture.Sampler, _whiteTexture.View);
            WriteImage(set, 4, texture.Sampler, target.View);
            WriteLayerMaps(set, null);
            WriteToonRamp(set, null);
            WriteHeightMap(set, null);
            binding.Generations[i] = texture.Generation;
        }
        return new Material(_whiteTexture, null, new Vector4(0, 0, 0, 1), sets[0], ReleaseSet)
        {
            ViewImage = binding,
            EmissiveColor = Vector3.One,
            Roughness = 1f,
        };
    }

    private DescriptorSet ViewMaterialSet(Material.ViewBinding binding)
    {
        var texture = binding.Texture;
        var target = texture.GetTarget(_gd);
        var set = binding.Sets[_frameIndex];
        if (binding.Generations[_frameIndex] != texture.Generation)
        {
            WriteImage(set, 4, texture.Sampler, target.View);
            binding.Generations[_frameIndex] = texture.Generation;
        }
        return set;
    }

    private void PlanViews(ReadOnlySpan<View> views)
    {
        _plannedViews.Clear();
        for (var i = 0; i < views.Length; i++)
        {
            var view = views[i];
            ArgumentNullException.ThrowIfNull(view);
            ArgumentNullException.ThrowIfNull(view.Camera);
            _plannedViews.Add(new PlannedView(view, i, view.Target?.GetTarget(_gd, _swapchain.Format)));
        }
        _plannedViews.Sort(static (a, b) =>
        {
            var order = a.View.Order.CompareTo(b.View.Order);
            return order != 0 ? order : a.Index.CompareTo(b.Index);
        });
    }

    private void RecordViews(in Frame frame, uint imageIndex, GpuBuffer? capture, in FrameLighting lighting,
        ReadOnlySpan<RenderItem> items, ReadOnlySpan<PointLight> pointLights, ReadOnlySpan<SpotLight> spotLights,
        ReadOnlySpan<RectLight> rectLights, ReadOnlySpan<ParticleEmitter> emitters, ReadOnlySpan<VolumetricFlame> flames,
        ReadOnlySpan<WorldText> worldTexts, ReadOnlySpan<ElectricArcInstance> electricArcs, ReadOnlySpan<TrailEmitter> trails)
    {
        var cmd = frame.Commands;
        _ddgiRecorded = false;
        var beginInfo = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo };
        _vk.BeginCommandBuffer(cmd, in beginInfo).ThrowOnError("vkBeginCommandBuffer");
        _profiler.BeginFrame(cmd, _frameIndex);
        _terrain.RecordUploads(cmd, _frameIndex);
        RecordGroundMarks(cmd);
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
        _skinning.Record(cmd, _frameIndex, _profiler);
        RecordRayGeometry(cmd, items);
        InitializeCloudTargets(cmd);


        var windowExtent = _swapchain.Extent;
        var windowImage = _swapchain.Images[imageIndex];
        var windowView = _swapchain.Views[imageIndex];
        var shot = ShotTarget;
        ImageCommands.Transition(_vk, cmd, windowImage, new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
            ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal,
            PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.None,
            PipelineStageFlags2.ColorAttachmentOutputBit, AccessFlags2.ColorAttachmentWriteBit);
        ImageCommands.ClearColor(_vk, cmd, windowView, windowExtent);
        if (WindowShot is { } picture)
        {
            (windowExtent, windowImage, windowView) = (picture.Extent, picture.Image, picture.View);
            picture.BeginWrite(cmd);
            ImageCommands.ClearColor(_vk, cmd, windowView, windowExtent);
        }

        // The first view records the next IBL bake step, which can make the next bank current. Every view samples the
        // bank PrepareIbl chose, so later views never see one whose last mips are recorded next frame.
        var (prefiltered, irradiance) = (_ibl.PrefilteredView, _ibl.IrradianceView);
        var viewIndex = 0;
        var scope = -1;
        var total = default(RenderStats);
        var primaryScreen = _screenPasses;
        var mirrorViewPending = _liveMirrors.Count != 0;
        RenderTarget? canvasTarget = null;
        _writtenTargets.Clear();
        foreach (var (view, _, planned) in _plannedViews)
        {
            // The editor shows the game in a view, whose place a picture being taken has for its frames.
            var target = view.ShowCanvas && shot is not null ? shot : planned;
            var extent = target?.Extent ?? windowExtent;
            var area = view.Viewport.Resolve(extent);
            if (area.Extent.Width == 0 || area.Extent.Height == 0) continue;

            // A 2D camera that upscales draws a picture of one pixel per art pixel, which the end of the post chain enlarges.
            var small = view.Camera.Flat?.Small(view.Camera);
            var pixels = small is null ? null : view.Camera.Flat!.Layout;
            var camera = small ?? view.Camera;
            var size = pixels is { } layout ? new Extent2D((uint)layout.Width, (uint)layout.Height)
                : target is null ? Scaled(area.Extent, view.Camera) : area.Extent;
            _blended = PostVolumes.Blend(_settings, view.Camera.Position);

            var slot = viewIndex * FramesInFlight + _frameIndex;
            ref var data = ref GetViewFrame(viewIndex);
            var targets = GetViewTargets(viewIndex, size);
            var post = targets?.Post ?? _post;
            var frameSet = data.DescriptorSet;
            var depth = targets?.Depth ?? _depth;
            var depthResolve = targets is null ? _resolvedDepth : targets.ResolvedDepth;
            WriteSceneDepthDescriptor(frameSet, depth, depthResolve);
            WriteIblImages(frameSet, prefiltered, irradiance);
            var fog = targets is null || !(Fog.Enabled || _weatherState.FogDensity > 0)
                ? _fog : targets.Fog ??= new VolumetricFogPass(_gd, _frameLayout, FramesInFlight, _fogDetail);
            WriteImage(frameSet, 19, fog.Sampler, fog.View);
            _screenPasses = targets is null ? primaryScreen : targets.Screen;
            var frameLighting = ApplyWeather(PrepareAtmosphere(camera, in lighting, size));
            var viewLights = WeatherLights(pointLights, electricArcs, view.LayerMask);
            var uniforms = BuildUniforms(camera, size, slot, in frameLighting, viewLights, spotLights, rectLights);
            var underwater = _underwater; // Mirrors build uniforms of their own below.
            var terrainVisible = (view.LayerMask & TerrainLayerMask) != 0;
            var viewItems = ItemsInLayers(items, view.LayerMask);
            PrepareLocalShadows(ref uniforms, frameSet, viewItems, terrainVisible);
            SetAtmosphereUniforms(ref uniforms);
            PrepareWeather(ref uniforms, frameSet, camera);
            PrepareElectricity(slot, electricArcs, view.LayerMask);
            uniforms.FogGrid = fog.Prepare(_frameIndex, Fog, in uniforms.ViewProjection, camera.Near, camera.Far, uniforms.CloudWind, ViewWeather);
            var debugView = DebugViewOf(view);
            var settings = debugView.ShowsData() ? DebugViews.DataPicture : view.PostProcessing is { } authored ? Options.Adjust(authored) : PostProcessing;
            // A texture shows up in the main view, which filters it with everything else.
            if (view.Target is not null && settings.Filter != default) settings = settings with { Filter = default };
            PrepareScreenSpace(view, camera, frameSet, post.Hdr, settings, debugView, ref uniforms);
            var exposure = debugView.ShowsData() ? 1f : AppliedExposure(view, settings);
            uniforms.ScreenSpace.W = 1f / MathF.Max(exposure, 1e-4f);
            PrepareDdgi(frameSet, ref uniforms, view.LayerMask == uint.MaxValue);
            if (targets is not null) targets.Screen = _screenPasses;
            else primaryScreen = _screenPasses;
            if (targets is null) PrepareClouds(camera, in uniforms);

            var visibleDecals = PrepareDecals(ref data, ref uniforms, camera.Position, view.LayerMask);
            var projectorsInView = PrepareProjectors(ref data, ref uniforms, viewItems, view.LayerMask);
            UploadViewUniforms(in data, in uniforms);
            var frustum = new Frustum(uniforms.ViewProjection);
            Classify(viewItems, camera, uniforms.ViewProjection, size, debugView);
            var refraction = PrepareRefraction(frameSet, post.Hdr.Extent,
                ref (targets is null ? ref _refractionSnapshot : ref targets.Refraction));
            var defaultLayer = (view.LayerMask & 1) != 0;
            PrepareParticles(slot, camera, in uniforms.ViewProjection, defaultLayer ? emitters : default,
                defaultLayer ? flames : default);
            PrepareTrails(slot, camera, in uniforms.ViewProjection, defaultLayer ? trails : default);
            PrepareObjects(ref data, prepareSkin: false);
            PrepareSprites(slot, camera, in uniforms.ViewProjection, view.LayerMask, debugView, view.HiddenSortingLayers);
            var textDraws = _worldText.Prepare(slot, camera, in uniforms.ViewProjection, size.Height,
                new Vector4(frameLighting.SkyHorizon, Math.Max(0, WorldTextFogDensity)), defaultLayer ? worldTexts : default);
            Stats = Stats with
            {
                DrawCalls = Stats.DrawCalls + textDraws, VisibleDecals = visibleDecals,
                VisibleProjectors = projectorsInView.Visible, ProjectorShadowMaps = projectorsInView.ShadowMaps,
            };

            if (terrainVisible) _terrain.Prepare(slot, camera.Position, in frustum, _cascadeViews, _weatherFrustum);
            total = new RenderStats(total.Submitted + Stats.Submitted, total.Drawn + Stats.Drawn,
                total.ShadowCasters + Stats.ShadowCasters, total.Particles + Stats.Particles, total.DrawCalls + Stats.DrawCalls)
            {
                LiveParticles = defaultLayer ? Stats.LiveParticles : total.LiveParticles,
                ParticlesPerEmitter = defaultLayer ? Stats.ParticlesPerEmitter : total.ParticlesPerEmitter,
                TrailVertices = total.TrailVertices + Stats.TrailVertices,
                TrailDraws = total.TrailDraws + Stats.TrailDraws,
                Sprites = total.Sprites + Stats.Sprites,
                TileChunks = total.TileChunks + Stats.TileChunks,
                SpriteDraws = total.SpriteDraws + Stats.SpriteDraws,
                Lights2D = total.Lights2D + Stats.Lights2D,
                ShadowEdges2D = total.ShadowEdges2D + Stats.ShadowEdges2D,
                VisibleDecals = total.VisibleDecals + Stats.VisibleDecals,
                VisibleProjectors = total.VisibleProjectors + Stats.VisibleProjectors,
                ProjectorShadowMaps = total.ProjectorShadowMaps + Stats.ProjectorShadowMaps,
                OcclusionCulled = total.OcclusionCulled + Stats.OcclusionCulled,
                LightmappedObjects = total.LightmappedObjects + Stats.LightmappedObjects,
            };

            var group = _profiler.BeginGroup(cmd, view.Owner?.Name is { Length: > 0 } owner ? $"View {owner}" : $"View {viewIndex + 1}");
            RecordAtmosphere(cmd);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in frameSet, 0, null);
            if (viewIndex == 0)
            {
                var iblScope = _profiler.Begin(cmd, "IBL");
                RecordIbl(cmd);
                _profiler.End(cmd, iblScope);
            }
            else if (_needsSheen) _ibl.RecordBrdf(cmd, sheen: true);
            RecordCloudShadows(cmd);
            RecordLocalShadows(cmd);
            RecordProjectorShadows(cmd, in data, in uniforms, terrainVisible);
            if (viewIndex == 0)
            {
                scope = _profiler.Begin(cmd, "Views", listed: false);
                _profiler.SuppressPasses = true;
            }
            RecordDdgi(cmd, frameSet, uniforms.RayEffects.Y != 0f);

            viewIndex++;
            RecordShadowPass(cmd, terrainVisible);
            RecordWeatherDepth(cmd, terrainVisible);
            fog.Record(cmd, _frameIndex, frameSet, _profiler);
            _sampleMirrors = false;
            if (mirrorViewPending && (target is null || view.CaptureMirrors))
            {
                mirrorViewPending = false;
                var reflected = RecordMirrors(cmd, camera, size, in uniforms, in lighting,
                    viewItems, WeatherLights(pointLights, electricArcs, view.LayerMask), spotLights, rectLights,
                    defaultLayer ? emitters : default, defaultLayer ? flames : default, defaultLayer ? worldTexts : default, defaultLayer ? trails : default,
                    terrainVisible, prefiltered, irradiance, view.LayerMask);
                if (reflected)
                {
                    // Capture views use their own GPU slots and temporarily replace the CPU draw lists.
                    Classify(viewItems, camera, uniforms.ViewProjection, size, debugView, countSceneOcclusion: false);
                    Stats = Stats with
                    {
                        VisibleDecals = visibleDecals, VisibleProjectors = projectorsInView.Visible,
                        ProjectorShadowMaps = projectorsInView.ShadowMaps,
                    };
                    PrepareParticles(slot, camera, in uniforms.ViewProjection, defaultLayer ? emitters : default,
                        defaultLayer ? flames : default);
                    PrepareTrails(slot, camera, in uniforms.ViewProjection, defaultLayer ? trails : default);
                    PrepareObjects(ref data, prepareSkin: false);
                    PrepareSprites(slot, camera, in uniforms.ViewProjection, view.LayerMask, debugView, view.HiddenSortingLayers);
                    _worldText.Prepare(slot, camera, in uniforms.ViewProjection, size.Height,
                        new Vector4(frameLighting.SkyHorizon, Math.Max(0, WorldTextFogDensity)), defaultLayer ? worldTexts : default);
                    if (terrainVisible) _terrain.Prepare(slot, camera.Position, in frustum, _cascadeViews, _weatherFrustum);
                    _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in frameSet, 0, null);
                }
                _sampleMirrors = true;
            }
            RecordScreenSpace(cmd, frameSet, size, in uniforms, terrainVisible);
            _underwater = underwater;
            RecordScenePass(cmd, frameSet, camera, post.Hdr, depth,
                targets is null ? _multisampledColor : targets.Color, depthResolve, refraction, terrainVisible,
                mainView: targets is null, viewTargets: targets, showDebugLines: view.ShowDebugLines, drawFluids: defaultLayer, debugView: debugView);
            _sampleMirrors = false;
            if (_screenSsr) _screenPasses!.CaptureHdr(cmd, post.Hdr, _profiler);
            if (!debugView.ShowsData())
            {
                RecordScreenOutlines(cmd, post.Hdr);
                RecordUnderwater(cmd, frameSet, post.Hdr, depth, depthResolve, camera);
            }
            RecordLensEffects(cmd, post, settings, camera);


            if (target is not null)
            {
                var firstWrite = _writtenTargets.Add(target);
                target.BeginWrite(cmd, keepContents: !firstWrite);
                if (firstWrite) ImageCommands.ClearColor(_vk, cmd, target.View, extent);
            }
            var sun = debugView.ShowsData() ? default : ProjectSun(in uniforms, size, view.GodRayStrength ?? GodRayStrength,
                view.LensFlareStrength ?? LensFlareStrength);
            var lut = view.PostProcessing is { } own ? PostVolumes.Lut(own) : _blended.Lut;
            if (debugView.ShowsData())
                post.Record(cmd, target?.View ?? windowView, extent, 1f, 1f, 0f, settings, in sun, area, target?.Image ?? windowImage,
                    pixels: pixels, metering: MeterFor(view) with { Meter = null });
            else
                post.Record(cmd, target?.View ?? windowView, extent, view.Exposure ?? Exposure, _exposureMultiplier,
                    view.BloomStrength ?? BloomStrength, settings, in sun, area, target?.Image ?? windowImage,
                    GetCustomPostFrame(depthResolve ?? depth), pixels, lut, MeterFor(view));
            target?.BeginRead(cmd);
            if (view.ShowCanvas) canvasTarget = planned;
            _profiler.End(cmd, group);
        }
        _screenPasses = primaryScreen;
        _profiler.SuppressPasses = false;
        _profiler.End(cmd, scope);
        if (viewIndex > 0)
            RecordReflectionProbes(cmd, in lighting, items, pointLights, spotLights, rectLights, emitters, flames, worldTexts,
                electricArcs, trails, prefiltered, irradiance);
        Stats = total;
        _writtenTargets.Clear();
        _plannedViews.Clear();
        FinishRecording(cmd, imageIndex, capture, canvasTarget);
    }

    private ReadOnlySpan<RenderItem> ItemsInLayers(ReadOnlySpan<RenderItem> items, uint mask)
    {
        _viewItems.Clear();
        foreach (var item in items)
            if ((item.LayerMask & mask) != 0)
                _viewItems.Add(item);
        return CollectionsMarshal.AsSpan(_viewItems);
    }

    private ref Frame GetViewFrame(int viewIndex)
    {
        if (viewIndex == 0) return ref _frames[_frameIndex];
        if (viewIndex > _viewFrames.Count)
        {
            var sizes = stackalloc DescriptorPoolSize[]
            {
                new(DescriptorType.UniformBuffer, FramesInFlight),
                new(DescriptorType.StorageBuffer, FramesInFlight * PerFrame(DescriptorType.StorageBuffer)),
                new(DescriptorType.CombinedImageSampler, FramesInFlight * PerFrame(DescriptorType.CombinedImageSampler)),
            };
            var info = new DescriptorPoolCreateInfo
            {
                SType = StructureType.DescriptorPoolCreateInfo,
                MaxSets = FramesInFlight,
                PoolSizeCount = 3,
                PPoolSizes = sizes,
            };
            while (viewIndex > _viewFrames.Count)
            {
                var view = new ViewFrames();
                _vk.CreateDescriptorPool(_gd.Device, in info, null, out view.Pool).ThrowOnError("vkCreateDescriptorPool");
                for (var i = 0; i < FramesInFlight; i++)
                {
                    CreateViewFrame(ref view.Frames[i], (_viewFrames.Count + 1) * FramesInFlight + i, view.Pool);
                    var set = view.Frames[i].DescriptorSet;
                    WriteImage(set, 14, _cloudNoiseSampler, _cloudShapeNoise.View);
                    WriteImage(set, 15, _cloudNoiseSampler, _cloudDetailNoise.View);
                    WriteAtmosphereImages(set);
                }
                _viewFrames.Add(view);
            }
        }
        return ref _viewFrames[viewIndex - 1].Frames[_frameIndex];
    }

    private ViewTargets? GetViewTargets(int viewIndex, Extent2D extent)
    {
        if (viewIndex == _viewTargets.Count) _viewTargets.Add(null);
        var targets = _viewTargets[viewIndex];
        var useWindowTargets = viewIndex == 0 && extent.Equals(_pictureExtent);
        if (targets is not null && (useWindowTargets || !targets.Depth.Extent.Equals(extent)))
        {
            targets.Retire();
            _viewTargets[viewIndex] = targets = null;
        }
        if (useWindowTargets) return null;
        return _viewTargets[viewIndex] = targets ?? new ViewTargets(_gd, extent, _samples, _post);
    }

    private void DisposeViews()
    {
        foreach (var targets in _viewTargets) targets?.Retire();
        _viewTargets.Clear();
        foreach (var view in _viewFrames)
        {
            _gd.DeferDestroy(() => _vk.DestroyDescriptorPool(_gd.Device, view.Pool, null));
            foreach (var frame in view.Frames)
            {
                frame.Uniforms.Dispose();
                frame.Objects.Dispose();
                frame.Decals?.Dispose();
                frame.DecalTiles?.Dispose();
                frame.ProjectorAtlas?.Dispose();
            }
        }
        _viewFrames.Clear();
        _lights.ReleaseViewSlots();
        _particles.ReleaseViewSlots();
        _trails.ReleaseViewSlots();
        _sprites.ReleaseViewSlots();
        _lights2D.ReleaseViewSlots();
        _terrain.ReleaseViewSlots();
    }
}
