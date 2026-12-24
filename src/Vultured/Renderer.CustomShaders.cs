using System.Numerics;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using ShaderModule = Silk.NET.Vulkan.ShaderModule;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private readonly HashSet<CustomMaterial> _customMaterials = [];
    /// <summary>Shader assets and surface graphs in use, each compiled once for all its materials.</summary>
    private readonly Dictionary<string, WatchedShader<CustomMeshPipelines>> _surfaceShaders = new(StringComparer.Ordinal);
    private readonly Dictionary<ShaderParameters, ShaderParameterBindings> _parameterBindings = [];
    private readonly List<ShaderParameters> _unusedParameters = [];
    private long _parameterFrame;
    private readonly HashSet<CustomPostPass> _customPostPasses = [];
    private readonly List<CustomPostPass> _beforeToneMapping = [];
    private readonly List<CustomPostPass> _afterToneMapping = [];
    private DescriptorSetLayout _customParametersLayout;
    private DescriptorSetLayout _customPostInputsLayout;
    private PipelineLayout _customPostLayout;

    private List<CustomPostPass> CustomPostProcessing => _settings.CustomPostProcessing;
    public int CustomMaterialCount => _customMaterials.Count;
    /// <summary>Compiled shader assets and surface graphs, whatever number of materials uses each.</summary>
    internal int SurfaceShaderCount => _surfaceShaders.Count;
    internal int ShaderParameterSets => _parameterBindings.Count;
    public int CustomPostPassCount => _beforeToneMapping.Count + _afterToneMapping.Count;

    private void CreateCustomPostLayout()
    {
        var image = (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit);
        _customPostInputsLayout = CreateSetLayout(image, image, image);
        var layouts = stackalloc DescriptorSetLayout[] { _customPostInputsLayout, _materialLayout, _customParametersLayout };
        var push = new PushConstantRange(ShaderStageFlags.FragmentBit, 0, 2 * (uint)sizeof(Vector4));
        var info = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 3,
            PSetLayouts = layouts,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &push,
        };
        _vk.CreatePipelineLayout(_gd.Device, in info, null, out _customPostLayout).ThrowOnError("Custom post pipeline layout");
        _gd.SetName(_customPostLayout, "Custom post pipeline layout");
    }

    public CustomMaterial CreateCustomMaterial(string shaderPath, ReadOnlySpan<ShaderParameter> parameters = default,
        Texture? albedo = null, Vector4? baseColor = null, Texture? normalMap = null,
        Texture? metallicRoughness = null, Texture? occlusion = null, Texture? emissive = null)
    {
        var layout = new ShaderParameters(parameters);
        var path = Path.GetFullPath(shaderPath);
        var shader = new WatchedShader<CustomMeshPipelines>(path, source =>
        {
            var pipelines = BuildCustomMeshPipelines(path, CustomShaderTemplate.Stages(source, layout.Layout, unlit: false));
            pipelines.MovesVertices = CustomShaderTemplate.HasVertexOffset(source);
            return pipelines;
        }, RetireCustomPipelines);
        return CreateCustomMaterial(shader, layout, albedo, baseColor, normalMap, metallicRoughness, occlusion, emissive);
    }

    /// <summary>
    /// A material that draws with a shader asset, whose file declares the parameters. One that does not compile draws an
    /// error pattern and reports the line; it is compiled again when the file is saved.
    /// </summary>
    /// <param name="read">Reads the text of a packed asset; null when <paramref name="path"/> is a file.</param>
    internal CustomMaterial CreateShaderMaterial(string path, Func<string>? read = null, Texture? albedo = null, Vector4? baseColor = null,
        Texture? normalMap = null, Texture? metallicRoughness = null, Texture? occlusion = null, Texture? emissive = null)
    {
        var name = Path.GetFileName(path);
        var shader = ShareSurfaceShader(path, () => new(path, source => BuildAssetPipelines(path, ShaderAsset.Parse(path, source)), RetireCustomPipelines,
            source => BuildErrorPipelines(name, ShaderAsset.Parse(path, source)), read) { Released = () => _surfaceShaders.Remove(path) });
        return CreateCustomMaterial(shader, new ShaderParameters(new ShaderLayout([]), editable: true), albedo, baseColor, normalMap, metallicRoughness, occlusion, emissive);
    }

    internal CustomMaterial CreateGraphMaterial(SurfaceGraph graph, Texture? albedo = null, Vector4? baseColor = null,
        Texture? normalMap = null, Texture? metallicRoughness = null, Texture? occlusion = null, Texture? emissive = null)
    {
        var source = graph.Compile();
        var key = "surface graph " + ShaderCache.Key(source, ShaderKind.FragmentShader)[..12];
        var layout = new ShaderLayout([]);
        var shader = ShareSurfaceShader(key, () => new(key, text => BuildCustomMeshPipelines(key, CustomShaderTemplate.Stages(text, layout, unlit: false)), RetireCustomPipelines, read: () => source)
        {
            Released = () => _surfaceShaders.Remove(key),
        });
        return CreateCustomMaterial(shader, new ShaderParameters(layout), albedo, baseColor, normalMap, metallicRoughness, occlusion, emissive);
    }

    private WatchedShader<CustomMeshPipelines> ShareSurfaceShader(string key, Func<WatchedShader<CustomMeshPipelines>> create) =>
        _surfaceShaders.TryGetValue(key, out var shared) ? shared.Share() : _surfaceShaders[key] = create();

    private CustomMaterial CreateCustomMaterial(WatchedShader<CustomMeshPipelines> shader, ShaderParameters parameters, Texture? albedo, Vector4? baseColor,
        Texture? normalMap, Texture? metallicRoughness, Texture? occlusion, Texture? emissive)
    {
        try
        {
            albedo ??= _whiteTexture;
            var set = AllocateMaterialSet(albedo, normalMap, metallicRoughness, occlusion, emissive);
            var material = new CustomMaterial(albedo, normalMap, baseColor ?? Vector4.One, set, ReleaseSet,
                shader, parameters, material => _customMaterials.Remove(material))
            {
                ReplaceAlbedo = ReplaceMaterialAlbedo,
                GivenMaps = (metallicRoughness, occlusion, emissive),
            };
            _customMaterials.Add(material);
            return material;
        }
        catch
        {
            shader.Dispose();
            throw;
        }
    }

    private CustomMeshPipelines BuildAssetPipelines(string path, ShaderAsset asset)
    {
        var pipelines = BuildCustomMeshPipelines(path, CustomShaderTemplate.Stages(path, asset));
        pipelines.Asset = asset;
        pipelines.MovesVertices = asset.MovesVertices;
        return pipelines;
    }

    private CustomMeshPipelines BuildErrorPipelines(string name, ShaderAsset asset)
    {
        var pipelines = BuildCustomMeshPipelines(name + " error", CustomShaderTemplate.ErrorStages);
        pipelines.Asset = asset;
        return pipelines;
    }

    /// <summary>The descriptor set with the values of <paramref name="parameters"/>, written once a frame before it is first bound.</summary>
    private DescriptorSet ParameterSet(ShaderParameters parameters)
    {
        if (_parameterBindings.TryGetValue(parameters, out var bindings) && !bindings.Fits)
        {
            bindings.Dispose();
            bindings = null;
        }
        if (bindings is null) _parameterBindings[parameters] = bindings = new(_gd, _customParametersLayout, parameters, _whiteTexture);
        if (bindings.LastUsed != _parameterFrame)
        {
            bindings.LastUsed = _parameterFrame;
            bindings.Prepare(_frameIndex);
        }
        return bindings.Set(_frameIndex);
    }

    public CustomPostPass CreateCustomPostPass(string shaderPath, ReadOnlySpan<ShaderParameter> parameters = default)
    {
        var layout = new ShaderParameters(parameters);
        var path = Path.GetFullPath(shaderPath);
        var shader = new WatchedShader<Pipeline[]>(path, source => BuildCustomPostPipelines(path, source, layout.Layout), RetireCustomPipelines);
        try
        {
            var bindings = new ShaderParameterBindings(_gd, _customParametersLayout, layout, _whiteTexture);
            var pass = new CustomPostPass(shader, bindings, RemoveCustomPostPass);
            _customPostPasses.Add(pass);
            return pass;
        }
        catch
        {
            shader.Dispose();
            throw;
        }
    }

    private void RemoveCustomPostPass(CustomPostPass pass)
    {
        CustomPostProcessing.RemoveAll(item => item == pass);
        _customPostPasses.Remove(pass);
    }

    private CustomPostFrame? GetCustomPostFrame(RenderTarget depth) => CustomPostPassCount == 0 ? null
        : new CustomPostFrame(_customPostLayout, _customPostInputsLayout, _beforeToneMapping, _afterToneMapping,
            _frameIndex, depth, _sceneDepthSampler, (float)(Now % 100000));

    private void PrepareCustomShaders()
    {
        const int Keep = 300; // An object that leaves the view for a while keeps its values.
        _parameterFrame++;
        foreach (var (parameters, bindings) in _parameterBindings)
            if (_parameterFrame - bindings.LastUsed > Keep) _unusedParameters.Add(parameters);
        foreach (var parameters in _unusedParameters)
        {
            _parameterBindings[parameters].Dispose();
            _parameterBindings.Remove(parameters);
        }
        _unusedParameters.Clear();
        foreach (var material in _customMaterials) material.Prepare();
        foreach (var pass in _customPostPasses) pass.Prepare(_frameIndex);
        _beforeToneMapping.Clear();
        _afterToneMapping.Clear();
        foreach (var pass in CustomPostProcessing)
        {
            if (pass is null || !pass.Enabled || !_customPostPasses.Contains(pass)) continue;
            (pass.Stage == CustomPostStage.BeforeToneMapping ? _beforeToneMapping : _afterToneMapping).Add(pass);
        }
    }

    private void DisposeCustomShaders()
    {
        foreach (var material in _customMaterials.ToArray()) material.Dispose();
        foreach (var pass in _customPostPasses.ToArray()) pass.Dispose();
        foreach (var bindings in _parameterBindings.Values) bindings.Dispose();
        _parameterBindings.Clear();
        _vk.DestroyPipelineLayout(_gd.Device, _customPostLayout, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _customPostInputsLayout, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _customParametersLayout, null);
    }

    private void RetireCustomPipelines(CustomMeshPipelines pipelines) => _gd.DeferDestroy(() => DestroyCustomPipelines(pipelines));
    private void RetireCustomPipelines(Pipeline[] pipelines) => _gd.DeferDestroy(() => DestroyCustomPipelines(pipelines));

    private void DestroyCustomPipelines(Pipeline[] pipelines)
    {
        foreach (var pipeline in pipelines)
            if (pipeline.Handle != 0) _vk.DestroyPipeline(_gd.Device, pipeline, null);
    }

    private void DestroyCustomPipelines(CustomMeshPipelines pipelines)
    {
        DestroyCustomPipelines(pipelines.Passes);
        DestroyCustomPipelines([.. pipelines.Debug.Values]);
        if (pipelines.Vertex.Handle != 0) _vk.DestroyShaderModule(_gd.Device, pipelines.Vertex, null);
        if (pipelines.Fragment.Handle != 0) _vk.DestroyShaderModule(_gd.Device, pipelines.Fragment, null);
    }

    private ShaderModule CompileCustom(string source, ShaderKind kind, string path, string stage)
    {
        var name = $"{Path.GetFileName(path)} ({stage})";
        return ShaderCompiler.CreateModule(_gd, ShaderCompiler.CompileSource(source, kind, name, path), name);
    }

    private CustomMeshPipelines BuildCustomMeshPipelines(string path, (string Name, ShaderKind Kind, string Glsl)[] stages)
    {
        var (weightedName, weightedKind, weightedGlsl) = stages[(int)CustomStage.WeightedSurface];
        var pipelines = new CustomMeshPipelines { CompileWeighted = () => CompileCustom(weightedGlsl, weightedKind, path, weightedName) };
        var modules = new List<ShaderModule>(5);
        ShaderModule Compile(CustomStage stage, bool keep = false)
        {
            var (name, kind, glsl) = stages[(int)stage];
            var module = CompileCustom(glsl, kind, path, name);
            if (!keep) modules.Add(module);
            return module;
        }

        try
        {
            var vertex = pipelines.Vertex = Compile(CustomStage.Vertex, keep: true);
            var fragment = pipelines.Fragment = Compile(CustomStage.Surface, keep: true);
            var prepassFragment = Compile(CustomStage.PrepassSurface);
            var shadowVertex = Compile(CustomStage.ShadowVertex);
            var maskVertex = Compile(CustomStage.MaskVertex);
            var mask = Compile(CustomStage.ShadowSurface);
            var skinVertex = Compile(CustomStage.SkinnedVertex);
            var mesh = _meshPipelineOptions;
            var shadow = new PipelineOptions("mesh.vert", null, VertexInput.Full, null, DepthCompare: CompareOp.Less,
                DepthWrite: true, CullMode: CullModeFlags.BackBit, DepthBias: true);
            void Build(MeshPass pass, PipelineOptions options, ShaderModule vert, ShaderModule frag) =>
                pipelines.Passes[(int)pass] = PipelineFactory.Create(_gd, _pipelineLayout, options, vert, frag,
                    $"{Path.GetFileName(path)} {pass}");

            Build(MeshPass.Forward, mesh, vertex, fragment);
            Build(MeshPass.Transparent, _transparentOptions, vertex, fragment);
            var prepass = ScreenSpacePasses.PrepassOptions(mesh);
            Build(MeshPass.Prepass, prepass, vertex, prepassFragment);
            Build(MeshPass.SkinnedPrepass, prepass with { VertexInput = VertexInput.FullWithPreviousPosition },
                skinVertex, prepassFragment);
            Build(MeshPass.Shadow, shadow with { VertexInput = VertexInput.Surface }, shadowVertex, default);
            Build(MeshPass.ShadowMask, shadow with { FragmentShader = "mesh.frag" }, maskVertex, mask);
            return pipelines;
        }
        catch
        {
            DestroyCustomPipelines(pipelines);
            throw;
        }
        finally
        {
            foreach (var module in modules) _vk.DestroyShaderModule(_gd.Device, module, null);
        }
    }

    private Pipeline[] BuildCustomPostPipelines(string path, string source, ShaderLayout parameters)
    {
        var pipelines = new Pipeline[2];
        var vertex = ShaderCompiler.CompileEmbedded(_gd, "fullscreen.vert", ShaderKind.VertexShader);
        ShaderModule fragment = default;
        try
        {
            fragment = CompileCustom(CustomShaderTemplate.PostFragment(source, parameters), ShaderKind.FragmentShader, path, "post fragment");
            var options = new PipelineOptions("fullscreen.vert", "custom post", VertexInput.None, RenderTarget.HdrFormat);
            pipelines[0] = PipelineFactory.Create(_gd, _customPostLayout, options, vertex, fragment, $"{Path.GetFileName(path)} HDR");
            pipelines[1] = PipelineFactory.Create(_gd, _customPostLayout, options with { ColorFormat = _swapchain.Format },
                vertex, fragment, $"{Path.GetFileName(path)} LDR");
            return pipelines;
        }
        catch
        {
            DestroyCustomPipelines(pipelines);
            throw;
        }
        finally
        {
            if (fragment.Handle != 0) _vk.DestroyShaderModule(_gd.Device, fragment, null);
            _vk.DestroyShaderModule(_gd.Device, vertex, null);
        }
    }

    private void DrawMeshBatches(CommandBuffer cmd, List<DrawBatch<RenderItem>> batches, MeshPass pass,
        Pipeline fallback, int cascade = 0)
    {
        Material? boundMaterial = null;
        Mesh? boundMesh = null;
        Pipeline boundPipeline = default;
        foreach (var batch in batches)
        {
            var material = batch.Representative.Material;
            if ((pass == MeshPass.Shadow && material.AlphaMode == AlphaMode.Mask)
                || (pass == MeshPass.ShadowMask && material.AlphaMode != AlphaMode.Mask))
                continue;
            var relief = EffectiveDisplacement(material);
            var tessellated = relief.W == 3;
            var pipeline = material is CustomMaterial custom ? custom.Pipeline(pass)
                : tessellated ? DisplacementPipeline(pass == MeshPass.Shadow ? _shadowOptions : _shadowMaskOptions, relief, pass)
                : fallback;
            if (pipeline.Handle != boundPipeline.Handle)
            {
                _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline);
                boundPipeline = pipeline;
            }
            DrawBatch(cmd, batch, pass != MeshPass.Shadow || material is CustomMaterial || tessellated, ref boundMaterial, ref boundMesh, cascade);
        }
    }
}
