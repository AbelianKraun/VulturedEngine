using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// Draws the trees and bushes of a <see cref="Terrain"/> with one instanced draw per kind and level of
/// detail. Each frame the plants in range and view are copied into an instance buffer; the camera pass and
/// each sun cascade get their own ranges of it, so only plants that can cast a visible shadow are drawn there.
/// </summary>
internal sealed unsafe class VegetationRenderer : IDisposable
{
    /// <summary>Instances one frame can hold, camera and shadow passes together; the rest are dropped.</summary>
    public const int MaxInstances = 200_000;

    private const ShaderStageFlags AllStages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;

    private readonly record struct Range(int Kind, int Lod, uint First, uint Count);

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly PipelineLayout _layout;
    private readonly Pipeline _pipeline;
    private readonly Pipeline _prepass;
    private readonly DebugPipelines _debug;
    private readonly PipelineOptions _options;
    private readonly Pipeline _shadowPipeline;
    private readonly List<GpuBuffer> _instances = [];
    private readonly List<Range> _camera = [];
    private readonly List<Range>[] _shadow = new List<Range>[ShadowCascades.Count];
    private VegetationSet? _set;
    private List<VegetationInstance>[] _cameraLists = [];
    private List<VegetationInstance>[][] _shadowLists = [];
    private int _frame;

    /// <summary>Plants drawn in the camera view last frame.</summary>
    public int Instances { get; private set; }

    public VegetationRenderer(GraphicsDevice gd, PipelineLayout layout, SampleCountFlags samples, DebugPipelines debug)
    {
        _gd = gd;
        _vk = gd.Vk;
        _layout = layout;
        _debug = debug;
        for (var i = 0; i < _shadow.Length; i++) _shadow[i] = [];
        var options = _options = new PipelineOptions(
            "vegetation.vert", "vegetation.frag", VertexInput.InstancedMesh, RenderTarget.HdrFormat, samples,
            CompareOp.Less, DepthWrite: true, CullModeFlags.BackBit);
        _pipeline = PipelineFactory.Create(gd, layout, options);
        _prepass = PipelineFactory.Create(gd, layout, ScreenSpacePasses.PrepassOptions(options), "Vegetation screen-space prepass");
        _shadowPipeline = PipelineFactory.Create(gd, layout, new PipelineOptions(
            "vegetation_shadow.vert", null, VertexInput.InstancedMeshPositionOnly, ColorFormat: null,
            SampleCountFlags.Count1Bit, CompareOp.Less, DepthWrite: true, CullModeFlags.BackBit, DepthBias: true));
        EnsureSlot(Renderer.FramesInFlight - 1);
    }

    private void EnsureSlot(int slot)
    {
        while (_instances.Count <= slot)
            _instances.Add(new GpuBuffer(_gd, (ulong)(MaxInstances * sizeof(VegetationInstance)), BufferUsageFlags.VertexBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"View vegetation slot {_instances.Count}"));
    }

    public void SetSet(VegetationSet? set)
    {
        _set = set;
        var kinds = set?.Kinds.Length ?? 0;
        _cameraLists = [.. Enumerable.Range(0, kinds * 2).Select(_ => new List<VegetationInstance>())];
        _shadowLists = [.. Enumerable.Range(0, ShadowCascades.Count)
            .Select(_ => Enumerable.Range(0, kinds * 2).Select(_ => new List<VegetationInstance>()).ToArray())];
        _camera.Clear();
        foreach (var ranges in _shadow) ranges.Clear();
        Instances = 0;
    }

    /// <summary>Selects the plants each pass draws and writes them to this frame's instance buffer.</summary>
    public void Prepare(int frameIndex, Vector3 cameraPosition, in Frustum view, ReadOnlySpan<Frustum> cascadeViews, float lodBias, float shadowReach)
    {
        _frame = frameIndex;
        _camera.Clear();
        foreach (var ranges in _shadow) ranges.Clear();
        Instances = 0;
        if (_set is not { } set) return;

        foreach (var list in _cameraLists) list.Clear();
        foreach (var lists in _shadowLists) foreach (var list in lists) list.Clear();

        foreach (var cell in set.Cells)
        {
            var cellDistance = Vector3.Distance(cameraPosition, cell.Bounds.Center) - cell.Bounds.Radius;
            var inView = view.Intersects(cell.Bounds);
            var inShadow = false;
            for (var c = 0; c < cascadeViews.Length; c++) inShadow |= cascadeViews[c].Intersects(cell.Bounds);
            if (!inView && !inShadow) continue;

            for (var k = 0; k < set.Kinds.Length; k++)
            {
                var kind = set.Kinds[k];
                if (cell.PerKind[k].Count == 0 || cellDistance > kind.MaxDistance * lodBias) continue;
                var near = set.NearMeshes[k].Bounds;
                foreach (var plant in cell.PerKind[k])
                {
                    var position = new Vector3(plant.PositionYaw.X, plant.PositionYaw.Y, plant.PositionYaw.Z);
                    var scale = plant.ScaleTint.X;
                    // Sway moves the crown sideways, so the culling sphere gets extra reach.
                    var sphere = new BoundingSphere(position + new Vector3(0, near.Center.Y * scale, 0),
                        (near.Radius + kind.MeshHeight * kind.Sway * 2f) * scale);
                    var distance = Vector3.Distance(cameraPosition, position);
                    var lod = distance < kind.LodDistance * lodBias ? 0 : 1;
                    if (inView && distance < kind.MaxDistance * lodBias && view.Intersects(sphere))
                        _cameraLists[k * 2 + lod].Add(plant);
                    if (inShadow && distance < kind.ShadowDistance * shadowReach)
                    {
                        for (var c = 0; c < cascadeViews.Length; c++)
                            if (cascadeViews[c].Intersects(sphere)) _shadowLists[c][k * 2 + lod].Add(plant);
                    }
                }
            }
        }

        EnsureSlot(frameIndex);
        var mapped = (VegetationInstance*)_instances[frameIndex].Map();
        uint written = 0;
        Instances = (int)Write(_cameraLists, _camera, mapped, ref written);
        for (var c = 0; c < ShadowCascades.Count; c++) Write(_shadowLists[c], _shadow[c], mapped, ref written);
    }

    private static uint Write(List<VegetationInstance>[] lists, List<Range> ranges, VegetationInstance* mapped, ref uint written)
    {
        uint total = 0;
        for (var i = 0; i < lists.Length; i++)
        {
            var space = (uint)MaxInstances - written;
            var count = (uint)Math.Min(lists[i].Count, space);
            if (count == 0) continue;
            CollectionsMarshal.AsSpan(lists[i])[..(int)count].CopyTo(new Span<VegetationInstance>(mapped + written, (int)count));
            ranges.Add(new Range(i / 2, i % 2, written, count));
            written += count;
            total += count;
        }
        return total;
    }

    public void Record(CommandBuffer cmd, ref TerrainRenderer.Push push, bool prepass)
    {
        if (_camera.Count == 0 || _set is null) return;
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, prepass ? _prepass : _debug.Select(_pipeline, _layout, _options));
        DrawRanges(cmd, _camera, ref push);
    }

    /// <summary>Draws into one cascade, leaving the plants' shadow pipeline bound.</summary>
    public void RecordShadow(CommandBuffer cmd, int cascade, ref TerrainRenderer.Push push)
    {
        if (_shadow[cascade].Count == 0 || _set is null) return;
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _shadowPipeline);
        push.ShadowCascade = cascade;
        DrawRanges(cmd, _shadow[cascade], ref push);
    }

    private void DrawRanges(CommandBuffer cmd, List<Range> ranges, ref TerrainRenderer.Push push)
    {
        var set = _set!;
        var instances = _instances[_frame].Handle;
        ulong zero = 0;
        _vk.CmdBindVertexBuffers(cmd, 1, 1, in instances, in zero);
        Mesh? bound = null;
        foreach (var (k, lod, first, count) in ranges)
        {
            var kind = set.Kinds[k];
            push.A = new Vector4(kind.TrunkColor, 0);
            push.B = new Vector4(kind.LeafColor, 0);
            push.C = new Vector4(kind.Roughness, kind.Sway, kind.MeshHeight, 0);
            fixed (TerrainRenderer.Push* p = &push)
                _vk.CmdPushConstants(cmd, _layout, AllStages, 0, (uint)sizeof(TerrainRenderer.Push), p);

            var mesh = lod == 0 ? set.NearMeshes[k] : set.FarMeshes[k];
            if (!ReferenceEquals(mesh, bound))
            {
                bound = mesh;
                var vertices = mesh.Vertices.Handle;
                _vk.CmdBindVertexBuffers(cmd, 0, 1, in vertices, in zero);
                _vk.CmdBindIndexBuffer(cmd, mesh.Indices.Handle, 0, IndexType.Uint32);
            }
            _vk.CmdDrawIndexed(cmd, mesh.IndexCount, count, 0, 0, first);
        }
    }

    internal void ReleaseViewSlots()
    {
        while (_instances.Count > Renderer.FramesInFlight)
        {
            var slot = _instances[^1];
            _instances.RemoveAt(_instances.Count - 1);
            slot.Dispose();
        }
    }

    public void Dispose()
    {
        _vk.DestroyPipeline(_gd.Device, _pipeline, null);
        _vk.DestroyPipeline(_gd.Device, _prepass, null);
        _vk.DestroyPipeline(_gd.Device, _shadowPipeline, null);
        foreach (var buffer in _instances) buffer.Dispose();
    }
}
