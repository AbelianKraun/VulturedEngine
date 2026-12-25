using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>Updates trampling once per frame and builds indirect blade draws for each view.</summary>
internal sealed unsafe class GrassFieldRenderer : IDisposable
{
    private const int BladeStride = 24;
    private const int CommandBytes = 16;
    private const int CommandWords = 16;
    private const int SettingsVectors = 10;
    private const int CachedTileSideLimit = 512;
    private const ShaderStageFlags GraphicsStages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;
    private const BufferUsageFlags Storage = BufferUsageFlags.StorageBufferBit;
    private const MemoryPropertyFlags Host = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit;
    private const MemoryPropertyFlags Local = MemoryPropertyFlags.DeviceLocalBit;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ViewPush(Matrix4x4 Projection, Vector4 Eye, Vector4 Wind, int TileX, int TileZ, int HiZ, int Padding);

    private sealed class FrameSlot(GraphicsDevice device) : IDisposable
    {
        public readonly GpuBuffer Settings = new(device, (ulong)(SettingsVectors + 2 * GrassFieldMath.MaxSources) * 16 + (ulong)sizeof(WindField),
            BufferUsageFlags.UniformBufferBit, Host, "Grass field settings");
        public readonly GpuBuffer Counts = new(device, CommandWords * 4, BufferUsageFlags.TransferDstBit, Host, "Grass LOD readback");
        public readonly List<(DescriptorPool Pool, DescriptorSet Set)> Descriptors = [];
        public int Used;
        public bool HasCounts;

        public void Dispose()
        {
            Settings.Dispose();
            Counts.Dispose();
            foreach (var (pool, _) in Descriptors)
                device.DeferDestroy(() => device.Vk.DestroyDescriptorPool(device.Device, pool, null));
        }
    }

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly PipelineLayout _graphicsLayout, _computeLayout;
    private readonly DescriptorSetLayout _descriptorLayout;
    private readonly Pipeline _generate, _trample, _graphics, _prepass, _cards, _cardsPrepass;
    private readonly FrameSlot[] _slots;
    private readonly GpuBuffer _commands;
    private readonly Texture _white;
    private readonly Dictionary<Node, Vector3> _lastContacts = [];
    private readonly HashSet<Node> _activeContacts = [];
    private Terrain? _terrain;
    private GrassFieldMap? _map;
    private (int Cut, int Bare) _holesVersion;
    private readonly TexelRegions _changedHeights = new();
    private readonly GpuPatch _heightPatch;
    private GpuBuffer? _terrainData, _trail, _blades;
    private FrameSlot? _frame;
    private int _tileSide, _trailSide, _capacity;
    private bool _clearTrail, _hasTrail, _ready;
    private Vector4 _drawSettings;

    public (int Near, int Mid, int Far) Counts { get; private set; }
    public int OccludedTiles { get; private set; }

    private readonly DebugPipelines _debug;
    private readonly PipelineOptions _options, _cardOptions;

    public GrassFieldRenderer(GraphicsDevice gd, PipelineLayout graphicsLayout, SampleCountFlags samples, DebugPipelines debug)
    {
        _gd = gd;
        _vk = gd.Vk;
        _graphicsLayout = graphicsLayout;
        _debug = debug;
        var bindings = stackalloc DescriptorSetLayoutBinding[7];
        bindings[0] = new(0, DescriptorType.UniformBuffer, 1, ShaderStageFlags.ComputeBit);
        for (uint i = 1; i <= 4; i++) bindings[i] = new(i, DescriptorType.StorageBuffer, 1, ShaderStageFlags.ComputeBit);
        for (uint i = 5; i <= 6; i++) bindings[i] = new(i, DescriptorType.CombinedImageSampler, 1, ShaderStageFlags.ComputeBit);
        var setInfo = new DescriptorSetLayoutCreateInfo(StructureType.DescriptorSetLayoutCreateInfo, bindingCount: 7, pBindings: bindings);
        _vk.CreateDescriptorSetLayout(gd.Device, in setInfo, null, out _descriptorLayout).ThrowOnError("Grass descriptor layout");
        var setLayout = _descriptorLayout;
        var push = new PushConstantRange(ShaderStageFlags.ComputeBit, 0, (uint)sizeof(ViewPush));
        var layoutInfo = new PipelineLayoutCreateInfo(StructureType.PipelineLayoutCreateInfo,
            setLayoutCount: 1, pSetLayouts: &setLayout, pushConstantRangeCount: 1, pPushConstantRanges: &push);
        _vk.CreatePipelineLayout(gd.Device, in layoutInfo, null, out _computeLayout).ThrowOnError("Grass compute layout");
        _gd.SetName(_descriptorLayout, "Grass field descriptors");
        _gd.SetName(_computeLayout, "Grass field compute layout");
        _generate = PipelineFactory.CreateCompute(gd, _computeLayout, "grass_field.comp");
        _trample = PipelineFactory.CreateCompute(gd, _computeLayout, "grass_trample.comp");

        var options = _options = new PipelineOptions("grass_field.vert", "grass_field.frag", VertexInput.GrassFieldInstance,
            RenderTarget.HdrFormat, samples, CompareOp.Less, DepthWrite: true, CullModeFlags.None,
            Topology: PrimitiveTopology.TriangleStrip);
        _graphics = PipelineFactory.Create(gd, graphicsLayout, options, "Grass field");
        _prepass = PipelineFactory.Create(gd, graphicsLayout, ScreenSpacePasses.PrepassOptions(options), "Grass field prepass");
        var cards = _cardOptions = options with { FragmentShader = "grass_cards.frag" };
        _cards = PipelineFactory.Create(gd, graphicsLayout, cards, "Grass cards");
        _cardsPrepass = PipelineFactory.Create(gd, graphicsLayout, ScreenSpacePasses.PrepassOptions(cards), "Grass cards prepass");
        _slots = Enumerable.Range(0, Renderer.FramesInFlight).Select(_ => new FrameSlot(gd)).ToArray();
        _heightPatch = new GpuPatch(gd, "Grass terrain heights");
        _white = new Texture(gd, 1, 1, [255, 255, 255, 255], srgb: false, "Grass depth stand-in");
        _commands = new GpuBuffer(gd, CommandWords * 4,
            Storage | BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit,
            Local, "Grass indirect commands");
    }

    public void SetTerrain(Terrain? terrain)
    {
        if (_terrain is not null) _terrain.HeightsChanged -= OnHeightsChanged;
        _terrain = terrain;
        if (terrain is not null) terrain.HeightsChanged += OnHeightsChanged;
        _changedHeights.Take();
        _terrainData?.Dispose();
        _terrainData = null;
        _trail?.Dispose();
        _trail = null;
        _blades?.Dispose();
        _blades = null;
        _map = null;
        _lastContacts.Clear();
        _clearTrail = true;
        _hasTrail = false;
        Counts = default;
        OccludedTiles = 0;
        foreach (var slot in _slots) slot.HasCounts = false;
    }

    public void BeginFrame(CommandBuffer cmd, int frameIndex, GrassSettings? settings,
        IReadOnlyDictionary<Node, GrassInteraction>? sources, float delta, in WindField wind, GpuProfiler profiler)
    {
        _ready = false;
        if (settings is not { GpuDriven: true, Density: > 0, MaxDistance: > 0 } || _terrain is not { } terrain)
        {
            if (_terrainData is not null) SetTerrain(_terrain);
            return;
        }

        var scope = profiler.Begin(cmd, "Grass interaction");
        var frame = _frame = _slots[frameIndex];
        frame.Used = 0;
        if (frame.HasCounts)
        {
            var read = (uint*)frame.Counts.Map();
            Counts = ((int)read[1], (int)read[5], (int)read[9]);
            OccludedTiles = (int)read[13];
        }
        frame.HasCounts = false;
        var field = terrain.Heightfield;
        _tileSide = (int)MathF.Ceiling(field.WorldSize / GrassFieldMath.TileSize);
        _trailSide = (int)Math.Clamp(MathF.Ceiling(field.WorldSize * 2), 32, 1024);
        if (_terrainData is null || !ReferenceEquals(_map, settings.FieldMap) || _holesVersion != (field.Holes.Version, field.BareVersion))
        {
            UploadTerrainData(field, settings.FieldMap);
            Barrier(cmd, PipelineStageFlags2.TransferBit, AccessFlags2.TransferWriteBit,
                PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderStorageReadBit);
        }
        else if (!_changedHeights.IsEmpty) PatchHeights(cmd, frameIndex, field);
        _changedHeights.Take();
        _trail ??= new GpuBuffer(_gd, (ulong)_trailSide * (uint)_trailSide * 4, Storage | BufferUsageFlags.TransferDstBit,
            Local, "Grass trampling field");
        var limit = Math.Clamp(settings.MaxInstances, 1, GrassFieldMath.MaxBlades);
        if (_blades is null || limit > _capacity)
        {
            _capacity = limit;
            _blades?.Dispose();
            _blades = new GpuBuffer(_gd, (ulong)_capacity * BladeStride * 3, Storage | BufferUsageFlags.VertexBufferBit,
                Local, "Grass compacted LOD instances");
        }

        var config = new Span<Vector4>(frame.Settings.Map(), SettingsVectors + 2 * GrassFieldMath.MaxSources);
        var sourceCount = WriteSources(config[SettingsVectors..], sources);
        var maxDistance = Math.Min(settings.MaxDistance, 1000);
        var near = Math.Clamp(settings.NearLodDistance, 0, maxDistance);
        var far = Math.Clamp(settings.FarLodDistance, near, maxDistance);
        var height = Math.Clamp(settings.MaxBladeHeight, 0, 10);
        var maxScale = MathF.Max(Scale(settings.ShortGrass), MathF.Max(Scale(settings.TallGrass), Scale(settings.Flowers)));
        var width = Math.Clamp(settings.BladeWidth, 0.001f, 1);
        config[0] = new(field.Origin.X, field.Origin.Y, field.WorldSize, field.CellSize);
        config[1] = new(field.Samples, _tileSide, _map?.Resolution ?? 1, _trailSide);
        config[2] = new(Math.Min(settings.Density, 128), Math.Clamp(settings.Layer, 0, terrain.Splat.LayerCount - 1),
            Math.Clamp(settings.MinWeight, 0, 1), MathF.Tan(Math.Clamp(settings.MaxSlopeDegrees, 0, 89.9f) * MathF.PI / 180));
        config[3] = new(near, far, Math.Clamp(settings.LodTransition, 0.01f, MathF.Max(far - near, 0.01f)), maxDistance);
        config[4] = new(Math.Clamp(settings.FullDensityDistance, 0, maxDistance), Math.Clamp(settings.MinBladeHeight, 0, height),
            height, width);
        config[5] = new(limit, _capacity, BitConverter.Int32BitsToSingle(settings.Seed), sourceCount);
        config[6] = Species(settings.ShortGrass) with { W = field.Holes.Count > 0 || field.HasBare ? 1 : 0 };
        config[7] = Species(settings.TallGrass);
        config[8] = Species(settings.Flowers);
        config[9] = new(GrassFieldMath.Recovery(delta, settings.RecoveryHalfLife), 2 * height * maxScale,
            Math.Clamp(settings.WindStrength, 0, 4), Math.Clamp(settings.GustStrength, 0, 2));
        MemoryMarshal.Write(new Span<byte>((byte*)frame.Settings.Map() + config.Length * 16, sizeof(WindField)), in wind);
        _drawSettings = new(width, settings.ShowLod ? 1 : 0, 0, 0);

        if (_clearTrail)
        {
            _vk.CmdFillBuffer(cmd, _trail.Handle, 0, _trail.Size, 0);
            Barrier(cmd, PipelineStageFlags2.TransferBit, AccessFlags2.TransferWriteBit,
                PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderStorageReadBit | AccessFlags2.ShaderStorageWriteBit);
            _clearTrail = false;
        }
        _hasTrail |= sourceCount > 0;
        if (_hasTrail && (delta > 0 || sourceCount > 0))
        {
            Barrier(cmd, PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderStorageReadBit | AccessFlags2.ShaderStorageWriteBit,
                PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderStorageReadBit | AccessFlags2.ShaderStorageWriteBit);
            Bind(cmd, _trample, default, default);
            _vk.CmdDispatch(cmd, (uint)(_trailSide + 7) / 8, (uint)(_trailSide + 7) / 8, 1);
            Barrier(cmd, PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderStorageWriteBit,
                PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderStorageReadBit);
        }
        profiler.End(cmd, scope);

        static float Scale(GrassSpecies species) => Math.Clamp(species.HeightScale, 0, 4);
        static Vector4 Species(GrassSpecies species)
        {
            var color = Vector3.Clamp(species.Color, Vector3.Zero, Vector3.One);
            var rgb = (uint)(color.X * 255) | ((uint)(color.Y * 255) << 8) | ((uint)(color.Z * 255) << 16);
            return new(BitConverter.UInt32BitsToSingle(rgb), Scale(species), Math.Clamp(species.Weight, 0, 10), 0);
        }
    }

    private int WriteSources(Span<Vector4> target, IReadOnlyDictionary<Node, GrassInteraction>? sources)
    {
        _activeContacts.Clear();
        var count = 0;
        if (sources is not null)
        foreach (var (node, settings) in sources)
        {
            if (node.Parent is null || !(settings.Radius > 0 && settings.Strength > 0)) continue;
            var position = node.WorldMatrix.Translation + settings.Offset;
            var radius = Math.Clamp(settings.Radius, 0.05f, 20);
            if (!_lastContacts.TryGetValue(node, out var previous) ||
                Vector3.DistanceSquared(previous, position) > MathF.Pow(MathF.Max(10, radius * 8), 2))
                previous = position;
            _activeContacts.Add(node);
            _lastContacts[node] = position;
            target[2 * count] = new(position, radius);
            target[2 * count + 1] = new(previous, Math.Clamp(settings.Strength, 0, 1));
            if (++count == GrassFieldMath.MaxSources) break;
        }
        foreach (var node in _lastContacts.Keys)
            if (!_activeContacts.Contains(node)) _lastContacts.Remove(node);
        return count;
    }

    private void OnHeightsChanged(TexelRect samples) => _changedHeights.Add(samples);

    /// <summary>Rewrites the changed rows and the height bounds of the tiles they lie in.</summary>
    private void PatchHeights(CommandBuffer cmd, int frameIndex, Heightfield field)
    {
        var changed = _changedHeights.Take();
        // Two regions may share a tile, which is written once.
        var tiles = new SortedSet<int>();
        var perTile = GrassFieldMath.TileSize / field.CellSize;
        if (_tileSide <= CachedTileSideLimit)
            foreach (var rect in changed)
            {
                int x0 = Math.Max((int)((rect.X - 1) / perTile), 0), x1 = Math.Min((int)((rect.X + rect.Width) / perTile), _tileSide - 1);
                int z0 = Math.Max((int)((rect.Y - 1) / perTile), 0), z1 = Math.Min((int)((rect.Y + rect.Height) / perTile), _tileSide - 1);
                for (var z = z0; z <= z1; z++)
                for (var x = x0; x <= x1; x++) tiles.Add(z * _tileSide + x);
            }
        _heightPatch.Begin(frameIndex, changed.Sum(static rect => rect.Width * rect.Height) * 4 + tiles.Count * 8);
        foreach (var rect in changed)
            for (var z = rect.Y; z < rect.Y + rect.Height; z++)
            {
                var first = z * field.Samples + rect.X;
                _heightPatch.Add(MemoryMarshal.AsBytes(field.Heights.Slice(first, rect.Width)), (ulong)first * 4);
            }
        foreach (var tile in tiles)
        {
            var bounds = GrassFieldMath.HeightBounds(field, tile % _tileSide, tile / _tileSide) is var (low, high) ? new Vector2(low, high) : default;
            _heightPatch.Add(MemoryMarshal.AsBytes(new ReadOnlySpan<Vector2>(in bounds)), (ulong)(field.Heights.Length + 2 * tile) * 4);
        }
        _heightPatch.Record(cmd, _terrainData!.Handle, PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderStorageReadBit);
    }

    private void UploadTerrainData(Heightfield field, GrassFieldMap? map)
    {
        if (map is not null) GrassFieldMath.ValidateMap(map);
        var heights = MemoryMarshal.Cast<float, uint>(field.Heights);
        var tiles = _tileSide <= CachedTileSideLimit ? _tileSide * _tileSide : 0;
        var texels = (map?.Resolution ?? 1) * (map?.Resolution ?? 1);
        var (holes, cellsPerSide) = (field.Holes, field.Samples - 1);
        var bare = holes.Count > 0 || field.HasBare;
        var holeStart = heights.Length + 2 * (tiles + texels);
        var data = new uint[holeStart + (bare ? (cellsPerSide * cellsPerSide + 31) / 32 : 0)];
        for (var z = 0; bare && z < cellsPerSide; z++)
        for (var x = 0; x < cellsPerSide; x++)
            if (holes[x, z] || field.IsBare(x, z)) data[holeStart + (z * cellsPerSide + x >> 5)] |= 1u << (z * cellsPerSide + x & 31);
        heights.CopyTo(data);
        for (var i = 0; i < tiles; i++)
        {
            var (min, max) = GrassFieldMath.HeightBounds(field, i % _tileSide, i / _tileSide);
            var offset = heights.Length + 2 * i;
            data[offset] = BitConverter.SingleToUInt32Bits(min);
            data[offset + 1] = BitConverter.SingleToUInt32Bits(max);
        }
        for (var i = 0; i < texels; i++)
        {
            var offset = heights.Length + 2 * (tiles + i);
            data[offset] = (uint)(map?.Density?[i] ?? 255) | ((uint)(map?.Height?[i] ?? 128) << 8) |
                ((uint)(map?.Species?[i] ?? 0) << 16);
            var rgb = map?.ColorRgb;
            data[offset + 1] = rgb is null ? 0xFFFFFFu : (uint)rgb[3 * i] | ((uint)rgb[3 * i + 1] << 8) |
                ((uint)rgb[3 * i + 2] << 16);
        }
        var buffer = GpuBuffer.CreateWithData<uint>(_gd, data, Storage, "Grass terrain maps and tile height bounds");
        _terrainData?.Dispose();
        _terrainData = buffer;
        _map = map;
        _holesVersion = (holes.Version, field.BareVersion);
    }

    public void RecordGeneration(CommandBuffer cmd, in Matrix4x4 projection, Vector3 eye, Vector4 wind, float distance,
        ImageView hiZ, Sampler sampler, bool readCounts, GpuProfiler profiler)
    {
        _ready = false;
        if (_frame is not { } frame || _terrainData is null || _terrain is not { } terrain) return;
        var tiles = GrassFieldMath.Tiles(terrain.Heightfield, eye, Math.Min(distance, 1000) + 2 * GrassFieldMath.TileSize, _tileSide);
        if (tiles.Width == 0 || tiles.Height == 0) return;
        var scope = profiler.Begin(cmd, "Grass generate and cull");
        Barrier(cmd, PipelineStageFlags2.VertexInputBit | PipelineStageFlags2.DrawIndirectBit |
            PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.TransferBit,
            AccessFlags2.VertexAttributeReadBit | AccessFlags2.IndirectCommandReadBit | AccessFlags2.ShaderStorageWriteBit |
            AccessFlags2.TransferReadBit | AccessFlags2.TransferWriteBit,
            PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.TransferBit,
            AccessFlags2.ShaderStorageWriteBit | AccessFlags2.TransferWriteBit);

        // Non-indexed strips: full curve, simplified curve, and a camera-facing card.
        var commands = stackalloc uint[CommandWords] { 7, 0, 0, 0, 5, 0, 0, 0, 4, 0, 0, 0, 0, 0, 0, 0 };
        _vk.CmdUpdateBuffer(cmd, _commands.Handle, 0, CommandWords * 4, commands);
        Barrier(cmd, PipelineStageFlags2.TransferBit, AccessFlags2.TransferWriteBit,
            PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderStorageReadBit | AccessFlags2.ShaderStorageWriteBit);
        Bind(cmd, _generate, hiZ, sampler);
        var push = new ViewPush(projection, new Vector4(eye, 0), wind, tiles.X, tiles.Z, hiZ.Handle != 0 ? 1 : 0, 0);
        _vk.CmdPushConstants(cmd, _computeLayout, ShaderStageFlags.ComputeBit, 0, (uint)sizeof(ViewPush), &push);
        _vk.CmdDispatch(cmd, (uint)tiles.Width, (uint)tiles.Height, 1);
        Barrier(cmd, PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderStorageWriteBit,
            PipelineStageFlags2.DrawIndirectBit | PipelineStageFlags2.VertexInputBit | PipelineStageFlags2.TransferBit,
            AccessFlags2.IndirectCommandReadBit | AccessFlags2.VertexAttributeReadBit | AccessFlags2.TransferReadBit);
        if (readCounts && !frame.HasCounts)
        {
            var copy = new BufferCopy(0, 0, CommandWords * 4);
            _vk.CmdCopyBuffer(cmd, _commands.Handle, frame.Counts.Handle, 1, in copy);
            Barrier(cmd, PipelineStageFlags2.TransferBit, AccessFlags2.TransferWriteBit,
                PipelineStageFlags2.HostBit, AccessFlags2.HostReadBit);
            frame.HasCounts = true;
        }
        profiler.End(cmd, scope);
        _ready = true;
    }

    private void Bind(CommandBuffer cmd, Pipeline pipeline, ImageView hiZ, Sampler sampler)
    {
        var frame = _frame!;
        if (frame.Used == frame.Descriptors.Count) frame.Descriptors.Add(AllocateSet());
        var set = frame.Descriptors[frame.Used++].Set;
        var splat = _terrain!.SplatTexture;
        var buffers = stackalloc DescriptorBufferInfo[]
        {
            Info(frame.Settings), Info(_terrainData!), Info(_trail!), Info(_blades!), Info(_commands),
        };
        var images = stackalloc DescriptorImageInfo[]
        {
            new(splat.Sampler, splat.View, ImageLayout.ShaderReadOnlyOptimal),
            // Any 2D image does where the shader is told not to read it.
            hiZ.Handle != 0 ? new(sampler, hiZ, ImageLayout.ShaderReadOnlyOptimal)
                : new(_white.Sampler, _white.View, ImageLayout.ShaderReadOnlyOptimal),
        };
        var writes = stackalloc WriteDescriptorSet[7];
        for (uint i = 0; i < 7; i++)
            writes[i] = i < 5
                ? new(StructureType.WriteDescriptorSet, dstSet: set, dstBinding: i, descriptorCount: 1,
                    descriptorType: i == 0 ? DescriptorType.UniformBuffer : DescriptorType.StorageBuffer, pBufferInfo: &buffers[i])
                : new(StructureType.WriteDescriptorSet, dstSet: set, dstBinding: i, descriptorCount: 1,
                    descriptorType: DescriptorType.CombinedImageSampler, pImageInfo: &images[i - 5]);
        _vk.UpdateDescriptorSets(_gd.Device, 7, writes, 0, null);
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Compute, pipeline);
        _vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Compute, _computeLayout, 0, 1, in set, 0, null);

        static DescriptorBufferInfo Info(GpuBuffer buffer) => new(buffer.Handle, 0, buffer.Size);
    }

    private (DescriptorPool, DescriptorSet) AllocateSet()
    {
        var sizes = stackalloc DescriptorPoolSize[]
        {
            new(DescriptorType.UniformBuffer, 1), new(DescriptorType.StorageBuffer, 4), new(DescriptorType.CombinedImageSampler, 2),
        };
        var create = new DescriptorPoolCreateInfo(StructureType.DescriptorPoolCreateInfo, maxSets: 1, poolSizeCount: 3, pPoolSizes: sizes);
        _vk.CreateDescriptorPool(_gd.Device, in create, null, out var pool).ThrowOnError("Grass descriptor pool");
        _gd.SetName(pool, "Grass field view descriptors");
        var layout = _descriptorLayout;
        var allocate = new DescriptorSetAllocateInfo(StructureType.DescriptorSetAllocateInfo, descriptorPool: pool,
            descriptorSetCount: 1, pSetLayouts: &layout);
        _vk.AllocateDescriptorSets(_gd.Device, in allocate, out var set).ThrowOnError("Grass descriptor set");
        return (pool, set);
    }

    public void RecordDraw(CommandBuffer cmd, bool prepass)
    {
        if (!_ready) return;
        var buffer = _blades!.Handle;
        _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, prepass ? _prepass : _debug.Select(_graphics, _graphicsLayout, _options));
        for (var lod = 0; lod < 3; lod++)
        {
            if (lod == 2) _vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, prepass ? _cardsPrepass : _debug.Select(_cards, _graphicsLayout, _cardOptions));
            var push = new TerrainRenderer.Push { A = _drawSettings };
            push.A.Z = lod;
            var offset = (ulong)lod * (uint)_capacity * BladeStride;
            _vk.CmdBindVertexBuffers(cmd, 0, 1, in buffer, in offset);
            _vk.CmdPushConstants(cmd, _graphicsLayout, GraphicsStages, 0, (uint)sizeof(TerrainRenderer.Push), &push);
            _vk.CmdDrawIndirect(cmd, _commands.Handle, (ulong)lod * CommandBytes, 1, CommandBytes);
        }
    }

    private void Barrier(CommandBuffer cmd, PipelineStageFlags2 sourceStage, AccessFlags2 sourceAccess,
        PipelineStageFlags2 targetStage, AccessFlags2 targetAccess)
    {
        var barrier = new MemoryBarrier2(StructureType.MemoryBarrier2, srcStageMask: sourceStage, srcAccessMask: sourceAccess,
            dstStageMask: targetStage, dstAccessMask: targetAccess);
        var dependency = new DependencyInfo(StructureType.DependencyInfo, memoryBarrierCount: 1, pMemoryBarriers: &barrier);
        _vk.CmdPipelineBarrier2(cmd, in dependency);
    }

    public void Dispose()
    {
        SetTerrain(null);
        foreach (var slot in _slots) slot.Dispose();
        _commands.Dispose();
        _white.Dispose();
        _heightPatch.Dispose();
        _vk.DestroyPipeline(_gd.Device, _generate, null);
        _vk.DestroyPipeline(_gd.Device, _trample, null);
        _vk.DestroyPipeline(_gd.Device, _graphics, null);
        _vk.DestroyPipeline(_gd.Device, _prepass, null);
        _vk.DestroyPipeline(_gd.Device, _cards, null);
        _vk.DestroyPipeline(_gd.Device, _cardsPrepass, null);
        _vk.DestroyPipelineLayout(_gd.Device, _computeLayout, null);
        _vk.DestroyDescriptorSetLayout(_gd.Device, _descriptorLayout, null);
    }
}
