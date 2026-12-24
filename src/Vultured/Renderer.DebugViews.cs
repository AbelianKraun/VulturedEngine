using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    private static readonly ClearColorValue DataBackground = new(0.012f, 0.014f, 0.018f, 1f), Black = new(0f, 0f, 0f, 1f);

    private readonly DebugPipelines _debug;
    private bool _warnedWireframe;

    /// <summary>Wins over the scene and every view, for runs started with <see cref="ApplicationOptions.DebugView"/>.</summary>
    internal DebugView? ForcedDebugView { get; set; }

    /// <summary>What a view shows, or the window when <paramref name="view"/> is null.</summary>
    private DebugView DebugViewOf(View? view)
    {
        var mode = DebugViews.Resolve(ForcedDebugView, view, _settings);
        if (mode is not (DebugView.Wireframe or DebugView.LitWireframe) || _gd.SupportsWireframe) return mode;
        if (!_warnedWireframe) Log.Warning("This GPU cannot draw wireframes; the wireframe debug views show the lit scene.");
        _warnedWireframe = true;
        return DebugView.Lit;
    }

    private Pipeline DebugSurfacePipeline(Material surface, bool mirror, int? layerPass, Vector4 relief, bool transparent)
    {
        var options = mirror ? MirrorOptions
            : layerPass is { } pass ? LayerOptions(pass, surface.Layers.DoubleSided)
            : transparent ? _transparentOptions : _meshPipelineOptions;
        if (surface is CustomMaterial { Pipelines: var custom } && !mirror)
        {
            options = DebugPipelines.Variant(options, _debug.View);
            if (!custom.Debug.TryGetValue(options, out var pipeline))
                custom.Debug.Add(options, pipeline = PipelineFactory.Create(_gd, _pipelineLayout, options, custom.Vertex, custom.Fragment,
                    $"Custom material {_debug.View}"));
            return pipeline;
        }
        if (relief.W != 0 && !mirror)
            options = DisplacementOptions(options, relief, shadow: false, layerPass is not null && surface.Layers.DoubleSided);
        return _debug.Select(default, _pipelineLayout, options);
    }

    /// <summary>Draws the triangle edges of <see cref="DebugView.LitWireframe"/> over the finished surfaces of the pass.</summary>
    private void RecordEdges(CommandBuffer cmd, bool terrainVisible)
    {
        var scope = _profiler.Begin(cmd, "Wireframe");
        _debug.View = DebugView.LitWireframe;
        DrawSurfaceBatches(cmd, _opaqueBatches, MeshPass.Forward);
        if (terrainVisible) _terrain.Record(cmd, profiler: null);
        DrawSurfaceBatches(cmd, _transparentBatches, MeshPass.Transparent);
        DrawSurfaceBatches(cmd, _weightedBatches, MeshPass.Transparent);
        RecordSprites(cmd);
        _debug.View = DebugView.Lit;
        _profiler.End(cmd, scope);
    }
}
