using Silk.NET.Vulkan;

namespace Vultured;

internal sealed unsafe partial class WaterRenderer
{
    private sealed record SceneInputs(RenderTarget Color, RenderTarget Depth, DescriptorPool Pool, DescriptorSet Set);

    public RenderTarget PrepareOpaque(Extent2D extent)
    {
        if (_inputs is null || !_inputs.Color.Extent.Equals(extent))
        {
            DisposeInputs();
            _inputs = CreateInputs(extent);
        }

        return _inputs.Color;
    }

    public void BeginOpaque(CommandBuffer cmd, Extent2D extent, ref RenderingAttachmentInfo color,
        ref RenderingAttachmentInfo depth)
    {
        var target = PrepareOpaque(extent);
        color.StoreOp = AttachmentStoreOp.Store;
        depth.StoreOp = AttachmentStoreOp.Store;
        if (_samples == SampleCountFlags.Count1Bit) return;

        target.BeginWrite(cmd);
        var resolvedDepth = _inputs!.Depth;
        resolvedDepth.BeginWrite(cmd);
        color.ResolveMode = ResolveModeFlags.AverageBit;
        color.ResolveImageLayout = ImageLayout.ColorAttachmentOptimal;
        color.ResolveImageView = target.View;
        depth.ResolveMode = ResolveModeFlags.SampleZeroBit;
        depth.ResolveImageView = resolvedDepth.View;
        depth.ResolveImageLayout = ImageLayout.DepthAttachmentOptimal;
    }

    public void ReadOpaque(CommandBuffer cmd, RenderTarget hdr, RenderTarget depth, RenderTarget? multisampledColor)
    {
        var inputs = _inputs!;
        if (multisampledColor is null)
        {
            hdr.CopyTo(cmd, inputs.Color);
            depth.CopyTo(cmd, inputs.Depth);
        }

        (multisampledColor ?? hdr).BeginWrite(cmd, keepContents: true);
        depth.BeginWrite(cmd, keepContents: true, afterDepthResolve: multisampledColor is not null);
        inputs.Color.BeginRead(cmd);
        inputs.Depth.BeginRead(cmd);
    }

    private SceneInputs CreateInputs(Extent2D extent)
    {
        var resolve = _samples != SampleCountFlags.Count1Bit;
        var color = RenderTarget.OpaqueSnapshot(_gd, extent, RenderTarget.HdrFormat, resolve, "Water opaque colour");
        var depth = RenderTarget.OpaqueSnapshot(_gd, extent, RenderTarget.DepthFormat, resolve, "Water opaque depth");
        var pool = CreatePool("Water scene descriptors", 1, new DescriptorPoolSize(DescriptorType.CombinedImageSampler, 2));
        var set = AllocateSet(pool, _sceneLayout, "Water opaque scene inputs");
        WriteImage(set, 0, _colorSampler, color.View);
        WriteImage(set, 1, _depthSampler, depth.View);
        return new SceneInputs(color, depth, pool, set);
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

    private void DisposeInputs()
    {
        if (_inputs is not { } inputs) return;
        _gd.DeferDestroy(() => Vk.DestroyDescriptorPool(_gd.Device, inputs.Pool, null));
        inputs.Color.Dispose();
        inputs.Depth.Dispose();
        _inputs = null;
    }
}
