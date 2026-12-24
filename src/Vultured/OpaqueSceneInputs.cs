using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// The opaque scene colour and depth after the sky, copied at one sample or resolved from MSAA, for the passes that
/// look through a surface: water and liquid read them through <see cref="Set"/>, refractive materials through the
/// colour target.
/// </summary>
internal sealed unsafe class OpaqueSceneInputs : IDisposable
{
    private sealed record Targets(RenderTarget Color, RenderTarget Depth, DescriptorPool Pool, DescriptorSet Set);

    private readonly GraphicsDevice _gd;
    private readonly SampleCountFlags _samples;
    private readonly Sampler _colorSampler, _depthSampler;
    private Targets? _targets;
    private Vk Vk => _gd.Vk;

    public OpaqueSceneInputs(GraphicsDevice gd, SampleCountFlags samples)
    {
        _gd = gd;
        _samples = samples;
        var bindings = stackalloc DescriptorSetLayoutBinding[]
        {
            new(0, DescriptorType.CombinedImageSampler, 1, ShaderStageFlags.FragmentBit),
            new(1, DescriptorType.CombinedImageSampler, 1, ShaderStageFlags.FragmentBit),
        };
        var info = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 2,
            PBindings = bindings,
        };
        Vk.CreateDescriptorSetLayout(gd.Device, in info, null, out var layout).ThrowOnError("vkCreateDescriptorSetLayout");
        gd.SetName(layout, "Opaque scene inputs");
        Layout = layout;
        _colorSampler = CreateClampSampler(Filter.Linear, "Opaque colour sampler");
        _depthSampler = CreateClampSampler(Filter.Nearest, "Opaque depth sampler");
    }

    /// <summary>Colour at binding 0 (linear filtering) and depth at binding 1 (nearest), both read by fragment shaders.</summary>
    public DescriptorSetLayout Layout { get; }

    /// <summary>The set holding the targets <see cref="Prepare"/> last sized.</summary>
    public DescriptorSet Set => _targets!.Set;

    /// <summary>The colour target of <see cref="Set"/>. After the surfaces are drawn it is free for a copy of the finished picture.</summary>
    public RenderTarget Color => _targets!.Color;

    /// <summary>Sizes the targets to <paramref name="extent"/> and returns the colour one.</summary>
    public RenderTarget Prepare(Extent2D extent)
    {
        if (_targets is null || !_targets.Color.Extent.Equals(extent))
        {
            Release();
            _targets = Create(extent);
        }
        return _targets.Color;
    }

    /// <summary>With MSAA, makes the scene pass that is about to begin resolve its colour and depth into the targets as it ends.</summary>
    public void BeginOpaque(CommandBuffer cmd, Extent2D extent, ref RenderingAttachmentInfo color, ref RenderingAttachmentInfo depth)
    {
        var target = Prepare(extent);
        color.StoreOp = AttachmentStoreOp.Store;
        depth.StoreOp = AttachmentStoreOp.Store;
        if (_samples == SampleCountFlags.Count1Bit) return;

        target.BeginWrite(cmd);
        var resolvedDepth = _targets!.Depth;
        resolvedDepth.BeginWrite(cmd);
        color.ResolveMode = ResolveModeFlags.AverageBit;
        color.ResolveImageLayout = ImageLayout.ColorAttachmentOptimal;
        color.ResolveImageView = target.View;
        depth.ResolveMode = ResolveModeFlags.SampleZeroBit;
        depth.ResolveImageView = resolvedDepth.View;
        depth.ResolveImageLayout = ImageLayout.DepthAttachmentOptimal;
    }

    /// <summary>Copies the single-sample scene into the targets (MSAA resolved it already) and makes them readable.</summary>
    public void Read(CommandBuffer cmd, RenderTarget hdr, RenderTarget depth, RenderTarget? multisampledColor)
    {
        var targets = _targets!;
        if (multisampledColor is null)
        {
            hdr.CopyTo(cmd, targets.Color);
            depth.CopyTo(cmd, targets.Depth);
        }

        (multisampledColor ?? hdr).BeginWrite(cmd, keepContents: true);
        depth.BeginWrite(cmd, keepContents: true, afterDepthResolve: multisampledColor is not null);
        targets.Color.BeginRead(cmd);
        targets.Depth.BeginRead(cmd);
    }

    /// <summary>Frees the targets; the next <see cref="Prepare"/> creates them again.</summary>
    public void Release()
    {
        if (_targets is not { } targets) return;
        _gd.DeferDestroy(() => Vk.DestroyDescriptorPool(_gd.Device, targets.Pool, null));
        targets.Color.Dispose();
        targets.Depth.Dispose();
        _targets = null;
    }

    private Targets Create(Extent2D extent)
    {
        var resolve = _samples != SampleCountFlags.Count1Bit;
        var color = RenderTarget.OpaqueSnapshot(_gd, extent, RenderTarget.HdrFormat, resolve, "Opaque scene colour");
        var depth = RenderTarget.OpaqueSnapshot(_gd, extent, RenderTarget.DepthFormat, resolve, "Opaque scene depth");
        var size = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, 2);
        var poolInfo = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            MaxSets = 1,
            PoolSizeCount = 1,
            PPoolSizes = &size,
        };
        Vk.CreateDescriptorPool(_gd.Device, in poolInfo, null, out var pool).ThrowOnError("vkCreateDescriptorPool");
        _gd.SetName(pool, "Opaque scene input descriptors");
        var layout = Layout;
        var allocate = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = pool,
            DescriptorSetCount = 1,
            PSetLayouts = &layout,
        };
        Vk.AllocateDescriptorSets(_gd.Device, in allocate, out var set).ThrowOnError("vkAllocateDescriptorSets");
        _gd.SetName(set, "Opaque scene inputs");
        var images = stackalloc DescriptorImageInfo[]
        {
            new(_colorSampler, color.View, ImageLayout.ShaderReadOnlyOptimal),
            new(_depthSampler, depth.View, ImageLayout.ShaderReadOnlyOptimal),
        };
        var writes = stackalloc WriteDescriptorSet[2];
        for (var i = 0; i < 2; i++)
            writes[i] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = set,
                DstBinding = (uint)i,
                DescriptorCount = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = images + i,
            };
        Vk.UpdateDescriptorSets(_gd.Device, 2, writes, 0, null);
        return new Targets(color, depth, pool, set);
    }

    private Sampler CreateClampSampler(Filter filter, string name)
    {
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = filter,
            MinFilter = filter,
            MipmapMode = SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
        };
        Vk.CreateSampler(_gd.Device, in info, null, out var sampler).ThrowOnError("vkCreateSampler");
        _gd.SetName(sampler, name);
        return sampler;
    }

    public void Dispose()
    {
        Release();
        var (layout, color, depth) = (Layout, _colorSampler, _depthSampler);
        _gd.DeferDestroy(() =>
        {
            Vk.DestroyDescriptorSetLayout(_gd.Device, layout, null);
            Vk.DestroySampler(_gd.Device, color, null);
            Vk.DestroySampler(_gd.Device, depth, null);
        });
    }
}
