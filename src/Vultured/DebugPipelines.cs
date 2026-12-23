using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// The scene pass's pipelines for the debug views. The renderer sets <see cref="View"/> before it records a scene pass,
/// and every part of the pass asks <see cref="Select"/> for the pipeline to bind: its own for the lit picture, a variant
/// of it, built on first use, for a debug view.
/// </summary>
internal sealed unsafe class DebugPipelines(GraphicsDevice gd) : IDisposable
{
    private readonly Dictionary<(ulong Layout, PipelineOptions Options), Pipeline> _pipelines = [];

    /// <summary>What the pass that is recording shows. <see cref="DebugView.LitWireframe"/> only while its edges are drawn.</summary>
    internal DebugView View { get; set; }

    /// <summary>The scene pass's version of <paramref name="options"/> for a view.</summary>
    internal static PipelineOptions Variant(in PipelineOptions options, DebugView view) => view switch
    {
        DebugView.Lit => options,
        DebugView.Wireframe => options with { DebugView = view, Wireframe = true, Blend = BlendMode.Opaque },
        DebugView.LitWireframe => options with
        {
            DebugView = view, Wireframe = true, Blend = BlendMode.Opaque,
            DepthCompare = CompareOp.LessOrEqual, DepthWrite = false, DepthPull = true,
        },
        DebugView.Overdraw => options with { DebugView = view, Blend = BlendMode.Additive },
        _ => options with { DebugView = view },
    };

    internal Pipeline Select(Pipeline lit, PipelineLayout layout, in PipelineOptions options)
    {
        if (View == DebugView.Lit) return lit;
        var key = (layout.Handle, Variant(options, View));
        if (!_pipelines.TryGetValue(key, out var pipeline))
            _pipelines.Add(key, pipeline = PipelineFactory.Create(gd, layout, key.Item2, $"{options.FragmentShader} {View}"));
        return pipeline;
    }

    /// <summary>As <see cref="Select"/> for effects, which have no surface: only the overdraw view draws them.</summary>
    internal Pipeline SelectEffect(Pipeline lit, PipelineLayout layout, in PipelineOptions options) =>
        View == DebugView.Overdraw ? Select(lit, layout, options) : lit;

    public void Dispose()
    {
        foreach (var pipeline in _pipelines.Values) gd.Vk.DestroyPipeline(gd.Device, pipeline, null);
    }
}
