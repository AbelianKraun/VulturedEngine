using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// GPU storage for the pictures lights use. Bindless textures are not available, so spot cookies and area-light images
/// share one 2D array texture (<see cref="ImageSize"/> squared per layer, with mips) and point cookies one cube array.
/// A texture is copied in the first time a light uses it and keeps its layer until the layers run out; then the one
/// unused for longest is overwritten (see <see cref="LayerCache{TKey}"/>), so changing scenes never fills them up.
/// Also holds the LTC lookup tables and the tables of the light profiles. Bound as set 0 bindings 10 (images), 11 (cubes),
/// 12 (LTC) and 41 (profiles).
/// </summary>
internal sealed unsafe class LightImages : ILightImages, IDisposable
{
    public const uint ImageSize = 256;
    public const uint ImageLayers = 32;
    public const uint CubeSize = 128;
    public const uint CubeSlots = 8;
    public const int ProfileSlots = LightProfileTables.Slots;

    private const Format ColorFormat = Format.R8G8B8A8Srgb;
    private const PipelineStageFlags2 CookieStages = PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit;

    private readonly GraphicsDevice _gd;
    private readonly Vk _vk;
    private readonly SampledImageArray _images;
    private readonly SampledImageArray _cubes;
    private readonly SampledImageArray _ltc;
    private readonly LayerCache<Texture> _imageLayers = new((int)ImageLayers);
    private readonly LayerCache<CubeTexture> _cubeSlots = new((int)CubeSlots);
    private readonly LightProfileTables _profileTables = new();
    private GpuBuffer _profiles;
    private bool _warnedImages;
    private bool _warnedCubes;

    public Sampler Sampler { get; }
    public Sampler LtcSampler { get; }
    public ImageView ImagesView => _images.View;
    public ImageView CubesView => _cubes.View;
    public ImageView LtcView => _ltc.View;
    /// <summary>The profile tables; another buffer after a light brings in a new profile.</summary>
    public GpuBuffer Profiles => _profiles;

    public LightImages(GraphicsDevice gd)
    {
        _gd = gd;
        _vk = gd.Vk;
        _images = new SampledImageArray(gd, ImageSize, MipCount(ImageSize), ImageLayers, ColorFormat, cube: false, "Light images");
        _cubes = new SampledImageArray(gd, CubeSize, MipCount(CubeSize), CubeSlots * 6, ColorFormat, cube: true, "Light cubes");
        _ltc = new SampledImageArray(gd, (uint)LtcTable.Size, 1, 2, Format.R16G16B16A16Sfloat, cube: false, "LTC table");
        UploadLtc();
        _profiles = ProfileBuffer([0]);

        Sampler = CreateSampler(mipmapped: true);
        LtcSampler = CreateSampler(mipmapped: false);
    }

    private static uint MipCount(uint size) => (uint)BitOperations.Log2(size) + 1;

    private Sampler CreateSampler(bool mipmapped)
    {
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = mipmapped ? SamplerMipmapMode.Linear : SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MaxLod = mipmapped ? Vk.LodClampNone : 0,
        };
        _vk.CreateSampler(_gd.Device, in info, null, out var sampler).ThrowOnError("vkCreateSampler");
        return sampler;
    }

    public void BeginFrame()
    {
        _imageLayers.BeginFrame();
        _cubeSlots.BeginFrame();
        _profileTables.BeginFrame();
    }

    public int ProfileSlot(LightProfile? profile)
    {
        var slot = _profileTables.Slot(profile, out var changed);
        if (!changed) return slot;
        // Frames in flight still read the old tables.
        var old = _profiles;
        _profiles = ProfileBuffer(_profileTables.Words);
        _gd.DeferDestroy(old.Dispose);
        return slot;
    }

    private GpuBuffer ProfileBuffer(uint[] words)
    {
        var buffer = new GpuBuffer(_gd, (ulong)words.Length * sizeof(uint), BufferUsageFlags.StorageBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "Light profiles");
        buffer.Write<uint>(words);
        return buffer;
    }

    public int ImageLayer(Texture? texture)
    {
        if (texture is null) return -1;
        var layer = _imageLayers.Acquire(texture, out var assigned);
        if (layer < 0)
        {
            if (!_warnedImages) Log.Warning($"More than {ImageLayers} distinct light cookies and images in one frame; the rest are ignored.");
            _warnedImages = true;
        }
        else if (assigned)
        {
            _images.Upload(texture, layer, ImageSize);
        }
        return layer;
    }

    public int CubeLayer(CubeTexture? cube)
    {
        if (cube is null) return -1;
        var slot = _cubeSlots.Acquire(cube, out var assigned);
        if (slot < 0)
        {
            if (!_warnedCubes) Log.Warning($"More than {CubeSlots} distinct point light cookies in one frame; the rest are ignored.");
            _warnedCubes = true;
        }
        else if (assigned) UploadCube(cube, slot);
        return slot;
    }

    private void UploadCube(CubeTexture cube, int slot)
    {
        var faceBytes = (int)(CubeSize * CubeSize * 4);
        var pixels = new byte[CubeTexture.FaceCount * faceBytes];
        for (var face = 0; face < CubeTexture.FaceCount; face++)
            Resample(cube.Face(face), cube.Size, pixels.AsSpan(face * faceBytes, faceBytes), (int)CubeSize);

        using var staging = new GpuBuffer(_gd, (ulong)pixels.Length, BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "Cookie cube staging");
        staging.Write<byte>(pixels);
        var buffer = staging.Handle;
        var firstLayer = (uint)slot * 6;
        _gd.SubmitAndWait(cmd =>
        {
            ImageCommands.Transition(_vk, cmd, _cubes.Image, _cubes.LayerRange((int)firstLayer, 6),
                ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                CookieStages, AccessFlags2.None, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
            var copy = new BufferImageCopy
            {
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, firstLayer, 6),
                ImageExtent = new Extent3D(CubeSize, CubeSize, 1),
            };
            _vk.CmdCopyBufferToImage(cmd, buffer, _cubes.Image, ImageLayout.TransferDstOptimal, 1, in copy);
            _cubes.GenerateMips(cmd, firstLayer, 6, CubeSize);
        });
    }

    private void UploadLtc()
    {
        var layerBytes = LtcTable.Size * LtcTable.Size * 4 * sizeof(ushort);
        var texels = new Half[2 * LtcTable.Size * LtcTable.Size * 4];
        LtcTable.Texels(0).CopyTo(texels, 0);
        LtcTable.Texels(1).CopyTo(texels, LtcTable.Size * LtcTable.Size * 4);
        using var staging = new GpuBuffer(_gd, (ulong)(2 * layerBytes), BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "LTC staging");
        staging.Write<Half>(texels);
        var buffer = staging.Handle;
        _gd.SubmitAndWait(cmd =>
        {
            ImageCommands.Transition(_vk, cmd, _ltc.Image, _ltc.All, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                PipelineStageFlags2.FragmentShaderBit, AccessFlags2.None, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
            var copy = new BufferImageCopy
            {
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 2),
                ImageExtent = new Extent3D((uint)LtcTable.Size, (uint)LtcTable.Size, 1),
            };
            _vk.CmdCopyBufferToImage(cmd, buffer, _ltc.Image, ImageLayout.TransferDstOptimal, 1, in copy);
            ImageCommands.Transition(_vk, cmd, _ltc.Image, _ltc.All, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit, PipelineStageFlags2.FragmentShaderBit, AccessFlags2.ShaderReadBit);
        });
    }

    /// <summary>Bilinear resize of a square RGBA8 image; the cookies are small, so this runs once per cube.</summary>
    internal static void Resample(ReadOnlySpan<byte> source, int sourceSize, Span<byte> target, int targetSize)
    {
        if (sourceSize == targetSize)
        {
            source.CopyTo(target);
            return;
        }
        for (var y = 0; y < targetSize; y++)
        for (var x = 0; x < targetSize; x++)
        {
            var sx = Math.Clamp((x + 0.5f) * sourceSize / targetSize - 0.5f, 0, sourceSize - 1);
            var sy = Math.Clamp((y + 0.5f) * sourceSize / targetSize - 0.5f, 0, sourceSize - 1);
            int x0 = (int)sx, y0 = (int)sy, x1 = Math.Min(x0 + 1, sourceSize - 1), y1 = Math.Min(y0 + 1, sourceSize - 1);
            float fx = sx - x0, fy = sy - y0;
            for (var c = 0; c < 4; c++)
            {
                float p00 = source[(y0 * sourceSize + x0) * 4 + c], p10 = source[(y0 * sourceSize + x1) * 4 + c];
                float p01 = source[(y1 * sourceSize + x0) * 4 + c], p11 = source[(y1 * sourceSize + x1) * 4 + c];
                var top = p00 * (1 - fx) + p10 * fx;
                var bottom = p01 * (1 - fx) + p11 * fx;
                target[(y * targetSize + x) * 4 + c] = (byte)MathF.Round(top * (1 - fy) + bottom * fy);
            }
        }
    }

    public void Dispose()
    {
        _vk.DestroySampler(_gd.Device, Sampler, null);
        _vk.DestroySampler(_gd.Device, LtcSampler, null);
        _images.Dispose();
        _cubes.Dispose();
        _ltc.Dispose();
        _profiles.Dispose();
    }
}
