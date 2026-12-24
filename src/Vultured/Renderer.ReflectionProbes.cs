using System.Numerics;
using Vultured.Splines;
using Silk.NET.Vulkan;

namespace Vultured;

// Reflection probes: draws the scene from each probe into the faces of a cube, a few per frame after the frame's views, and
// convolves a complete one into ReflectionProbeMaps. The views read a new picture from the next frame on.
public sealed unsafe partial class Renderer
{
    private const uint ReflectionProbeBinding = 40;

    private readonly ReflectionProbeQueue _probeQueue = new();
    private ReflectionProbeMaps _probeMaps = null!;
    private MirrorCapture? _probeTargets;
    private IblMaps.Map? _probeCube;
    private DescriptorSet _probeInput;
    private int _probeFaces;
    private bool _capturingProbe;
    private readonly List<Frustum> _probeFrusta = [];
    private Func<ReflectionProbes.Item, bool>? _probeInView;

    /// <summary>The Reflection probes of the loaded scenes, up to date for the frame.</summary>
    internal ReflectionProbes ReflectionProbes { get; } = new();

    /// <summary>Takes one whole picture per frame, whatever the scene's budget.</summary>
    internal bool BakingReflections { get; set; }

    /// <summary>Faces of Reflection probe pictures drawn in the last frame.</summary>
    public int ReflectionProbeFacesDrawn { get; private set; }

    /// <summary>The probes' current pictures for a bake file. Call it between frames; it waits for the GPU.</summary>
    internal List<ReflectionPicture> ReadReflectionPictures(IReadOnlyList<ReflectionProbe> probes) => _probeMaps.Read(probes);

    /// <summary>Plans the frame's captures. The frame's fence has signaled, so its descriptor set can change.</summary>
    private void PrepareReflectionProbes(Camera camera, ReadOnlySpan<View> views)
    {
        ReflectionProbeFacesDrawn = 0;
        _probeMaps.Refresh(ReflectionProbes);
        _probeFrusta.Clear();
        var window = new Vector2(_swapchain.Extent.Width, _swapchain.Extent.Height);
        if (views.IsEmpty) _probeFrusta.Add(new(camera.ViewProjection(window.X / window.Y)));
        foreach (var view in views)
        {
            var size = view.Target is { } target ? new Vector2(target.Width, target.Height) : window;
            var area = view.Viewport.Resolve(new((uint)size.X, (uint)size.Y)).Extent;
            if (area.Width > 0 && area.Height > 0) _probeFrusta.Add(new(view.Camera.ViewProjection((float)area.Width / area.Height)));
        }

        _probeFaces = _probeQueue.Plan(ReflectionProbes, Now, BakingReflections ? ReflectionProbeQueue.Faces : _settings.ReflectionProbeFaceBudget,
            _probeInView ??= item =>
            {
                var volume = new BoundingSphere(item.Probe.Node.WorldMatrix.Translation, item.Placed.Reach);
                foreach (var frustum in _probeFrusta)
                    if (frustum.Intersects(volume)) return true;
                return false;
            });
        if (_probeQueue.Current is { } probe && _probeFaces > 0)
        {
            // The resolution stays the same for all faces of a picture.
            if (_probeQueue.Face == 0) PrepareProbeCube(probe.Settings.Resolution);
            _probeMaps.Reserve(probe, (int)_probeCube!.Size);
        }
        // A realtime probe needs the targets again soon, however low its rate.
        else if (_probeQueue.Current is null && _probeTargets is not null && !ReflectionProbes.AnyRealtime) ReleaseProbeTargets();
        WriteImage(_frames[_frameIndex].DescriptorSet, ReflectionProbeBinding, _ibl.Sampler, _probeMaps.View);
    }

    private void PrepareProbeCube(int size)
    {
        if (_probeCube?.Size == (uint)size) return;
        ReleaseProbeCube();
        _probeCube = new(_gd, (uint)size, (uint)BitOperations.Log2((uint)size) + 1, 6, RenderTarget.HdrFormat, cube: true);
        _probeInput = CreateConvolutionInput(_ibl.Sampler, _probeCube.View);
    }

    private void ReleaseProbeCube()
    {
        if (_probeCube is not { } cube) return;
        _gd.DeferDestroy(cube.Dispose);
        ReleaseSet(_probeInput);
        _probeCube = null;
    }

    private void ReleaseProbeTargets()
    {
        ReleaseProbeCube();
        _probeTargets?.Retire();
        _probeTargets = null;
    }

    private void ReleaseReflectionProbes()
    {
        _probeQueue.Drop();
        _probeFaces = 0;
        ReleaseProbeTargets();
        _probeMaps.Clear();
    }

    private void DisposeReflectionProbes()
    {
        ReleaseProbeTargets();
        _probeMaps.Dispose();
    }

    /// <summary>The camera that draws one face of a probe's cube. Its picture is the face mirrored left to right.</summary>
    internal static Camera ProbeCamera(in GpuReflectionProbe placed, Vector3 position, ReflectionProbeSettings settings, int face)
    {
        var world = new Matrix4x4(
            placed.AxisX.X, placed.AxisX.Y, placed.AxisX.Z, 0,
            placed.AxisY.X, placed.AxisY.Y, placed.AxisY.Z, 0,
            placed.AxisZ.X, placed.AxisZ.Y, placed.AxisZ.Z, 0, 0, 0, 0, 1);
        var (forward, up) = face switch
        {
            0 => (Vector3.UnitX, Vector3.UnitY),
            1 => (-Vector3.UnitX, Vector3.UnitY),
            2 => (Vector3.UnitY, -Vector3.UnitZ),
            3 => (-Vector3.UnitY, Vector3.UnitZ),
            4 => (Vector3.UnitZ, Vector3.UnitY),
            _ => (-Vector3.UnitZ, Vector3.UnitY),
        };
        return new Camera
        {
            Position = position, FieldOfView = MathF.PI / 2, Near = settings.NearDistance, Far = settings.FarDistance,
            ViewBasis = (Vector3.TransformNormal(forward, world), Vector3.TransformNormal(up, world)),
        };
    }

    /// <summary>Draws the planned faces after the frame's views, with the lit scene and without screen effects, water and fog volumes.</summary>
    private void RecordReflectionProbes(CommandBuffer cmd, in FrameLighting lighting, ReadOnlySpan<RenderItem> items,
        ReadOnlySpan<PointLight> pointLights, ReadOnlySpan<SpotLight> spotLights, ReadOnlySpan<RectLight> rectLights,
        ReadOnlySpan<ParticleEmitter> emitters, ReadOnlySpan<VolumetricFlame> flames, ReadOnlySpan<WorldText> worldTexts,
        ReadOnlySpan<ElectricArcInstance> electricArcs, ReadOnlySpan<TrailEmitter> trails, ImageView prefiltered, ImageView irradiance)
    {
        ReflectionProbeFacesDrawn = _probeFaces;
        if (_probeFaces == 0 || _probeQueue.Current is not { } probe) return;
        var settings = probe.Settings;
        if (probe.Place(settings) is not { } placed) return;

        var scope = _profiler.Begin(cmd, "Reflection probes");
        _profiler.SuppressPasses = true;
        var (atmosphere, physicalSunColor, exposure, screen) = (_atmosphereParameters, _physicalSunColor, _exposureMultiplier, _screenPasses);
        // The scene's passes read these: a capture has no prepass and no screen-space or ray-traced effects.
        _screenPasses = null;
        _screenAo = _screenSsr = _rayShadows = _rayReflections = _screenEffectsPrepassNeeded = _grassHiZ = false;
        _sampleMirrors = false;
        _capturingProbe = true;
        var size = new Extent2D(_probeCube!.Size, _probeCube.Size);
        PrepareMirrorTargets(_probeTargets ??= new(), size, mipmaps: false);
        var targets = _probeTargets;
        _fog.Initialize(cmd);
        // A whole picture gets the shadows of the lamps nearest to the probe: at the start of a scene the camera may be far
        // away. One that takes several frames shares the camera's, or both would redraw their maps in every frame.
        if (_probeFaces == ReflectionProbeQueue.Faces)
            PlanLocalShadows(WeatherLights(pointLights, default, uint.MaxValue), spotLights, rectLights, probe.Node.WorldMatrix.Translation);

        var mask = settings.LayerMask;
        var terrainVisible = (mask & TerrainLayerMask) != 0;
        var defaultLayer = (mask & 1) != 0;
        var complete = false;
        DescriptorSet set = default;
        for (var i = 0; i < _probeFaces; i++)
        {
            var face = _probeQueue.Face;
            var camera = ProbeCamera(in placed, probe.Node.WorldMatrix.Translation, settings, face);
            var viewIndex = _plannedViews.Count + UpdatedMirrors + i;
            var slot = viewIndex * FramesInFlight + _frameIndex;
            ref var data = ref GetViewFrame(viewIndex);
            set = data.DescriptorSet;
            WriteSceneDepthDescriptor(set, targets.Depth!, targets.ResolvedDepth);
            WriteIblImages(set, prefiltered, irradiance);
            WriteImage(set, 19, _fog.Sampler, _fog.View);
            WriteImage(set, 20, _whiteTexture.Sampler, _whiteTexture.View);
            WriteImage(set, 21, _whiteTexture.Sampler, _whiteTexture.View);
            BindRayScreenFallbacks(set);

            var frameLighting = ApplyWeather(PrepareAtmosphere(camera, in lighting, size));
            var viewLights = WeatherLights(pointLights, electricArcs, mask);
            var uniforms = BuildUniforms(camera, size, slot, in frameLighting, viewLights, spotLights, rectLights);
            uniforms.RayShadowLights = default;
            var viewItems = ItemsInLayers(items, mask);
            PrepareLocalShadows(ref uniforms, set, viewItems, terrainVisible);
            SetAtmosphereUniforms(ref uniforms);
            PrepareWeather(ref uniforms, set, camera);
            PrepareElectricity(slot, electricArcs, mask);
            PrepareDdgi(set, ref uniforms, mask == uint.MaxValue);
            _drawProbeDebug = false;
            uniforms.PreviousViewProjection = uniforms.ViewProjection;
            uniforms.ScreenSpace.W = 1;
            PrepareDecals(ref data, ref uniforms, camera.Position, mask);
            var projectors = PrepareProjectors(ref data, ref uniforms, viewItems, mask);
            UploadViewUniforms(in data, in uniforms);
            Classify(viewItems, camera, uniforms.ViewProjection, size, countSceneOcclusion: false);
            Stats = Stats with { VisibleProjectors = projectors.Visible, ProjectorShadowMaps = projectors.ShadowMaps };
            var refraction = PrepareRefraction(set, size, ref targets.Refraction, reflection: true);
            PrepareParticles(slot, camera, in uniforms.ViewProjection, defaultLayer ? emitters : default, defaultLayer ? flames : default);
            PrepareTrails(slot, camera, in uniforms.ViewProjection, defaultLayer ? trails : default);
            PrepareObjects(ref data, prepareSkin: false);
            PrepareSprites(slot, camera, in uniforms.ViewProjection, mask);
            _worldText.Prepare(slot, camera, in uniforms.ViewProjection, size.Height,
                new Vector4(frameLighting.SkyHorizon, Math.Max(0, WorldTextFogDensity)), defaultLayer ? worldTexts : default);
            var frustum = new Frustum(uniforms.ViewProjection);
            if (terrainVisible) _terrain.Prepare(slot, camera.Position, in frustum, _cascadeViews, _weatherFrustum);

            RecordAtmosphere(cmd);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in set, 0, null);
            if (_needsSheen) _ibl.RecordBrdf(cmd, sheen: true);
            RecordCloudShadows(cmd);
            RecordLocalShadows(cmd);
            RecordProjectorShadows(cmd, in data, in uniforms, terrainVisible);
            RecordShadowPass(cmd, terrainVisible);
            RecordWeatherDepth(cmd, terrainVisible);
            if (terrainVisible) _terrain.RecordGrassGeneration(cmd, in uniforms, _profiler, readCounts: false);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in set, 0, null);
            RecordScenePass(cmd, set, camera, targets.Color!, targets.Depth!, targets.Msaa, targets.ResolvedDepth, refraction,
                terrainVisible, mainView: false, reflection: true, showDebugLines: false);
            CopyProbeFace(cmd, targets.Color!, (uint)face);
            complete = _probeQueue.Drawn(Now);
        }
        if (complete)
        {
            // The faces' blits leave them ready to be read by the ones for the mips.
            ImageMips.Generate(_vk, cmd, _probeCube.Image, _probeCube.Size, _probeCube.Size, _probeCube.Mips, 6,
                ImageLayout.TransferDstOptimal, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
            _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in set, 0, null);
            probe.PictureSize = (int)_probeCube.Size;
            _ibl.Prefilter(cmd, _probeInput, _probeMaps.Map, (uint)probe.Layer, _probeMaps.FirstMip(probe.PictureSize));
        }
        (_atmosphereParameters, _physicalSunColor, _exposureMultiplier, _screenPasses) = (atmosphere, physicalSunColor, exposure, screen);
        _capturingProbe = false;
        _profiler.SuppressPasses = false;
        _profiler.End(cmd, scope);
    }

    private void CopyProbeFace(CommandBuffer cmd, RenderTarget color, uint face)
    {
        color.BeginRead(cmd);
        var source = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
        ImageCommands.Transition(_vk, cmd, color.Image, source, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal,
            PipelineStageFlags2.FragmentShaderBit, AccessFlags2.ShaderReadBit, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit);
        ImageCommands.Transition(_vk, cmd, _probeCube!.Image, new(ImageAspectFlags.ColorBit, 0, 1, face, 1),
            ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
            PipelineStageFlags2.FragmentShaderBit, AccessFlags2.None, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
        var edge = (int)_probeCube.Size;
        var blit = new ImageBlit
        {
            SrcSubresource = new(ImageAspectFlags.ColorBit, 0, 0, 1),
            DstSubresource = new(ImageAspectFlags.ColorBit, 0, face, 1),
        };
        blit.SrcOffsets[0] = new(edge, 0, 0);
        blit.SrcOffsets[1] = new(0, edge, 1);
        blit.DstOffsets[1] = new(edge, edge, 1);
        _vk.CmdBlitImage(cmd, color.Image, ImageLayout.TransferSrcOptimal, _probeCube.Image, ImageLayout.TransferDstOptimal, 1, in blit, Filter.Nearest);
        ImageCommands.Transition(_vk, cmd, color.Image, source, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit, PipelineStageFlags2.FragmentShaderBit, AccessFlags2.ShaderReadBit);
    }
}
