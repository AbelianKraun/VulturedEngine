using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private readonly PipelineOptions _weightedOptions;
    /// <summary>Created when a scene first draws with <see cref="TransparencyMode.WeightedBlended"/>.</summary>
    private WeightedTransparencyPass? _weightedPass;
    private Pipeline _weightedPipeline;

    private Pipeline WeightedPipeline()
    {
        if (_weightedPipeline.Handle == 0)
            _weightedPipeline = PipelineFactory.Create(_gd, _pipelineLayout, _weightedOptions, "Weighted transparency");
        return _weightedPipeline;
    }

    private Pipeline WeightedPipeline(CustomMeshPipelines custom)
    {
        ref var pipeline = ref custom.Passes[(int)MeshPass.Weighted];
        if (pipeline.Handle != 0) return pipeline;
        var fragment = custom.CompileWeighted();
        try
        {
            return pipeline = PipelineFactory.Create(_gd, _pipelineLayout, _weightedOptions, custom.Vertex, fragment, "Custom material weighted transparency");
        }
        finally { _vk.DestroyShaderModule(_gd.Device, fragment, null); }
    }

    /// <summary>Adds up the layers that need no order, between two parts of the scene pass.</summary>
    private void RecordWeightedLayers(CommandBuffer cmd, Extent2D extent, RenderTarget sceneDepth)
    {
        _weightedPass ??= new WeightedTransparencyPass(_gd, _samples);
        _weightedPass.Begin(cmd, extent, sceneDepth);
        SetViewport(cmd, extent);
        DrawSurfaceBatches(cmd, _weightedBatches, MeshPass.Weighted);
        _weightedPass.End(cmd);
    }
}
