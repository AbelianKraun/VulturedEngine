using System.Numerics;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;
using ShaderModule = Silk.NET.Vulkan.ShaderModule;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private readonly HashSet<CustomMaterial> _customMaterials = [];
    private readonly HashSet<CustomPostPass> _customPostPasses = [];
    private readonly List<CustomPostPass> _beforeToneMapping = [];
    private readonly List<CustomPostPass> _afterToneMapping = [];
    private DescriptorSetLayout _customParametersLayout;
    private DescriptorSetLayout _customPostInputsLayout;
    private PipelineLayout _customPostLayout;

    private List<CustomPostPass> CustomPostProcessing => _settings.CustomPostProcessing;
    public int CustomMaterialCount => _customMaterials.Count;
    public int CustomPostPassCount => _beforeToneMapping.Count + _afterToneMapping.Count;

    private DescriptorSetLayout CreateCustomParametersLayout()
    {
        Span<(DescriptorType, ShaderStageFlags)> bindings = stackalloc (DescriptorType, ShaderStageFlags)[1 + ShaderParameters.MaxTextures];
        bindings.Fill((DescriptorType.CombinedImageSampler, AllStages));
        bindings[0] = (DescriptorType.UniformBuffer, AllStages);
        return CreateSetLayout(bindings);
    }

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
        var shader = new WatchedShader<CustomMeshPipelines>(path, source => BuildCustomMeshPipelines(path, source, layout),
            pipelines => _gd.DeferDestroy(() => DestroyCustomPipelines(pipelines)));
        ShaderParameterBindings? bindings = null;
        try
        {
            bindings = new ShaderParameterBindings(_gd, _customParametersLayout, layout, _whiteTexture);
            albedo ??= _whiteTexture;
            var set = AllocateMaterialSet(albedo, normalMap, metallicRoughness, occlusion, emissive);
            var material = new CustomMaterial(albedo, normalMap, baseColor ?? Vector4.One, set, ReleaseSet,
                shader, bindings, material => _customMaterials.Remove(material))
            {
                ReplaceAlbedo = ReplaceMaterialAlbedo,
            };
            _customMaterials.Add(material);
            return material;
        }
        catch
        {
            bindings?.Dispose();
            shader.Dispose();
            throw;
        }
    }

    public CustomPostPass CreateCustomPostPass(string shaderPath, ReadOnlySpan<ShaderParameter> parameters = default)
    {
        var layout = new ShaderParameters(parameters);
        var path = Path.GetFullPath(shaderPath);
        var shader = new WatchedShader<Pipeline[]>(path, source => BuildCustomPostPipelines(path, source, layout), RetireCustomPipelines);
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
        foreach (var material in _customMaterials) material.Prepare(_frameIndex);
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
        _vk.DestroyPipelineLayout(_gd.Device, _customPostLayout, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _customPostInputsLayout, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _customParametersLayout, null);
    }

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

    private CustomMeshPipelines BuildCustomMeshPipelines(string path, string source, ShaderParameters parameters)
    {
        var pipelines = new CustomMeshPipelines();
        var modules = new List<ShaderModule>(5);
        ShaderModule Compile(string glsl, ShaderKind kind, string stage)
        {
            var module = CompileCustom(glsl, kind, path, stage);
            modules.Add(module);
            return module;
        }

        try
        {
            var vertex = pipelines.Vertex = CompileCustom(CustomShaderTemplate.MeshVertex(source, parameters), ShaderKind.VertexShader, path, "mesh vertex");
            var fragment = pipelines.Fragment = CompileCustom(CustomShaderTemplate.MeshFragment(source, parameters), ShaderKind.FragmentShader, path, "surface");
            var prepassFragment = Compile(CustomShaderTemplate.MeshFragment(source, parameters, prepass: true),
                ShaderKind.FragmentShader, "prepass surface");
            var shadowVertex = Compile(CustomShaderTemplate.MeshVertex(source, parameters, shadow: true, opaque: true),
                ShaderKind.VertexShader, "shadow vertex");
            var maskVertex = Compile(CustomShaderTemplate.MeshVertex(source, parameters, shadow: true), ShaderKind.VertexShader, "mask vertex");
            var mask = Compile(CustomShaderTemplate.MeshFragment(source, parameters, shadow: true), ShaderKind.FragmentShader, "shadow surface");
            var skinVertex = Compile(CustomShaderTemplate.MeshVertex(source, parameters, skinned: true), ShaderKind.VertexShader, "skinned vertex");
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

    private Pipeline[] BuildCustomPostPipelines(string path, string source, ShaderParameters parameters)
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
