using System.Diagnostics;
using Silk.NET.Vulkan;

namespace Vultured;

public unsafe partial class Texture
{
    private bool _ktx2;
    private CookedTexture.Data? _blitData;

    public bool IsBlockCompressed => PixelFormat is Format.BC1RgbUnormBlock or Format.BC1RgbSrgbBlock
        or Format.BC1RgbaUnormBlock or Format.BC1RgbaSrgbBlock or Format.BC3UnormBlock or Format.BC3SrgbBlock
        or Format.BC5UnormBlock or Format.BC7UnormBlock or Format.BC7SrgbBlock;
    internal bool IsBc5 { get; private init; }

    /// <summary>Whether the graphics card samples the format of a cooked texture itself, and whether the light atlas can copy from it.</summary>
    private static (bool Direct, bool Blits) Takes(GraphicsDevice gd, Format format)
    {
        const FormatFeatureFlags required = FormatFeatureFlags.SampledImageBit | FormatFeatureFlags.SampledImageFilterLinearBit
            | FormatFeatureFlags.TransferDstBit | FormatFeatureFlags.TransferSrcBit;
        gd.Vk.GetPhysicalDeviceFormatProperties(gd.PhysicalDevice, format, out var properties);
        var compressed = format is not (Format.R8G8B8A8Srgb or Format.R8G8B8A8Unorm);
        return (compressed && gd.SupportsBcTextures && (properties.OptimalTilingFeatures & required) == required,
            (properties.OptimalTilingFeatures & FormatFeatureFlags.BlitSrcBit) != 0);
    }

    private static Texture FromKtx2(GraphicsDevice gd, CookedTexture.Data data, string? name, string? key, long start)
    {
        var (direct, blits) = Takes(gd, data.Format);
        Format format = direct ? data.Format : RgbaFormat(data.IsSrgb);
        var texture = new Texture(gd, data.Width, data.Height, format, UploadUsage,
            data.Sampling, name, storedMipLevels: (uint)data.Levels.Length)
        {
            Key = key,
            IsBc5 = data.Format == Format.BC5UnormBlock,
            Sprites = data.Sprites,
        };
        try
        {
            texture.UploadKtx2(data, direct, name ?? $"KTX2 {data.Width}x{data.Height}");
            // The light atlas can blit compressed formats only on devices that advertise BLIT_SRC.
            if (direct && !blits)
                texture._blitData = data;
            gd.RecordKtx2(texture.GpuBytes, direct, data.IsCompressed, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            texture._ktx2 = true;
            return texture;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    private void UploadKtx2(CookedTexture.Data data, bool direct, string name)
    {
        var regions = new BufferImageCopy[data.Levels.Length];
        ulong size = 0;
        for (int level = 0; level < regions.Length; level++)
        {
            uint w = (uint)CookedTexture.Dimension(Width, level);
            uint h = (uint)CookedTexture.Dimension(Height, level);
            regions[level] = new BufferImageCopy
            {
                BufferOffset = size,
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, (uint)level, 0, 1),
                ImageExtent = new Extent3D(w, h, 1),
            };
            // Every level size is divisible by the destination texel or compressed block size.
            size += direct ? (ulong)data.Levels[level].Length : (ulong)w * h * 4;
        }

        using var staging = new GpuBuffer(_gd, size, BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"{name} staging");
        var mapped = (byte*)staging.Map();
        for (int level = 0; level < regions.Length; level++)
        {
            var bytes = direct ? data.Levels[level] : data.DecodeLevel(level, reconstructNormal: false);
            bytes.CopyTo(new Span<byte>(mapped + regions[level].BufferOffset, bytes.Length));
        }

        var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, MipLevels, 0, 1);
        var sampling = PipelineStageFlags2.AllGraphicsBit | PipelineStageFlags2.ComputeShaderBit;
        _gd.SubmitTextureUpload(cmd =>
        {
            var vk = _gd.Vk;
            ImageCommands.Transition(vk, cmd, _image, range,
                ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                PipelineStageFlags2.None, AccessFlags2.None, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
            fixed (BufferImageCopy* copies = regions)
                vk.CmdCopyBufferToImage(cmd, staging.Handle, _image, ImageLayout.TransferDstOptimal, (uint)regions.Length, copies);
            ImageCommands.Transition(vk, cmd, _image, range,
                ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit, sampling, AccessFlags2.ShaderSampledReadBit);
        });
    }

    // Decode on demand when an array requires uncompressed texels.
    internal Texture? CreateBlitSource(int preferredSize, bool reconstructNormal = false)
    {
        KeepWhole("Lights and decals copy it into their atlas.");
        if (_blitData is not { } data) return null;
        int level = 0;
        while (level + 1 < data.Levels.Length && Math.Max(Width, Height) >> (level + 1) >= preferredSize) level++;
        return new Texture(_gd, CookedTexture.Dimension(Width, level), CookedTexture.Dimension(Height, level),
            data.DecodeLevel(level, reconstructNormal), data.IsSrgb, "KTX2 array blit source", Sampling with { Mipmaps = false });
    }
}
