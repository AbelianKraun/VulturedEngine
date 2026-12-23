using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// The pictures of all Reflection probes in one cube array, prefiltered like the sky. It has the resolution of the largest
/// picture; a smaller one uses the lower mips, so its texels are the same as in a map of its own.
/// </summary>
internal sealed unsafe class ReflectionProbeMaps : IDisposable
{
    private const PipelineStageFlags2 Readers = PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit;

    private sealed record Upload(uint Cube, int Size, GpuBuffer Texels);

    private readonly GraphicsDevice _gd;
    private readonly List<ReflectionProbe?> _owners = [];
    private readonly List<Upload> _uploads = [];
    private IblMaps.Map _map;
    private IblMaps.Map? _replaced;
    private bool _fresh = true;

    public ReflectionProbeMaps(GraphicsDevice gd)
    {
        _gd = gd;
        // Black until there is a probe: the shaders need something to bind.
        _map = Create(ReflectionProbeSettings.MinResolution, 1);
    }

    public ImageView View => _map.View;
    public int Mips => (int)_map.Mips;
    public IblMaps.Map Map => _map;

    private IblMaps.Map Create(int size, int cubes) =>
        new(_gd, (uint)size, (uint)BitOperations.Log2((uint)size) + 1, (uint)cubes * 6, RenderTarget.HdrFormat, cube: true, array: true);

    /// <summary>Frees the cubes of probes that are gone and takes in the baked pictures. The frame's fence has signaled.</summary>
    public void Refresh(ReflectionProbes probes)
    {
        for (var i = 0; i < _owners.Count; i++)
        {
            if (_owners[i] is not { } owner || probes.Contains(owner)) continue;
            owner.Release();
            _owners[i] = null;
        }
        // Room for the largest first, so that the array grows once.
        var largest = 0;
        foreach (var item in probes.Items) largest = Math.Max(largest, item.Probe.Baked?.Size ?? 0);
        foreach (var (probe, _, _, _) in probes.Items)
        {
            if (probe.Baked is not { } picture) continue;
            Reserve(probe, largest);
            var texels = picture.ToHalf();
            var staging = new GpuBuffer(_gd, (ulong)texels.Length * 2, BufferUsageFlags.TransferSrcBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "Reflection probe upload");
            staging.Write(texels.AsSpan());
            _uploads.Add(new((uint)probe.Layer, picture.Size, staging));
            (probe.Baked, probe.PictureSize, probe.HasPicture) = (null, picture.Size, true);
        }
    }

    /// <summary>Gives the probe a cube with room for a picture of <paramref name="size"/>.</summary>
    public void Reserve(ReflectionProbe probe, int size)
    {
        if (probe.Layer < 0)
        {
            var free = _owners.IndexOf(null);
            if (free < 0)
            {
                free = _owners.Count;
                _owners.Add(null);
            }
            _owners[free] = probe;
            probe.Layer = free;
        }
        var cubes = (int)_map.Layers / 6;
        if (size <= _map.Size && _owners.Count <= cubes) return;
        var grown = Create(Math.Max(size, (int)_map.Size), _owners.Count <= cubes ? cubes : Math.Max(4, _owners.Count * 2));
        // A map that no frame has recorded yet holds nothing. Descriptors of the last frame may still name it.
        if (_fresh) _gd.DeferDestroy(_map.Dispose);
        else _replaced = _map;
        _map = grown;
        _fresh = true;
    }

    /// <summary>Records what <see cref="Refresh"/> and <see cref="Reserve"/> decided, before anything samples the array.</summary>
    public void RecordChanges(CommandBuffer cmd)
    {
        var vk = _gd.Vk;
        if (_fresh)
        {
            ImageCommands.Transition(vk, cmd, _map.Image, _map.All, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                PipelineStageFlags2.None, AccessFlags2.None, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
            var black = new ClearColorValue(0f, 0f, 0f, 1f);
            var all = _map.All;
            vk.CmdClearColorImage(cmd, _map.Image, ImageLayout.TransferDstOptimal, in black, 1, in all);
            if (_replaced is { } old)
            {
                ImageCommands.Transition(vk, cmd, _map.Image, all, ImageLayout.TransferDstOptimal, ImageLayout.TransferDstOptimal,
                    PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
                ImageCommands.Transition(vk, cmd, old.Image, old.All, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal,
                    Readers, AccessFlags2.None, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit);
                for (uint mip = 0; mip < old.Mips; mip++)
                {
                    var region = new ImageCopy
                    {
                        SrcSubresource = new(ImageAspectFlags.ColorBit, mip, 0, old.Layers),
                        DstSubresource = new(ImageAspectFlags.ColorBit, mip + _map.Mips - old.Mips, 0, old.Layers),
                        Extent = new(old.Size >> (int)mip, old.Size >> (int)mip, 1),
                    };
                    vk.CmdCopyImage(cmd, old.Image, ImageLayout.TransferSrcOptimal, _map.Image, ImageLayout.TransferDstOptimal, 1, in region);
                }
                _gd.DeferDestroy(old.Dispose);
                _replaced = null;
            }
            ImageCommands.Transition(vk, cmd, _map.Image, all, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit, Readers, AccessFlags2.ShaderReadBit);
            _fresh = false;
        }
        foreach (var (cube, size, texels) in _uploads)
        {
            var first = FirstMip(size);
            var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, first, _map.Mips - first, cube * 6, 6);
            ImageCommands.Transition(vk, cmd, _map.Image, range, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferDstOptimal,
                Readers, AccessFlags2.None, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
            var regions = Regions(cube, size, 0);
            fixed (BufferImageCopy* copies = regions)
                vk.CmdCopyBufferToImage(cmd, texels.Handle, _map.Image, ImageLayout.TransferDstOptimal, (uint)regions.Length, copies);
            ImageCommands.Transition(vk, cmd, _map.Image, range, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit, Readers, AccessFlags2.ShaderReadBit);
            texels.Dispose();
        }
        _uploads.Clear();
    }

    public uint FirstMip(int size) => _map.Mips - 1 - (uint)BitOperations.Log2((uint)size);

    /// <summary>One copy per mip level, in the order of <see cref="ReflectionPicture.Texels"/>.</summary>
    private BufferImageCopy[] Regions(uint cube, int size, ulong offset)
    {
        var regions = new BufferImageCopy[BitOperations.Log2((uint)size) + 1];
        for (var i = 0; i < regions.Length; i++, size >>= 1)
        {
            regions[i] = new()
            {
                BufferOffset = offset,
                ImageSubresource = new(ImageAspectFlags.ColorBit, FirstMip(size), cube * 6, 6),
                ImageExtent = new((uint)size, (uint)size, 1),
            };
            offset += (ulong)(size * size) * 6 * 8;
        }
        return regions;
    }

    /// <summary>Reads the pictures back for a bake, between two frames. Waits for the GPU.</summary>
    public List<ReflectionPicture> Read(IReadOnlyList<ReflectionProbe> probes)
    {
        List<ReflectionPicture> pictures = [];
        foreach (var probe in probes)
        {
            if (!probe.HasPicture || probe.Layer < 0 || probe.PictureSize == 0) continue;
            var texels = new Half[ReflectionPicture.TexelCount(probe.PictureSize) * 4];
            using var buffer = new GpuBuffer(_gd, (ulong)texels.Length * 2, BufferUsageFlags.TransferDstBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, "Reflection probe readback");
            var regions = Regions((uint)probe.Layer, probe.PictureSize, 0);
            var handle = buffer.Handle;
            _gd.SubmitAndWait(cmd =>
            {
                ImageCommands.Transition(_gd.Vk, cmd, _map.Image, _map.All, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal,
                    Readers, AccessFlags2.None, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit);
                fixed (BufferImageCopy* copies = regions)
                    _gd.Vk.CmdCopyImageToBuffer(cmd, _map.Image, ImageLayout.TransferSrcOptimal, handle, (uint)regions.Length, copies);
                ImageCommands.Transition(_gd.Vk, cmd, _map.Image, _map.All, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
                    PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit, Readers, AccessFlags2.ShaderReadBit);
            });
            new ReadOnlySpan<Half>(buffer.Map(), texels.Length).CopyTo(texels);
            pictures.Add(new(BakeIds.Of(probe.Node), probe.PictureSize, ReflectionPicture.FromHalf(texels)));
        }
        return pictures;
    }

    /// <summary>Forgets every picture and gives the memory back.</summary>
    public void Clear()
    {
        foreach (var owner in _owners) owner?.Release();
        if (_owners.Count == 0) return;
        _owners.Clear();
        foreach (var upload in _uploads) upload.Texels.Dispose();
        _uploads.Clear();
        if (_replaced is { } old) _gd.DeferDestroy(old.Dispose);
        _replaced = null;
        _gd.DeferDestroy(_map.Dispose);
        _map = Create(ReflectionProbeSettings.MinResolution, 1);
        _fresh = true;
    }

    public void Dispose()
    {
        foreach (var upload in _uploads) upload.Texels.Dispose();
        _replaced?.Dispose();
        _map.Dispose();
    }
}
