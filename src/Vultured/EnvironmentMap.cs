using System.Numerics;
using Silk.NET.Vulkan;
using StbImageSharp;

namespace Vultured;

/// <summary>A decoded HDR image: linear float RGBA, top row first.</summary>
internal readonly record struct HdrImage(int Width, int Height, float[] Rgba)
{
    /// <summary>Decodes a Radiance .hdr stream.</summary>
    public static HdrImage Read(Stream stream)
    {
        var image = ImageResultFloat.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
        return new HdrImage(image.Width, image.Height, image.Data);
    }

    /// <summary>Half-float RGBA. Values are clamped to the finite half range so a very bright sun cannot become infinity.</summary>
    public Half[] ToHalf()
    {
        var result = new Half[Rgba.Length];
        for (var i = 0; i < result.Length; i++)
            result[i] = (Half)Math.Clamp(float.IsNaN(Rgba[i]) ? 0f : Rgba[i], 0f, 60000f);
        return result;
    }
}

/// <summary>
/// An equirectangular HDR image used as the skybox and as the source of image-based lighting.
/// Assign it to <see cref="SceneRendering.Skybox"/>; it must outlive the renderer's use of it.
/// </summary>
public sealed unsafe class EnvironmentMap : IDisposable
{
    private const Format PixelFormat = Format.R16G16B16A16Sfloat;

    private readonly GraphicsDevice _gd;
    private readonly Image _image;
    private readonly GpuAllocation _allocation;

    public ImageView View { get; }
    public Sampler Sampler { get; }
    public int Width { get; }
    public int Height { get; }

    /// <summary>Loads an equirectangular Radiance .hdr file (longitude across, latitude down, +Y up).</summary>
    public static EnvironmentMap FromHdrFile(GraphicsDevice gd, string path)
    {
        using var stream = File.OpenRead(path);
        return new EnvironmentMap(gd, HdrImage.Read(stream));
    }

    internal EnvironmentMap(GraphicsDevice gd, HdrImage hdr)
    {
        _gd = gd;
        Width = hdr.Width;
        Height = hdr.Height;
        var vk = gd.Vk;
        var mips = (uint)BitOperations.Log2((uint)Math.Max(Width, Height)) + 1;

        var imageInfo = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = PixelFormat,
            Extent = new Extent3D((uint)Width, (uint)Height, 1),
            MipLevels = mips,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined,
        };
        vk.CreateImage(gd.Device, in imageInfo, null, out _image).ThrowOnError("vkCreateImage");
        vk.GetImageMemoryRequirements(gd.Device, _image, out var requirements);
        _allocation = gd.Allocator.Allocate(requirements, MemoryPropertyFlags.DeviceLocalBit, linear: false);
        vk.BindImageMemory(gd.Device, _image, _allocation.Memory, _allocation.Offset).ThrowOnError("vkBindImageMemory");

        var pixels = hdr.ToHalf();
        using (var staging = new GpuBuffer(gd, (ulong)pixels.Length * 2, BufferUsageFlags.TransferSrcBit,
                   MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit))
        {
            staging.Write<Half>(pixels);
            var source = staging.Handle;
            var image = _image;
            gd.SubmitAndWait(cmd =>
            {
                ImageCommands.Transition(vk, cmd, image, new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 1),
                    ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                    PipelineStageFlags2.None, AccessFlags2.None,
                    PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
                var copy = new BufferImageCopy
                {
                    ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                    ImageExtent = new Extent3D((uint)Width, (uint)Height, 1),
                };
                vk.CmdCopyBufferToImage(cmd, source, image, ImageLayout.TransferDstOptimal, 1, in copy);
                ImageMips.Generate(vk, cmd, image, (uint)Width, (uint)Height, mips, 1,
                    ImageLayout.TransferDstOptimal, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
            });
        }

        var viewInfo = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _image,
            ViewType = ImageViewType.Type2D,
            Format = PixelFormat,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, mips, 0, 1),
        };
        vk.CreateImageView(gd.Device, in viewInfo, null, out var view).ThrowOnError("vkCreateImageView");
        View = view;

        var samplerInfo = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Linear,
            AddressModeU = SamplerAddressMode.Repeat,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MaxLod = Vk.LodClampNone,
        };
        vk.CreateSampler(gd.Device, in samplerInfo, null, out var sampler).ThrowOnError("vkCreateSampler");
        Sampler = sampler;
    }

    public void Dispose()
    {
        _gd.Vk.DestroySampler(_gd.Device, Sampler, null);
        _gd.Vk.DestroyImageView(_gd.Device, View, null);
        _gd.Vk.DestroyImage(_gd.Device, _image, null);
        _gd.Allocator.Free(_allocation);
    }
}
