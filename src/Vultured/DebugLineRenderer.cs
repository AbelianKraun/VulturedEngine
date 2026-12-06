using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// Draws the lines queued in <see cref="DebugDraw"/> inside the scene pass, depth tested against the opaque geometry.
/// Each frame in flight owns a persistently mapped vertex buffer, rewritten while the other frame is still on the GPU.
/// Standalone like <see cref="ParticleRenderer"/>: the view-projection arrives in push constants.
/// </summary>
internal sealed unsafe class DebugLineRenderer : IDisposable
{
    /// <summary>Lines one frame can hold; the rest are dropped rather than overrunning the buffer.</summary>
    public const int MaxLines = 65536;

    private const ShaderStageFlags AllStages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly PipelineLayout _layout;
    private readonly Pipeline _pipeline;
    private readonly Pipeline _overlayPipeline;
    private readonly GpuBuffer[] _vertices = new GpuBuffer[Renderer.FramesInFlight];
    private readonly DebugVertex*[] _mapped = new DebugVertex*[Renderer.FramesInFlight];
    private Matrix4x4 _viewProjection;
    private int _frame;
    private int _vertexCount;
    private int _overlayCount;
    internal bool HasOverlay => _overlayCount > 0;

    public DebugLineRenderer(GraphicsDevice gd, PipelineLayout layout, SampleCountFlags samples)
    {
        _gd = gd;
        _vk = gd.Vk;
        _layout = layout;
        var options = new PipelineOptions(
            "debug_line.vert", "debug_line.frag", VertexInput.DebugLine, RenderTarget.HdrFormat, samples,
            CompareOp.LessOrEqual, DepthWrite: false, CullModeFlags.None, Blend: BlendMode.Alpha,
            Topology: PrimitiveTopology.LineList);
        _pipeline = PipelineFactory.Create(gd, layout, options);
        _overlayPipeline = PipelineFactory.Create(gd, layout, options with { DepthCompare = CompareOp.Always }, "Debug line overlay");
        for (var i = 0; i < _vertices.Length; i++)
        {
            _vertices[i] = new GpuBuffer(gd, (ulong)(MaxLines * 2 * sizeof(DebugVertex)), BufferUsageFlags.VertexBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "Debug line vertices");
            _mapped[i] = (DebugVertex*)_vertices[i].Map();
        }
    }

    /// <summary>Takes this frame's lines out of <see cref="DebugDraw.Lines"/>. Returns how many lines will be drawn.</summary>
    public int Prepare(int frameIndex, in Matrix4x4 viewProjection)
    {
        _frame = frameIndex;
        _viewProjection = viewProjection;
        var vertices = new Span<DebugVertex>(_mapped[frameIndex], MaxLines * 2);
        _vertexCount = _overlayCount = 0;
        if (DebugDraw.Enabled)
        {
            _overlayCount = DebugDraw.OverlayLines.Collect(vertices);
            _vertexCount = DebugDraw.Lines.Collect(vertices[_overlayCount..]);
        }
        else
        {
            DebugDraw.Lines.Clear();
            DebugDraw.OverlayLines.Clear();
        }
        return (_vertexCount + _overlayCount) / 2;
    }

    internal void SetView(in Matrix4x4 viewProjection) => _viewProjection = viewProjection;

    public void Record(CommandBuffer cmd) => Record(cmd, _pipeline, _vertexCount, _overlayCount);

    public void RecordOverlay(CommandBuffer cmd) => Record(cmd, _overlayPipeline, _overlayCount, 0);

    private void Record(CommandBuffer cmd, Pipeline pipeline, int count, int first)
    {
        if (count == 0) return;
        var constants = _viewProjection;
        var buffer = _vertices[_frame].Handle;
        ulong offset = 0;
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline);
        _vk.CmdBindVertexBuffers(cmd, 0, 1, in buffer, in offset);
        _vk.CmdPushConstants(cmd, _layout, AllStages, 0, (uint)sizeof(Matrix4x4), &constants);
        _vk.CmdDraw(cmd, (uint)count, 1, (uint)first, 0);
    }

    public void Dispose()
    {
        _vk.DestroyPipeline(_gd.Device, _pipeline, null);
        _vk.DestroyPipeline(_gd.Device, _overlayPipeline, null);
        foreach (var buffer in _vertices) buffer.Dispose();
    }
}
