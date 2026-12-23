using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private readonly Pipeline _screenPrepass;
    private readonly Pipeline _screenSkinnedPrepass;
    private ScreenSpacePasses? _screenPasses;
    private bool _screenAo, _screenSsr, _screenEffectsPrepassNeeded, _grassHiZ;
    private ulong _motionFrame, _motionGeneration;
    private double? _lastMotionTime;
    private float _motionSeconds = PostProcessMath.MotionReferenceSeconds;
    private Dictionary<object, Matrix4x4> _previousModels = new(ReferenceEqualityComparer.Instance);
    private Dictionary<object, Matrix4x4> _currentModels = new(ReferenceEqualityComparer.Instance);

    private ScreenSpaceSettings ScreenSpace => _settings.ScreenSpace;

    /// <summary>Call after a camera cut or a discontinuous change to the scene.</summary>
    public void ResetScreenSpaceHistory()
    {
        _screenPasses?.ResetHistory();
        _motionGeneration++;
        _currentModels.Clear();
        _previousModels.Clear();
        _currentDisplacement.Clear();
        _previousDisplacement.Clear();
    }

    private void PrepareObjectMotion(ReadOnlySpan<RenderItem> items, ReadOnlySpan<View> views)
    {
        _motionFrame++;
        // The previous transforms below are one frame old: blur scales the displacement by the time it took.
        var now = Now;
        _motionSeconds = FrameDeltaSeconds ?? (float)(now - (_lastMotionTime ?? now - PostProcessMath.MotionReferenceSeconds));
        _lastMotionTime = now;
        var enabled = LensEffects.NeedsMotion(PostProcessing) || PostVolumes.MayBlurMotion || (SupportsRayQuery && RayTracing.Shadows);
        enabled |= views.IsEmpty && DebugViewOf(null) == DebugView.MotionVectors;
        foreach (var view in views)
            enabled |= LensEffects.NeedsMotion(view.PostProcessing ?? _settings.PostProcessing) || DebugViewOf(view) == DebugView.MotionVectors;

        (_previousModels, _currentModels) = (_currentModels, _previousModels);
        _currentModels.Clear();
        (_previousDisplacement, _currentDisplacement) = (_currentDisplacement, _previousDisplacement);
        _currentDisplacement.Clear();
        if (!enabled) return;
        foreach (var item in items)
        {
            if (item.MotionKey is not { } key) continue;
            if (key is Node { MotionCut: true } node)
            {
                _previousModels.Remove(key);
                _previousDisplacement.Remove(key);
                node.MotionCut = false;
            }
            _currentModels[key] = item.Transform;
            if (item.Material.HeightMap is { } map)
                _currentDisplacement[key] = (map, EffectiveDisplacement(item.Material));
        }
    }

    private void PrepareScreenSpace(object view, Camera camera, DescriptorSet frameSet, RenderTarget hdr,
        PostProcessSettings settings, DebugView debugView, ref FrameUniforms uniforms)
    {
        var parameters = ScreenSpace.Parameters;
        var allLayers = view is not View customView || customView.LayerMask == uint.MaxValue;
        _rayShadows = SupportsRayQuery && RayTracing.Shadows && allLayers;
        // A data view leaves no lit picture to reflect.
        var reflections = !debugView.ShowsData();
        _rayReflections = UseRayReflections && allLayers && reflections;
        _screenAo = ScreenSpace.AmbientOcclusion && parameters.W > 0;
        _screenSsr = (ScreenSpace.Reflections || RayTracing.Reflections) && reflections;
        var motion = LensEffects.NeedsMotion(settings) || _rayShadows || debugView == DebugView.MotionVectors;
        _screenEffectsPrepassNeeded = _screenAo || _screenSsr || Outlines.HasScreenPass || motion || LensEffects.NeedsDof(settings, camera);
        _grassHiZ = _terrain.GrassNeedsHiZ && (view is not View grassView || (grassView.LayerMask & TerrainLayerMask) != 0);
        if (!_screenAo && !_screenSsr)
        {
            _screenPasses?.ResetHistory();
            WriteImage(frameSet, 20, _whiteTexture.Sampler, _whiteTexture.View);
            WriteImage(frameSet, 21, _whiteTexture.Sampler, _whiteTexture.View);
        }
        uniforms.PreviousViewProjection = uniforms.ViewProjection;
        BindRayScreenFallbacks(frameSet);
        if (!_rayShadows) _screenPasses?.RayShadows?.Reset();
        if (!_screenEffectsPrepassNeeded && !_grassHiZ) return;

        _screenPasses ??= new ScreenSpacePasses(_gd);
        var views = _screenPasses.Prepare(_frameIndex, camera, hdr, _screenAo, _screenSsr, parameters, _grassHiZ);
        if (_rayShadows)
        {
            var nearest = _screenPasses.NearestSampler;
            var rayShadows = _screenPasses.RayShadows ??= new RayShadowsPass(_gd, _frameLayout, hdr.Extent, nearest);
            _rayShadowLights = uniforms.RayShadowLights;
            uniforms.RayEffects.X = 1;
            WriteImage(frameSet, 23, nearest, rayShadows.Output(_frameIndex));
        }
        if (_rayReflections)
        {
            var rayReflections = _screenPasses.RayReflections ??=
                new RayReflectionsPass(_gd, _frameLayout, RayMaterials.Layout, hdr.Extent);
            uniforms.RayEffects.Z = RayTracing.ReflectionRoughness;
            WriteImage(frameSet, 28, _screenPasses.NearestSampler, rayReflections.Output);
        }
        if (_rayShadows || _rayReflections)
            WriteImage(frameSet, 24, _screenPasses.NearestSampler, _screenPasses.Depth(_frameIndex).View);
        if (_screenAo || _screenSsr)
        {
            WriteImage(frameSet, 20, _screenPasses.NearestSampler, views.Ao);
            WriteImage(frameSet, 21, _screenPasses.NearestSampler, views.Reflection);
            uniforms.ScreenSpace = new Vector4(_screenAo ? parameters.W : 0f, _screenSsr ? 1f : 0f,
                ScreenSpaceMath.ReflectionFadeEnd, 0f);
        }

        if (!motion) return;
        var projection = camera.ProjectionMatrix((float)hdr.Extent.Width / hdr.Extent.Height);
        var (previous, valid) = _screenPasses.Motion.Advance(view, camera, _motionFrame, _motionGeneration,
            in projection, in uniforms.ViewProjection);
        uniforms.PreviousViewProjection = previous;
        uniforms.MotionHistory.X = valid ? 1f : 0f;
    }

    private void RecordScreenSpace(CommandBuffer cmd, DescriptorSet frameSet, Extent2D extent, in FrameUniforms uniforms,
        bool terrainVisible = true)
    {
        if (!_screenEffectsPrepassNeeded && !_grassHiZ)
        {
            if (terrainVisible) _terrain.RecordGrassGeneration(cmd, in uniforms, _profiler);
            return;
        }
        var passes = _screenPasses!;
        var scope = _profiler.Begin(cmd, !_screenEffectsPrepassNeeded ? "Grass occluder prepass" :
            HasDisplacedObjects ? "Screen prepass with displacement" : "Screen surface prepass");
        passes.BeginPrepass(cmd, _frameIndex);
        SetViewport(cmd, extent);
        var boundPipeline = default(Pipeline);
        Material? material = null;
        Mesh? mesh = null;
        foreach (var batch in _opaqueBatches)
        {
            var item = batch.Representative;
            var previousSkin = item.Skin is not null;
            var relief = EffectiveDisplacement(item.Material);
            var pipeline = item.Material is CustomMaterial custom
                ? custom.Pipeline(previousSkin ? MeshPass.SkinnedPrepass : MeshPass.Prepass)
                : relief.W != 0 ? DisplacementPipeline(
                    ScreenSpacePasses.PrepassOptions(_meshPipelineOptions) with
                    {
                        VertexInput = previousSkin
                            ? VertexInput.FullWithPreviousPosition : VertexInput.Full,
                    }, relief, MeshPass.Prepass, UsesMaterialLayers(item.Material) && item.Material.Layers.DoubleSided)
                : previousSkin ? _screenSkinnedPrepass : _screenPrepass;
            if (pipeline.Handle != boundPipeline.Handle)
            {
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline);
                boundPipeline = pipeline;
            }
            if (previousSkin)
            {
                var (previousBuffer, previousOffset) = _skinning.PreviousVertices(_frameIndex, in item);
                _vk.CmdBindVertexBuffers(cmd, 1, 1, in previousBuffer, in previousOffset);
            }
            DrawBatch(cmd, batch, bindMaterial: true, ref material, ref mesh);
        }
        if (terrainVisible) _terrain.Record(cmd, profiler: null, prepass: true);
        if (_screenSsr) _water?.RecordPrepass(cmd, frameSet);
        passes.EndPrepass(cmd, _frameIndex);
        _profiler.End(cmd, scope);

        if (terrainVisible && _terrain.DenseGrassEnabled)
        {
            ImageView hiZ = default;
            if (_grassHiZ)
            {
                scope = _profiler.Begin(cmd, "Grass Hi-Z");
                hiZ = passes.RecordDepthHierarchy(cmd, _frameIndex);
                _profiler.End(cmd, scope);
            }
            _terrain.RecordGrassGeneration(cmd, in uniforms, _profiler, hiZ, passes.NearestSampler);
            if (_screenEffectsPrepassNeeded)
            {
                _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in frameSet, 0, null);
                passes.BeginPrepass(cmd, _frameIndex, load: true);
                SetViewport(cmd, extent);
                _terrain.AppendGrassPrepass(cmd, _profiler);
                passes.EndPrepass(cmd, _frameIndex);
            }
        }

        if (_rayShadows)
            passes.RayShadows!.Record(cmd, _frameIndex, frameSet, _rayGeometry!.Top(_frameIndex),
                passes, RayTracing, _rayShadowLights, _profiler);
        if (_rayReflections)
            passes.RayReflections!.Record(cmd, _frameIndex, frameSet, _rayGeometry!.Top(_frameIndex),
                RayMaterials.Set(_frameIndex), passes, RayTracing, _profiler);
        if (_screenAo || _screenSsr) passes.Record(cmd, _frameIndex, _screenAo, _screenSsr, _profiler);
        // Fullscreen passes use their own layout and invalidate the scene's set 0.
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, _pipelineLayout, 0, 1, in frameSet, 0, null);
    }

    private void RecordLensEffects(CommandBuffer cmd, PostProcess post, PostProcessSettings settings, Camera camera)
    {
        if (!LensEffects.NeedsMotion(settings) && !LensEffects.NeedsDof(settings, camera)) return;
        var screen = _screenPasses!;
        post.RecordLensEffects(cmd, _frameIndex, screen.Depth(_frameIndex), screen.Velocity, settings, camera, _motionSeconds);
    }
}
