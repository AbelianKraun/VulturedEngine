using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;

namespace Vultured;

// Vulkan stores its 3x4 transform and packed words in this order on the wire.
[StructLayout(LayoutKind.Sequential)]
internal readonly struct RayInstance(Matrix4x4 world, uint index, byte mask, byte flags, ulong address)
{
    internal readonly Vector4 Row0 = new(world.M11, world.M21, world.M31, world.M41);
    internal readonly Vector4 Row1 = new(world.M12, world.M22, world.M32, world.M42);
    internal readonly Vector4 Row2 = new(world.M13, world.M23, world.M33, world.M43);
    internal readonly uint IndexAndMask = Pack(index, mask);
    internal readonly uint OffsetAndFlags = (uint)flags << 24;
    internal readonly ulong Address = address;

    private static uint Pack(uint index, byte mask)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, 0x00ff_ffffu);
        return index | ((uint)mask << 24);
    }
}

internal sealed unsafe class RayGeometry : IDisposable
{
    internal const BufferUsageFlags BuildInput = BufferUsageFlags.ShaderDeviceAddressBit
        | BufferUsageFlags.AccelerationStructureBuildInputReadOnlyBitKhr;
    private const MemoryPropertyFlags HostMemory = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
    private const PipelineStageFlags2 BuildStage = PipelineStageFlags2.AccelerationStructureBuildBitKhr;
    private const AccessFlags2 AsRead = AccessFlags2.AccelerationStructureReadBitKhr;
    private const AccessFlags2 AsWrite = AccessFlags2.AccelerationStructureWriteBitKhr;

    private sealed class Structure(RayGeometry owner, ulong size, string name) : IDisposable
    {
        private readonly GpuBuffer _storage = new(owner._gd, size, BufferUsageFlags.AccelerationStructureStorageBitKhr
            | BufferUsageFlags.ShaderDeviceAddressBit, MemoryPropertyFlags.DeviceLocalBit, name + " storage");
        public string Name { get; } = name;
        public ulong Size { get; } = size;
        public AccelerationStructureKHR Handle { get; } = default;
        public ulong Address { get; }
        public QueryPool CompactionQuery { get; set; }
        public int CompactionSlot { get; set; }
        public long Version { get; set; }
        public long Topology { get; set; }

        public Structure(RayGeometry owner, ulong size, AccelerationStructureTypeKHR type, string name, bool address)
            : this(owner, size, name)
        {
            var info = new AccelerationStructureCreateInfoKHR
            {
                SType = StructureType.AccelerationStructureCreateInfoKhr, Buffer = _storage.Handle, Size = size, Type = type,
            };
            try
            {
                owner._as.CreateAccelerationStructure(owner._gd.Device, &info, null, out var handle)
                    .ThrowOnError("vkCreateAccelerationStructureKHR");
                Handle = handle;
                owner._gd.SetName(ObjectType.AccelerationStructureKhr, Handle.Handle, name);
                if (address)
                {
                    var addressInfo = new AccelerationStructureDeviceAddressInfoKHR
                    {
                        SType = StructureType.AccelerationStructureDeviceAddressInfoKhr, AccelerationStructure = Handle,
                    };
                    Address = owner._as.GetAccelerationStructureDeviceAddress(owner._gd.Device, &addressInfo);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            var handle = Handle;
            var query = CompactionQuery;
            owner._gd.DeferDestroy(() =>
            {
                if (query.Handle != 0) owner._vk.DestroyQueryPool(owner._gd.Device, query, null);
                if (handle.Handle != 0) owner._as.DestroyAccelerationStructure(owner._gd.Device, handle, null);
            });
            _storage.Dispose();
        }
    }

    private sealed class Frame
    {
        public readonly Dictionary<(DeformedMesh, int Lod), Structure> Deformed = [];
        public GpuBuffer? Scratch;
        public GpuBuffer? Instances;
        public Structure? Top;
    }

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly KhrAccelerationStructure _as;
    private readonly Frame[] _frames;
    private readonly Dictionary<(DeformedMesh, int Lod), Structure> _static = [];
    private readonly HashSet<(DeformedMesh, int Lod)> _used = [];
    private readonly List<(DeformedMesh, int Lod)> _retired = [];
    private readonly List<RayInstance> _instances = [];
    private int _nextBottom;

    public RayGeometry(GraphicsDevice gd)
    {
        _gd = gd;
        _vk = gd.Vk;
        _as = gd.AccelerationStructures!;
        _frames = Enumerable.Range(0, Renderer.FramesInFlight).Select(_ => new Frame()).ToArray();
    }

    internal static BufferUsageFlags Usage(GraphicsDevice gd) =>
        gd.SupportsRayQuery ? BuildInput | BufferUsageFlags.StorageBufferBit : BufferUsageFlags.None;

    public static bool Includes(in RenderItem item) =>
        item.RayMask != 0 && item.Material.AlphaMode == AlphaMode.Opaque && item.Mesh.IndexCount >= 3
        && float.IsFinite(item.Transform.GetDeterminant()) && item.Transform.GetDeterminant() != 0;

    public AccelerationStructureKHR Top(int slot) => _frames[slot].Top?.Handle ?? default;

    public void Record(CommandBuffer cmd, int slot, ReadOnlySpan<RenderItem> items, SkinningPass skinning,
        RayMaterialTable? materials, double seconds, GpuProfiler profiler)
    {
        var frame = _frames[slot];
        _used.Clear();
        _instances.Clear();
        materials?.Begin();
        Barrier(cmd, PipelineStageFlags2.TransferBit | PipelineStageFlags2.ComputeShaderBit,
            AccessFlags2.TransferWriteBit | AccessFlags2.ShaderStorageWriteBit,
            BuildStage | PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderReadBit);

        foreach (ref readonly var item in items)
        {
            if (!Includes(in item)) continue;
            if ((ulong)_instances.Count >= _gd.AccelerationStructureLimits.MaxInstanceCount ||
                _instances.Count == (materials is null ? 0x01000000 : RayMaterialTable.MaxInstances))
                break;
            // Rays meet the level that is drawn: against another one a surface would shadow itself.
            var key = (item.Deformed, Math.Min(item.Lod, item.Mesh.Lods.Count));
            var deformed = item.Mesh.IsDynamic || item.IsDeformed;
            var entries = deformed ? frame.Deformed : _static;
            if (_used.Add(key))
            {
                entries.TryGetValue(key, out var bottom);
                if (bottom is not null && !deformed && bottom.Version != item.Mesh.VertexVersion)
                {
                    // An edited static mesh: other frames in flight may still trace the old structure, so build a new one.
                    entries.Remove(key);
                    bottom.Dispose();
                    bottom = null;
                }
                if (bottom is null || (deformed && (item.IsDeformed || item.Mesh.VertexVersion != bottom.Version)))
                {
                    var vertexAddress = VertexAddress(slot, in item, skinning);
                    // Moved vertices refit the structure; a new vertex count or new triangles rebuild it.
                    var refit = bottom is not null && bottom.Topology == item.Mesh.TopologyVersion;
                    entries[key] = BuildBottom(cmd, frame, slot, item.Mesh, item.Lod, vertexAddress, deformed, bottom, refit, profiler);
                }
                else if (bottom.CompactionQuery.Handle != 0 && bottom.CompactionSlot == slot)
                    entries[key] = Compact(cmd, bottom, profiler);
            }

            // Cull-disable makes thin surfaces visible to queries from either side.
            _instances.Add(new RayInstance(item.Transform, (uint)_instances.Count, item.RayMask,
                (byte)GeometryInstanceFlagsKHR.TriangleFacingCullDisableBitKhr, entries[key].Address));
            if (materials is not null)
                materials.Add(in item, item.Mapping(seconds), VertexAddress(slot, in item, skinning), IndexAddress(slot, item.Mesh, item.Lod));
        }
        materials?.Upload(slot);
        RetireUnused(_static);
        RetireUnused(frame.Deformed);

        var bytes = (ulong)Math.Max(1, _instances.Count) * (uint)sizeof(RayInstance);
        EnsureBuffer(ref frame.Instances, bytes, BuildInput, HostMemory, $"RT instances {slot}");
        frame.Instances!.Write<RayInstance>(CollectionsMarshal.AsSpan(_instances));
        var geometry = new AccelerationStructureGeometryKHR
        {
            SType = StructureType.AccelerationStructureGeometryKhr,
            GeometryType = GeometryTypeKHR.InstancesKhr,
            Geometry = new AccelerationStructureGeometryDataKHR
            {
                Instances = new AccelerationStructureGeometryInstancesDataKHR
                {
                    SType = StructureType.AccelerationStructureGeometryInstancesDataKhr,
                    Data = new DeviceOrHostAddressConstKHR { DeviceAddress = frame.Instances.DeviceAddress },
                },
            },
        };
        frame.Top = Build(cmd, frame, &geometry, (uint)_instances.Count, AccelerationStructureTypeKHR.TopLevelKhr,
            BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr, frame.Top, $"RT TLAS {slot}", false, profiler, "RT TLAS build");
        Barrier(cmd, BuildStage, AsWrite, PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.FragmentShaderBit, AsRead);
    }

    private static ulong VertexAddress(int slot, in RenderItem item, SkinningPass skinning) =>
        !item.IsDeformed ? item.Mesh.VertexBufferFor(slot).DeviceAddress : skinning.VertexAddress(slot, in item);

    private static ulong IndexAddress(int slot, Mesh mesh, int lod) =>
        mesh.IndexBufferFor(slot).DeviceAddress + mesh.Range(lod).First * sizeof(uint);

    private Structure BuildBottom(CommandBuffer cmd, Frame frame, int slot, Mesh mesh, int lod, ulong vertices, bool deformed,
        Structure? bottom, bool refit, GpuProfiler profiler)
    {
        var geometry = new AccelerationStructureGeometryKHR
        {
            SType = StructureType.AccelerationStructureGeometryKhr,
            GeometryType = GeometryTypeKHR.TrianglesKhr,
            Flags = GeometryFlagsKHR.OpaqueBitKhr,
            Geometry = new AccelerationStructureGeometryDataKHR
            {
                Triangles = new AccelerationStructureGeometryTrianglesDataKHR
                {
                    SType = StructureType.AccelerationStructureGeometryTrianglesDataKhr,
                    VertexFormat = Format.R32G32B32Sfloat,
                    VertexData = new DeviceOrHostAddressConstKHR { DeviceAddress = vertices },
                    VertexStride = (uint)sizeof(Vertex),
                    MaxVertex = (uint)mesh.VertexCount - 1,
                    IndexType = IndexType.Uint32,
                    IndexData = new DeviceOrHostAddressConstKHR { DeviceAddress = IndexAddress(slot, mesh, lod) },
                },
            },
        };
        var flags = deformed
            ? BuildAccelerationStructureFlagsKHR.AllowUpdateBitKhr | BuildAccelerationStructureFlagsKHR.PreferFastBuildBitKhr
            : BuildAccelerationStructureFlagsKHR.AllowCompactionBitKhr | BuildAccelerationStructureFlagsKHR.PreferFastTraceBitKhr;
        bottom = Build(cmd, frame, &geometry, mesh.Range(lod).Count / 3, AccelerationStructureTypeKHR.BottomLevelKhr,
            flags, bottom, bottom?.Name ?? $"RT BLAS {++_nextBottom}", refit, profiler,
            refit ? "RT BLAS refit" : "RT BLAS build");
        bottom.Version = mesh.VertexVersion;
        bottom.Topology = mesh.TopologyVersion;
        if (deformed) return bottom;

        var query = new QueryPoolCreateInfo
        {
            SType = StructureType.QueryPoolCreateInfo, QueryType = QueryType.AccelerationStructureCompactedSizeKhr, QueryCount = 1,
        };
        _vk.CreateQueryPool(_gd.Device, in query, null, out var pool).ThrowOnError("vkCreateQueryPool (BLAS compaction)");
        bottom.CompactionQuery = pool;
        bottom.CompactionSlot = slot;
        _gd.SetName(ObjectType.QueryPool, pool.Handle, bottom.Name + " compacted size");
        _vk.CmdResetQueryPool(cmd, pool, 0, 1);
        var handle = bottom.Handle;
        _as.CmdWriteAccelerationStructuresProperties(cmd, 1, &handle, query.QueryType, pool, 0);
        return bottom;
    }

    private Structure Build(CommandBuffer cmd, Frame frame, AccelerationStructureGeometryKHR* geometry, uint count,
        AccelerationStructureTypeKHR type, BuildAccelerationStructureFlagsKHR flags, Structure? destination,
        string name, bool update, GpuProfiler profiler, string timing)
    {
        var info = new AccelerationStructureBuildGeometryInfoKHR
        {
            SType = StructureType.AccelerationStructureBuildGeometryInfoKhr, Type = type, Flags = flags,
            Mode = update ? BuildAccelerationStructureModeKHR.UpdateKhr : BuildAccelerationStructureModeKHR.BuildKhr,
            GeometryCount = 1, PGeometries = geometry,
        };
        var sizes = new AccelerationStructureBuildSizesInfoKHR { SType = StructureType.AccelerationStructureBuildSizesInfoKhr };
        _as.GetAccelerationStructureBuildSizes(_gd.Device, AccelerationStructureBuildTypeKHR.DeviceKhr, &info, &count, &sizes);
        if (destination is null || destination.Size < sizes.AccelerationStructureSize)
        {
            destination?.Dispose();
            destination = new Structure(this, sizes.AccelerationStructureSize, type, name,
                address: type == AccelerationStructureTypeKHR.BottomLevelKhr);
        }
        var alignment = (ulong)_gd.AccelerationStructureLimits.MinAccelerationStructureScratchOffsetAlignment;
        var scratch = update ? sizes.UpdateScratchSize : sizes.BuildScratchSize;
        EnsureBuffer(ref frame.Scratch, Math.Max(1, scratch) + alignment - 1,
            BufferUsageFlags.StorageBufferBit | BufferUsageFlags.ShaderDeviceAddressBit,
            MemoryPropertyFlags.DeviceLocalBit, "RT build scratch");
        info.DstAccelerationStructure = destination.Handle;
        if (update) info.SrcAccelerationStructure = destination.Handle;
        info.ScratchData.DeviceAddress = (frame.Scratch!.DeviceAddress + alignment - 1) & ~(alignment - 1);
        var range = new AccelerationStructureBuildRangeInfoKHR { PrimitiveCount = count };
        var ranges = &range;
        var scope = profiler.Begin(cmd, timing, includeWarmup: type == AccelerationStructureTypeKHR.BottomLevelKhr && !update);
        _as.CmdBuildAccelerationStructures(cmd, 1, &info, &ranges);
        profiler.End(cmd, scope);
        Barrier(cmd, BuildStage, AsWrite, BuildStage, AsRead | AsWrite);
        return destination;
    }

    private Structure Compact(CommandBuffer cmd, Structure bottom, GpuProfiler profiler)
    {
        ulong size = 0;
        _vk.GetQueryPoolResults(_gd.Device, bottom.CompactionQuery, 0, 1, sizeof(ulong), &size,
            sizeof(ulong), QueryResultFlags.Result64Bit).ThrowOnError("vkGetQueryPoolResults (BLAS compaction)");
        if (size == 0 || size >= bottom.Size)
        {
            _vk.DestroyQueryPool(_gd.Device, bottom.CompactionQuery, null);
            bottom.CompactionQuery = default;
            return bottom;
        }
        var compact = new Structure(this, size, AccelerationStructureTypeKHR.BottomLevelKhr, bottom.Name + " compact", address: true);
        var copy = new CopyAccelerationStructureInfoKHR
        {
            SType = StructureType.CopyAccelerationStructureInfoKhr, Src = bottom.Handle, Dst = compact.Handle,
            Mode = CopyAccelerationStructureModeKHR.CompactKhr,
        };
        var scope = profiler.Begin(cmd, "RT BLAS compact", includeWarmup: true);
        _as.CmdCopyAccelerationStructure(cmd, &copy);
        profiler.End(cmd, scope);
        Barrier(cmd, BuildStage, AsWrite, BuildStage, AsRead | AsWrite);
        compact.Version = bottom.Version;
        compact.Topology = bottom.Topology;
        bottom.Dispose();
        return compact;
    }

    private void RetireUnused(Dictionary<(DeformedMesh, int Lod), Structure> entries)
    {
        _retired.Clear();
        foreach (var key in entries.Keys)
            if (!_used.Contains(key)) _retired.Add(key);
        foreach (var key in _retired)
        {
            entries.Remove(key, out var bottom);
            bottom!.Dispose();
        }
    }

    private void EnsureBuffer(ref GpuBuffer? buffer, ulong size, BufferUsageFlags usage, MemoryPropertyFlags memory, string name)
    {
        if (buffer is not null && buffer.Size >= size) return;
        var old = buffer;
        buffer = new GpuBuffer(_gd, Math.Max(size, 2 * (old?.Size ?? 0)), usage, memory, name);
        old?.Dispose();
    }

    private void Barrier(CommandBuffer cmd, PipelineStageFlags2 source, AccessFlags2 sourceAccess,
        PipelineStageFlags2 destination, AccessFlags2 destinationAccess)
    {
        var barrier = new MemoryBarrier2(StructureType.MemoryBarrier2, srcStageMask: source, srcAccessMask: sourceAccess,
            dstStageMask: destination, dstAccessMask: destinationAccess);
        var dependency = new DependencyInfo(StructureType.DependencyInfo, memoryBarrierCount: 1, pMemoryBarriers: &barrier);
        _vk.CmdPipelineBarrier2(cmd, in dependency);
    }

    public void Dispose()
    {
        foreach (var bottom in _static.Values) bottom.Dispose();
        _static.Clear();
        foreach (var frame in _frames)
        {
            foreach (var bottom in frame.Deformed.Values) bottom.Dispose();
            frame.Deformed.Clear();
            frame.Top?.Dispose();
            frame.Instances?.Dispose();
            frame.Scratch?.Dispose();
        }
    }
}
