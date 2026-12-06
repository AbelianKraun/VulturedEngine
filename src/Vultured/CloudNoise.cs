using System.Numerics;
using Silk.NET.Vulkan;

namespace Vultured;

internal static class CloudNoise
{
    // Keep the baked voxels so subsequent renderers can upload without recomputing the volumes.
    public const int ShapeSize = 128;
    public const int DetailSize = 32;
    public static readonly Lazy<byte[]> Shape = new(() => Bake(ShapeSize, 16, shape: true));
    public static readonly Lazy<byte[]> Detail = new(() => Bake(DetailSize, 8, shape: false));

    private static byte[] Bake(int size, int cells, bool shape)
    {
        var result = new byte[size * size * size];
        Parallel.For(0, size, z =>
        {
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var p = new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) * (cells / (float)size);
                var noise = Worley(p, cells);
                if (shape)
                {
                    var perlin = 0.58f * Perlin(p, cells)
                        + 0.29f * Perlin(p * 2 + new Vector3(3, 5, 7), cells * 2)
                        + 0.13f * Perlin(p * 4 + new Vector3(9, 2, 4), cells * 4);
                    // Modulate the broad Perlin lobes with Worley cells while keeping the coverage
                    // threshold and density scale of the original cloud layer.
                    noise = 0.44f + perlin * 0.70f + (noise - 0.48f) * 0.20f;
                }
                result[(z * size + y) * size + x] = (byte)MathF.Round(Math.Clamp(noise, 0, 1) * 255);
            }
        });
        return result;
    }

    internal static float Worley(Vector3 p, int period)
    {
        var ix = (int)MathF.Floor(p.X);
        var iy = (int)MathF.Floor(p.Y);
        var iz = (int)MathF.Floor(p.Z);
        var f = p - new Vector3(ix, iy, iz);
        var nearest = 1f;
        for (var z = -1; z <= 1; z++)
        for (var y = -1; y <= 1; y++)
        for (var x = -1; x <= 1; x++)
        {
            var hash = Hash(ix + x, iy + y, iz + z, period);
            var feature = new Vector3(hash & 1023, (hash >> 10) & 1023, (hash >> 20) & 1023) / 1024f;
            nearest = MathF.Min(nearest, Vector3.DistanceSquared(f, new Vector3(x, y, z) + feature));
        }
        return 1f - MathF.Sqrt(nearest);
    }

    internal static float Perlin(Vector3 p, int period)
    {
        var x = (int)MathF.Floor(p.X);
        var y = (int)MathF.Floor(p.Y);
        var z = (int)MathF.Floor(p.Z);
        var f = p - new Vector3(x, y, z);
        var t = f * f * f * (f * (f * 6 - new Vector3(15)) + new Vector3(10));

        float Corner(int i, int j, int k)
        {
            var h = Hash(x + i, y + j, z + k, period);
            var d = f - new Vector3(i, j, k);
            var u = h % 3 == 0 ? d.Y : d.X;
            var v = h % 3 == 2 ? d.Y : d.Z;
            return ((h & 4) == 0 ? u : -u) + ((h & 8) == 0 ? v : -v);
        }

        var a = float.Lerp(Corner(0, 0, 0), Corner(1, 0, 0), t.X);
        var b = float.Lerp(Corner(0, 1, 0), Corner(1, 1, 0), t.X);
        var c = float.Lerp(Corner(0, 0, 1), Corner(1, 0, 1), t.X);
        var d = float.Lerp(Corner(0, 1, 1), Corner(1, 1, 1), t.X);
        return float.Lerp(float.Lerp(a, b, t.Y), float.Lerp(c, d, t.Y), t.Z);
    }

    private static uint Hash(int x, int y, int z, int period)
    {
        // All bake periods are powers of two, so this also wraps negative cell positions.
        var mask = period - 1;
        var h = (uint)(x & mask) * 0x9E3779B9u ^ (uint)(y & mask) * 0x85EBCA6Bu ^ (uint)(z & mask) * 0xC2B2AE35u;
        h = (h ^ (h >> 16)) * 0x7FEB352Du;
        h = (h ^ (h >> 15)) * 0x846CA68Bu;
        return h ^ (h >> 16);
    }
}

internal sealed unsafe class CloudNoiseVolume : IDisposable
{
    private static readonly ImageSubresourceRange Range = new(ImageAspectFlags.ColorBit, 0, 1, 0, 1);
    private readonly GraphicsDevice _gd;
    private readonly Image _image;
    private readonly GpuAllocation _allocation;
    public ImageView View { get; }

    public CloudNoiseVolume(GraphicsDevice gd, uint size, ReadOnlySpan<byte> voxels, string name)
    {
        _gd = gd;
        var extent = new Extent3D(size, size, size);
        var info = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type3D,
            Extent = extent,
            Format = Format.R8Unorm,
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
        };
        var vk = gd.Vk;
        vk.CreateImage(gd.Device, in info, null, out _image).ThrowOnError("vkCreateImage");
        gd.SetName(_image, name);
        vk.GetImageMemoryRequirements(gd.Device, _image, out var requirements);
        _allocation = gd.Allocator.Allocate(requirements, MemoryPropertyFlags.DeviceLocalBit, linear: false);
        vk.BindImageMemory(gd.Device, _image, _allocation.Memory, _allocation.Offset).ThrowOnError("vkBindImageMemory");

        var view = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _image,
            ViewType = ImageViewType.Type3D,
            Format = info.Format,
            SubresourceRange = Range,
        };
        vk.CreateImageView(gd.Device, in view, null, out var handle).ThrowOnError("vkCreateImageView");
        View = handle;
        gd.SetName(View, $"{name} view");

        using var staging = new GpuBuffer(gd, (ulong)voxels.Length, BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"{name} staging");
        staging.Write(voxels);
        gd.SubmitAndWait(cmd =>
        {
            ImageCommands.Transition(vk, cmd, _image, Range, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                PipelineStageFlags2.None, AccessFlags2.None, PipelineStageFlags2.TransferBit, AccessFlags2.TransferWriteBit);
            var copy = new BufferImageCopy
            {
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                ImageExtent = extent,
            };
            vk.CmdCopyBufferToImage(cmd, staging.Handle, _image, ImageLayout.TransferDstOptimal, 1, in copy);
            ImageCommands.Transition(vk, cmd, _image, Range, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
                PipelineStageFlags2.TransferBit, AccessFlags2.TransferWriteBit, PipelineStageFlags2.FragmentShaderBit,
                AccessFlags2.ShaderSampledReadBit);
        });
    }

    public void Dispose() => _gd.DeferDestroy(() =>
    {
        _gd.Vk.DestroyImageView(_gd.Device, View, null);
        _gd.Vk.DestroyImage(_gd.Device, _image, null);
        _gd.Allocator.Free(_allocation);
    });
}
