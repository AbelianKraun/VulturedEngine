using System.Numerics;
using System.Runtime.InteropServices;
using Vultured.Splines;
using Silk.NET.Vulkan;

namespace Vultured;

internal sealed unsafe class TrailRenderer(
    GraphicsDevice gd, PipelineLayout layout, SampleCountFlags samples, DebugPipelines debug, Texture white,
    Func<DescriptorSet> allocateSet, Action<DescriptorSet> releaseSet, Action<DescriptorSet, Texture> writeTexture) : IDisposable
{
    private const ShaderStageFlags Stages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;

    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        public Matrix4x4 ViewProjection;
        public Vector4 Params; // near, far, unused, softness distance
        public int Additive;
    }

    private sealed class Slot
    {
        public GpuBuffer? Buffer;
        public List<DescriptorSet> Sets { get; } = [];
    }

    private readonly List<Slot> _slots = [];
    private readonly TrailBatcher _batcher = new();
    private readonly Dictionary<Texture, DescriptorSet> _textures = [];
    private readonly PipelineOptions _options = new("trail.vert", "trail.frag", VertexInput.Trail, RenderTarget.HdrFormat,
        samples, CompareOp.Less, Blend: BlendMode.Alpha, Topology: PrimitiveTopology.TriangleStrip);
    private Pipeline _alpha;
    private Pipeline _additive;
    private Constants _constants;
    private int _slotIndex;

    public (int Vertices, int Draws) Prepare(int slotIndex, Camera camera, in Matrix4x4 viewProjection,
        ReadOnlySpan<TrailEmitter> trails)
    {
        _textures.Clear();
        var vertexCount = _batcher.Prepare(camera, trails);
        if (vertexCount == 0) return default;

        _slotIndex = slotIndex;
        while (_slots.Count <= slotIndex) _slots.Add(new Slot());
        var slot = _slots[slotIndex];
        var bytes = (ulong)vertexCount * (uint)sizeof(TrailVertex);
        if (slot.Buffer is null || slot.Buffer.Size < bytes)
        {
            var capacity = Math.Max(bytes, (slot.Buffer?.Size ?? 4096) * 2);
            var buffer = new GpuBuffer(gd, capacity, BufferUsageFlags.VertexBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"Trail vertices slot {slotIndex}");
            slot.Buffer?.Dispose();
            slot.Buffer = buffer;
        }
        slot.Buffer.Write(_batcher.Vertices);

        foreach (var batch in _batcher.Batches)
        {
            var texture = batch.Texture ?? white;
            if (_textures.ContainsKey(texture)) continue;
            var index = _textures.Count;
            if (index == slot.Sets.Count)
            {
                var newSet = allocateSet();
                gd.SetName(newSet, $"Trail texture {index} slot {slotIndex}");
                slot.Sets.Add(newSet);
            }
            var set = slot.Sets[index];
            writeTexture(set, texture);
            _textures.Add(texture, set);
        }

        _constants.ViewProjection = viewProjection;
        _constants.Params = new Vector4(camera.Near, camera.Far, 0, 0);
        if (_alpha.Handle == 0) _alpha = PipelineFactory.Create(gd, layout, _options, "Alpha trail ribbons");
        if (_additive.Handle == 0)
            _additive = PipelineFactory.Create(gd, layout, _options with { Blend = BlendMode.Additive }, "Additive trail ribbons");
        return (vertexCount, _batcher.Batches.Count);
    }

    public void Record(CommandBuffer cmd)
    {
        var vk = gd.Vk;
        var buffer = _slots[_slotIndex].Buffer!.Handle;
        ulong offset = 0;
        vk.CmdBindVertexBuffers(cmd, 0, 1, in buffer, in offset);
        Pipeline boundPipeline = default;
        DescriptorSet boundTexture = default;
        foreach (var batch in _batcher.Batches)
        {
            var pipeline = debug.SelectEffect(batch.Additive ? _additive : _alpha, layout, _options);
            if (pipeline.Handle != boundPipeline.Handle)
            {
                vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipeline);
                boundPipeline = pipeline;
            }
            var set = _textures[batch.Texture ?? white];
            if (set.Handle != boundTexture.Handle)
            {
                vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, layout, 1, 1, in set, 0, null);
                boundTexture = set;
            }
            var constants = _constants;
            constants.Additive = batch.Additive ? 1 : 0;
            constants.Params.W = batch.Softness;
            vk.CmdPushConstants(cmd, layout, Stages, 0, (uint)sizeof(Constants), &constants);
            vk.CmdDraw(cmd, (uint)batch.Count, 1, (uint)batch.First, 0);
        }
    }

    public void ReleaseViewSlots() => ReleaseSlots(Renderer.FramesInFlight);

    private void ReleaseSlots(int keep)
    {
        for (var i = _slots.Count - 1; i >= keep; i--)
        {
            var slot = _slots[i];
            slot.Buffer?.Dispose();
            foreach (var set in slot.Sets) releaseSet(set);
            _slots.RemoveAt(i);
        }
    }

    public void Dispose()
    {
        ReleaseSlots(0);
        gd.Vk.DestroyPipeline(gd.Device, _alpha, null);
        gd.Vk.DestroyPipeline(gd.Device, _additive, null);
    }
}
