using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// The GPU half of the 2D lights: the buffers and the shadow map the lit sprites read as set 2. Made on the first lit
/// sprite, so a scene without any costs nothing.
/// </summary>
internal sealed unsafe class Light2DRenderer : IDisposable
{
    private sealed class Slot
    {
        public GpuBuffer? Lights, Points, Edges;
        public DescriptorPool Pool;
        public DescriptorSet Set;
    }

    /// <summary>Lights, outline points and shadow rows, as set 2.</summary>
    internal static readonly (DescriptorType Type, ShaderStageFlags Stages)[] Bindings =
    [
        (DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit),
        (DescriptorType.StorageBuffer, ShaderStageFlags.FragmentBit),
        (DescriptorType.CombinedImageSampler, ShaderStageFlags.FragmentBit),
    ];

    private readonly GraphicsDevice _gd;
    private readonly DescriptorSetLayout _setLayout;
    private readonly List<Slot> _slots = [];
    private readonly Light2DPacker _packer = new();
    private RenderTarget? _shadows;
    private Sampler _sampler;
    private Pipeline _pipeline;
    private Slot? _slot;
    private bool _cleared;

    /// <summary>The scene pass's layout with the 2D lights as set 2 and the bones of the sprite rigs as set 3; its sets 0 and 1 and its push constants are the renderer's.</summary>
    public PipelineLayout Layout { get; }
    public ReadOnlySpan<int> LayerCodes => _packer.LayerCodes;
    public int LightCount => _packer.Lights.Length;
    public int EdgeCount => _packer.Edges.Length;

    public Light2DRenderer(GraphicsDevice gd, DescriptorSetLayout frame, DescriptorSetLayout material, DescriptorSetLayout skins, PushConstantRange pushConstants)
    {
        _gd = gd;
        var bindings = stackalloc DescriptorSetLayoutBinding[Bindings.Length];
        for (var i = 0; i < Bindings.Length; i++) bindings[i] = new((uint)i, Bindings[i].Type, 1, Bindings[i].Stages);
        var setInfo = new DescriptorSetLayoutCreateInfo { SType = StructureType.DescriptorSetLayoutCreateInfo, BindingCount = (uint)Bindings.Length, PBindings = bindings };
        gd.Vk.CreateDescriptorSetLayout(gd.Device, in setInfo, null, out _setLayout).ThrowOnError("vkCreateDescriptorSetLayout (2D lights)");
        var sets = stackalloc[] { frame, material, _setLayout, skins };
        var info = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo, SetLayoutCount = 4, PSetLayouts = sets,
            PushConstantRangeCount = 1, PPushConstantRanges = &pushConstants,
        };
        gd.Vk.CreatePipelineLayout(gd.Device, in info, null, out var layout).ThrowOnError("vkCreatePipelineLayout (2D lights)");
        Layout = layout;
    }

    /// <summary>Nothing lit is in the frame: the next pass draws no shadows and its sprites carry no codes.</summary>
    public void Clear()
    {
        _packer.Clear();
        _slot = null;
    }

    public void Prepare(int slotIndex, Camera camera, in System.Numerics.Matrix4x4 viewProjection, Lights2DFrame frame, uint layerMask,
        SpriteLighting lighting, Func<Texture, int> imageLayer, (uint Search, uint Penumbra) samples)
    {
        _packer.Prepare(camera, in viewProjection, frame, layerMask, imageLayer);
        while (_slots.Count <= slotIndex) _slots.Add(new Slot());
        _slot = _slots[slotIndex];
        if (_shadows is null) CreateResources();

        var lights = _packer.Lights;
        var header = stackalloc uint[] { (uint)lights.Length, lighting == SpriteLighting.Lights2DOnly ? 1u : 0u, samples.Search, samples.Penumbra };
        const int headerBytes = 16;
        var grown = Grow(ref _slot.Lights, headerBytes + lights.Length * sizeof(GpuLight2D), BufferUsageFlags.StorageBufferBit, "2D lights")
            | Grow(ref _slot.Points, _packer.Points.Length * 16, BufferUsageFlags.StorageBufferBit, "2D light outlines");
        var mapped = (byte*)_slot.Lights!.Map();
        new ReadOnlySpan<byte>(header, headerBytes).CopyTo(new(mapped, headerBytes));
        lights.CopyTo(new(mapped + headerBytes, lights.Length));
        _slot.Points!.Write(_packer.Points);
        if (!_packer.Edges.IsEmpty)
        {
            Grow(ref _slot.Edges, _packer.Edges.Length * sizeof(ShadowEdge2D), BufferUsageFlags.VertexBufferBit, "2D shadow edges");
            _slot.Edges!.Write(_packer.Edges);
        }
        if (grown) WriteSet(_slot);
    }

    /// <summary>Draws the shadow map of the last prepared view. Call it outside a render pass, before the sprites.</summary>
    public void RecordShadows(CommandBuffer cmd, GpuProfiler profiler)
    {
        // The map has to be readable once even without shadows, because the lit sprites bind it.
        if (_slot is null || _packer.Edges.IsEmpty && _cleared) return;
        var scope = profiler.Begin(cmd, "2D shadows");
        var target = _shadows!;
        target.BeginWrite(cmd);
        var depth = new RenderingAttachmentInfo
        {
            SType = StructureType.RenderingAttachmentInfo,
            ImageView = target.View,
            ImageLayout = ImageLayout.DepthAttachmentOptimal,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            ClearValue = new ClearValue(depthStencil: new ClearDepthStencilValue(1f, 0)),
        };
        var area = new Rect2D(default, target.Extent);
        var rendering = new RenderingInfo { SType = StructureType.RenderingInfo, RenderArea = area, LayerCount = 1, PDepthAttachment = &depth };
        var vk = _gd.Vk;
        vk.CmdBeginRendering(cmd, in rendering);
        if (!_packer.Edges.IsEmpty)
        {
            if (_pipeline.Handle == 0)
                _pipeline = PipelineFactory.Create(_gd, Layout, new("light2d_shadow.vert", "light2d_shadow.frag", VertexInput.ShadowEdge2D, null,
                    DepthCompare: CompareOp.Less, DepthWrite: true), "2D light shadows");
            var viewport = new Viewport(0, 0, target.Extent.Width, target.Extent.Height, 0, 1);
            vk.CmdSetViewport(cmd, 0, 1, in viewport);
            vk.CmdSetScissor(cmd, 0, 1, in area);
            vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _pipeline);
            var buffer = _slot.Edges!.Handle;
            ulong offset = 0;
            vk.CmdBindVertexBuffers(cmd, 0, 1, in buffer, in offset);
            vk.CmdDraw(cmd, 12, (uint)_packer.Edges.Length, 0, 0);
        }
        vk.CmdEndRendering(cmd);
        target.BeginRead(cmd);
        _cleared = true;
        profiler.End(cmd, scope);
    }

    /// <summary>Binds the lights for lit sprites drawn with <see cref="Layout"/>.</summary>
    public void Bind(CommandBuffer cmd)
    {
        if (_slot is null) return;
        var set = _slot.Set;
        _gd.Vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, Layout, 2, 1, in set, 0, null);
    }

    private void CreateResources()
    {
        _shadows = RenderTarget.SampledDepth(_gd, new(Light2DPacker.ShadowDirections, Light2DPacker.ShadowRows), "2D light shadows");
        var info = new SamplerCreateInfo { SType = StructureType.SamplerCreateInfo };
        _gd.Vk.CreateSampler(_gd.Device, in info, null, out _sampler).ThrowOnError("vkCreateSampler (2D lights)");
        _gd.SetName(_sampler, "2D light shadow sampler");
    }

    /// <summary>Makes room in a buffer of the slot. True when it is a new one.</summary>
    private bool Grow(ref GpuBuffer? buffer, int bytes, BufferUsageFlags usage, string name)
    {
        if (buffer is not null && buffer.Size >= (ulong)bytes) return false;
        var grown = new GpuBuffer(_gd, Math.Max((ulong)bytes, (buffer?.Size ?? 2048) * 2), usage,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, name);
        buffer?.Dispose();
        buffer = grown;
        return true;
    }

    private void WriteSet(Slot slot)
    {
        if (slot.Pool.Handle == 0)
        {
            var sizes = stackalloc DescriptorPoolSize[] { new(DescriptorType.StorageBuffer, 2), new(DescriptorType.CombinedImageSampler, 1) };
            var pool = new DescriptorPoolCreateInfo { SType = StructureType.DescriptorPoolCreateInfo, MaxSets = 1, PoolSizeCount = 2, PPoolSizes = sizes };
            _gd.Vk.CreateDescriptorPool(_gd.Device, in pool, null, out slot.Pool).ThrowOnError("vkCreateDescriptorPool (2D lights)");
            var layout = _setLayout;
            var allocate = new DescriptorSetAllocateInfo
            {
                SType = StructureType.DescriptorSetAllocateInfo, DescriptorPool = slot.Pool, DescriptorSetCount = 1, PSetLayouts = &layout,
            };
            _gd.Vk.AllocateDescriptorSets(_gd.Device, in allocate, out slot.Set).ThrowOnError("vkAllocateDescriptorSets (2D lights)");
        }
        var buffers = stackalloc DescriptorBufferInfo[] { new(slot.Lights!.Handle, 0, slot.Lights.Size), new(slot.Points!.Handle, 0, slot.Points.Size) };
        var image = new DescriptorImageInfo(_sampler, _shadows!.View, ImageLayout.ShaderReadOnlyOptimal);
        var writes = stackalloc WriteDescriptorSet[]
        {
            new()
            {
                SType = StructureType.WriteDescriptorSet, DstSet = slot.Set, DstBinding = 0, DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = buffers,
            },
            new()
            {
                SType = StructureType.WriteDescriptorSet, DstSet = slot.Set, DstBinding = 1, DescriptorCount = 1,
                DescriptorType = DescriptorType.StorageBuffer, PBufferInfo = buffers + 1,
            },
            new()
            {
                SType = StructureType.WriteDescriptorSet, DstSet = slot.Set, DstBinding = 2, DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler, PImageInfo = &image,
            },
        };
        _gd.Vk.UpdateDescriptorSets(_gd.Device, 3, writes, 0, null);
    }

    public void ReleaseViewSlots() => ReleaseSlots(Renderer.FramesInFlight);

    private void ReleaseSlots(int keep)
    {
        for (var index = _slots.Count - 1; index >= keep; index--)
        {
            var slot = _slots[index];
            slot.Lights?.Dispose();
            slot.Points?.Dispose();
            slot.Edges?.Dispose();
            var (gd, pool) = (_gd, slot.Pool);
            if (pool.Handle != 0) gd.DeferDestroy(() => gd.Vk.DestroyDescriptorPool(gd.Device, pool, null));
            if (ReferenceEquals(slot, _slot)) _slot = null;
            _slots.RemoveAt(index);
        }
    }

    public void Dispose()
    {
        ReleaseSlots(0);
        _shadows?.Dispose();
        var vk = _gd.Vk;
        if (_sampler.Handle != 0) vk.DestroySampler(_gd.Device, _sampler, null);
        vk.DestroyPipeline(_gd.Device, _pipeline, null);
        vk.DestroyPipelineLayout(_gd.Device, Layout, null);
        vk.DestroyDescriptorSetLayout(_gd.Device, _setLayout, null);
    }
}
