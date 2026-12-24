using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>Sampled 2D image with its own sampler. Textures loaded from pixels have a full mip chain.</summary>
public unsafe partial class Texture : IDisposable
{
    private protected GraphicsDevice _gd;
    private Image _image;
    private ImageView _view;
    private GpuAllocation _allocation;
    /// <summary>What a texture created without a device needs to create its image when a renderer first binds it.</summary>
    private (ImageUsageFlags Usage, string Name)? _deferred;
    private (ImageUsageFlags Usage, string Name) _creation;

    /// <summary>The whole image. A texture that streams loads the rest of itself first and streams no more.</summary>
    public ImageView View
    {
        get
        {
            KeepWhole("Something other than a material reads it.");
            return _view;
        }
    }
    public Sampler Sampler { get; private set; }
    /// <summary>Asset key <see cref="SceneSerializer"/> saves for lights that use this texture; <see cref="FromFile"/> sets the path.</summary>
    public string? Key { get; set; }

    internal Image Image
    {
        get
        {
            KeepWhole("Something other than a material reads it.");
            return _image;
        }
    }
    public int Width { get; }
    public int Height { get; }
    public uint MipLevels { get; }
    /// <summary>Its filter, wrap mode and mip levels, set when the texture was created or loaded.</summary>
    public TextureSampling Sampling { get; }
    /// <summary>
    /// Its named regions, from the import settings or an atlas. A script can slice a texture of its own by assigning
    /// <see cref="SpriteSheet.Grid"/> or a new sheet. Null for a plain image.
    /// </summary>
    public SpriteSheet? Sprites { get; set; }
    public Format PixelFormat { get; }
    /// <summary>Device-local bytes allocated for the mip levels in memory, including Vulkan padding.</summary>
    public ulong GpuBytes => _allocation.Size;
    internal bool IsDisposed { get; private set; }
    internal bool CanBind(GraphicsDevice device)
    {
        if (!IsDisposed && _deferred is not null) Attach(device);
        return !IsDisposed && ReferenceEquals(_gd, device);
    }

    /// <summary>False for a texture created without a device whose image does not exist yet.</summary>
    private protected bool HasImage => _deferred is null;

    /// <summary>Creates the image of a texture made without a device on <paramref name="device"/>; nothing once it has one.</summary>
    private protected void Attach(GraphicsDevice device)
    {
        if (_deferred is not { } deferred || IsDisposed) return;
        _gd = device;
        CreateImage(device, deferred.Usage, deferred.Name);
        _deferred = null;
        OnAttached();
    }

    /// <summary>Called once the image of a texture made without a device exists.</summary>
    private protected virtual void OnAttached() { }

    /// <summary>
    /// Frees the image of a texture made without a device once the GPU is done with it; the next bind creates it again.
    /// Nothing for other textures.
    /// </summary>
    private protected void ReleaseImage()
    {
        if (IsDisposed || _deferred is not null || !_detachable) return;
        DestroyImage();
        _view = default;
        Sampler = default;
        _deferred = _creation;
    }

    private bool _detachable;

    /// <param name="srgb">True for colour images, false for data such as normal maps.</param>
    /// <param name="name">Debug name; defaults to the size.</param>
    /// <param name="sampling">Null filters linearly with mipmaps and repeats.</param>
    public Texture(GraphicsDevice gd, int width, int height, ReadOnlySpan<byte> rgba, bool srgb = true, string? name = null,
        TextureSampling? sampling = null)
        : this(gd, width, height, RgbaFormat(srgb), UploadUsage, sampling ?? TextureSampling.Default, name, rgba.Length)
    {
        name ??= $"Texture {width}x{height}";
        try
        {
            using var staging = new GpuBuffer(gd, (ulong)rgba.Length, BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"{name} staging");
            staging.Write(rgba);
            var source = staging.Handle;
            gd.SubmitAndWait(cmd => UploadAndGenerateMips(cmd, source, new TexelRect(0, 0, width, height), firstUpload: true));
        }
        catch
        {
            DisposeTexture();
            throw;
        }
    }

    internal static Texture FromHdrHalf(GraphicsDevice gd, int width, int height, ReadOnlySpan<ushort> rgba, string name)
    {
        if (rgba.Length != (long)width * height * 4) throw new ArgumentException("Invalid HDR pixel count.", nameof(rgba));
        var texture = new Texture(gd, width, height, Format.R16G16B16A16Sfloat, UploadUsage, ClampedLevel, name);
        try
        {
            var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(rgba);
            using var staging = new GpuBuffer(gd, (ulong)bytes.Length, BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"{name} staging");
            staging.Write(bytes);
            gd.SubmitAndWait(cmd => texture.UploadAndGenerateMips(cmd, staging.Handle, new(0, 0, width, height), firstUpload: true));
            return texture;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    private protected const ImageUsageFlags UploadUsage =
        ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit;

    /// <summary>One linear, clamped level: images a pass draws each frame.</summary>
    private protected static readonly TextureSampling ClampedLevel = new(Wrap: TextureWrap.Clamp, Mipmaps: false);

    private protected static Format RgbaFormat(bool srgb) => srgb ? Format.R8G8B8A8Srgb : Format.R8G8B8A8Unorm;

    /// <param name="gd">Null defers the image until a renderer binds the texture (see <see cref="Attach"/>).</param>
    private protected Texture(GraphicsDevice? gd, int width, int height, Format format, ImageUsageFlags usage,
        TextureSampling sampling, string? name, int? rgbaLength = null, uint? storedMipLevels = null, StreamedLevels? streaming = null)
    {
        Streaming = streaming;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (rgbaLength is int length && (ulong)length != (ulong)width * (ulong)height * 4)
            throw new ArgumentException($"Expected {(ulong)width * (ulong)height * 4} bytes of RGBA data, got {length}.");

        Width = width;
        Height = height;
        Sampling = sampling;
        MipLevels = storedMipLevels ?? (sampling.Mipmaps ? (uint)BitOperations.Log2((uint)Math.Max(width, height)) + 1 : 1);
        PixelFormat = format;
        name ??= $"Texture {width}x{height}";
        if (gd is null)
        {
            _gd = null!;
            _deferred = (usage, name);
            _detachable = true;
            return;
        }
        _gd = gd;
        CreateImage(gd, usage, name);
    }

    private void CreateImage(GraphicsDevice gd, ImageUsageFlags usage, string name)
    {
        _creation = (usage, name);
        var vk = gd.Vk;
        // A streamed texture starts with its smallest levels.
        (_image, _allocation, _view) = MakeImage(gd, usage, name, Streaming?.Tail ?? 0);
        try
        {
            Sampler = MakeSampler(gd, name);
        }
        catch
        {
            FreeImage(gd, _image, _allocation, _view);
            throw;
        }
    }

    private static void FreeImage(GraphicsDevice gd, Image image, GpuAllocation allocation, ImageView view)
    {
        gd.Vk.DestroyImageView(gd.Device, view, null);
        gd.Vk.DestroyImage(gd.Device, image, null);
        gd.Allocator.Free(allocation);
    }

    /// <summary>An image of the levels from <paramref name="first"/> down, whose memory holds nothing yet. Any thread can make one.</summary>
    private (Image, GpuAllocation, ImageView) MakeImage(GraphicsDevice gd, ImageUsageFlags usage, string name, int first)
    {
        var format = PixelFormat;
        var vk = gd.Vk;
        var levels = MipLevels - (uint)first;
        var imageInfo = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = format,
            Extent = new Extent3D((uint)CookedTexture.Dimension(Width, first), (uint)CookedTexture.Dimension(Height, first), 1),
            MipLevels = levels,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = usage,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined,
        };
        vk.CreateImage(gd.Device, in imageInfo, null, out var image).ThrowOnError("vkCreateImage");
        GpuAllocation allocation = default;
        var allocated = false;
        try
        {
            gd.SetName(image, name);

            vk.GetImageMemoryRequirements(gd.Device, image, out var requirements);
            allocation = gd.Allocator.Allocate(requirements, MemoryPropertyFlags.DeviceLocalBit, linear: false);
            allocated = true;
            vk.BindImageMemory(gd.Device, image, allocation.Memory, allocation.Offset).ThrowOnError("vkBindImageMemory");

            var viewInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = image,
                ViewType = ImageViewType.Type2D,
                Format = format,
                SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, levels, 0, 1),
            };
            vk.CreateImageView(gd.Device, in viewInfo, null, out var view).ThrowOnError("vkCreateImageView");
            gd.SetName(view, $"{name} view");
            return (image, allocation, view);
        }
        catch
        {
            vk.DestroyImage(gd.Device, image, null);
            if (allocated) gd.Allocator.Free(allocation);
            throw;
        }
    }

    private Sampler MakeSampler(GraphicsDevice gd, string name)
    {
        var filter = Sampling.Filter == TextureFilter.Point ? Filter.Nearest : Filter.Linear;
        var addressMode = Sampling.Wrap switch
        {
            TextureWrap.Clamp => SamplerAddressMode.ClampToEdge,
            TextureWrap.Mirror => SamplerAddressMode.MirroredRepeat,
            _ => SamplerAddressMode.Repeat,
        };
        var samplerInfo = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = filter,
            MinFilter = filter,
            MipmapMode = filter == Filter.Nearest ? SamplerMipmapMode.Nearest : SamplerMipmapMode.Linear,
            AddressModeU = addressMode,
            AddressModeV = addressMode,
            AddressModeW = addressMode,
            AnisotropyEnable = MipLevels > 1 && filter == Filter.Linear && gd.MaxAnisotropy > 1,
            MaxAnisotropy = gd.MaxAnisotropy,
            MaxLod = MipLevels > 1 ? Vk.LodClampNone : 0,
        };
        gd.Vk.CreateSampler(gd.Device, in samplerInfo, null, out var sampler).ThrowOnError("vkCreateSampler");
        gd.SetName(sampler, $"{name} sampler");
        return sampler;
    }

    /// <param name="name">Debug name; defaults to the file name.</param>
    /// <param name="sampling">Null uses the sampling a KTX2 file stores, or else the default one.</param>
    public static Texture FromFile(GraphicsDevice gd, string path, bool srgb = true, string? name = null, TextureSampling? sampling = null)
    {
        using var stream = File.OpenRead(path);
        return FromStream(gd, stream, srgb, name ?? Path.GetFileName(path), path, sampling: sampling);
    }

    public static Texture FromMemory(GraphicsDevice gd, ReadOnlySpan<byte> encoded, bool srgb = true, string? name = null,
        TextureSampling? sampling = null)
    {
        using var stream = new MemoryStream(encoded.ToArray(), writable: false);
        return FromStream(gd, stream, srgb, name, sampling);
    }

    /// <summary>Loads an encoded image. KTX2 provides its own colour space, mip levels and sampling.</summary>
    /// <param name="sampling">Replaces the sampling a KTX2 file stores; null keeps it, or else uses the default one.</param>
    public static Texture FromStream(GraphicsDevice gd, Stream stream, bool srgb = true, string? name = null, TextureSampling? sampling = null) =>
        FromStream(gd, stream, srgb, name, null, sampling: sampling);

    internal static Texture FromStream(GraphicsDevice gd, Stream stream, bool srgb, string? name, string? key,
        bool overrideKtxColorSpace = false, TextureSampling? sampling = null, Func<Stream>? reopen = null)
    {
        var texture = ReadStream(gd, stream, srgb, name, key, overrideKtxColorSpace, sampling, reopen, out var obstacle);
        // What a script or the engine makes for itself has neither, and is not an asset to count.
        if (texture.Streaming is null && (key is not null || reopen is not null)) gd.Streaming.Add(texture, obstacle);
        return texture;
    }

    private static Texture ReadStream(GraphicsDevice gd, Stream stream, bool srgb, string? name, string? key,
        bool overrideKtxColorSpace, TextureSampling? sampling, Func<Stream>? reopen, out string obstacle)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        long position = stream.CanSeek ? stream.Position : 0;
        if (CreateStreamed(gd, stream, srgb, name, key, overrideKtxColorSpace, sampling, reopen, out obstacle) is { } streamed) return streamed;
        if (CookedTexture.ReadData(stream, out var prefix) is { } data)
        {
            if (overrideKtxColorSpace) data = data.WithColorSpace(srgb);
            if (sampling is not null) data = data.WithSampling(sampling);
            return FromKtx2(gd, data, name, key, start);
        }

        var image = CookedTexture.ReadRaster(stream, position, prefix);
        return new Texture(gd, image.Width, image.Height, image.Data, srgb, name, sampling) { Key = key };
    }


    /// <summary>1x1 texture of a single colour, given as linear RGBA in 0..1.</summary>
    public static Texture SolidColor(GraphicsDevice gd, Vector4 color, bool srgb = false, string? name = null)
    {
        var bytes = Vector4.Clamp(color, Vector4.Zero, Vector4.One) * 255f;
        ReadOnlySpan<byte> pixel = [(byte)bytes.X, (byte)bytes.Y, (byte)bytes.Z, (byte)bytes.W];
        return new Texture(gd, 1, 1, pixel, srgb, name ?? $"Solid {color}");
    }

    private protected void UploadAndGenerateMips(CommandBuffer cmd, Silk.NET.Vulkan.Buffer source,
        TexelRect rect, bool firstUpload)
    {
        var vk = _gd.Vk;
        var sampling = PipelineStageFlags2.AllGraphicsBit | PipelineStageFlags2.ComputeShaderBit;

        ImageCommands.Transition(vk, cmd, _image,
            new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, MipLevels, 0, 1),
            firstUpload ? ImageLayout.Undefined : ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferDstOptimal,
            firstUpload ? PipelineStageFlags2.None : sampling | PipelineStageFlags2.AllTransferBit,
            firstUpload ? AccessFlags2.None : AccessFlags2.ShaderSampledReadBit | AccessFlags2.TransferWriteBit,
            PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);

        var copy = new BufferImageCopy
        {
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            ImageOffset = new Offset3D(rect.X, rect.Y, 0),
            ImageExtent = new Extent3D((uint)rect.Width, (uint)rect.Height, 1),
        };
        vk.CmdCopyBufferToImage(cmd, source, _image, ImageLayout.TransferDstOptimal, 1, in copy);
        GenerateMips(cmd);
    }

    /// <summary>Fills the levels after the first from it and makes them all readable. They must be in the transfer destination layout.</summary>
    private protected void GenerateMips(CommandBuffer cmd)
    {
        var vk = _gd.Vk;
        var sampling = PipelineStageFlags2.AllGraphicsBit | PipelineStageFlags2.ComputeShaderBit;
        ImageSubresourceRange Level(uint level) => new(ImageAspectFlags.ColorBit, level, 1, 0, 1);

        int width = Width, height = Height;
        for (uint level = 1; level < MipLevels; level++)
        {
            ImageCommands.Transition(vk, cmd, _image, Level(level - 1),
                ImageLayout.TransferDstOptimal, ImageLayout.TransferSrcOptimal,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit);

            int nextWidth = Math.Max(1, width / 2), nextHeight = Math.Max(1, height / 2);
            var blit = new ImageBlit
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level - 1, 0, 1),
                DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, level, 0, 1),
            };
            blit.SrcOffsets[1] = new Offset3D(width, height, 1);
            blit.DstOffsets[1] = new Offset3D(nextWidth, nextHeight, 1);
            vk.CmdBlitImage(cmd, _image, ImageLayout.TransferSrcOptimal, _image, ImageLayout.TransferDstOptimal,
                1, in blit, Filter.Linear);

            ImageCommands.Transition(vk, cmd, _image, Level(level - 1),
                ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit | AccessFlags2.TransferWriteBit,
                sampling, AccessFlags2.ShaderSampledReadBit);
            (width, height) = (nextWidth, nextHeight);
        }

        ImageCommands.Transition(vk, cmd, _image, Level(MipLevels - 1),
            ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit,
            sampling, AccessFlags2.ShaderSampledReadBit);
    }

    /// <summary>Frees the texture once the GPU has finished the frames that may still sample it.</summary>
    public virtual void Dispose() => DisposeTexture();

    private void DisposeTexture()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        if (_deferred is not null) return;
        DestroyImage();
    }

    private void DestroyImage()
    {
        _gd.Streaming.Remove(this);
        var (gd, sampler, view, image, allocation) = (_gd, Sampler, _view, _image, _allocation);
        _blitData = null;
        bool ktx2 = _ktx2;
        bool direct = IsBlockCompressed;
        gd.DeferDestroy(() =>
        {
            gd.Vk.DestroySampler(gd.Device, sampler, null);
            FreeImage(gd, image, allocation, view);
            if (ktx2) gd.ReleaseKtx2(allocation.Size, direct);
        });
    }
}
