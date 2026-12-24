using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace Vultured;

public sealed unsafe partial class Renderer
{
    /// <summary>The marks of the active scene; the host sets them each frame.</summary>
    internal SceneGroundMarks? GroundMarks { get; set; }

    private GroundMarkMap? _groundMap, _groundWritten;
    private GroundMarkTexture? _groundTexture;
    private GroundMarkUniforms _groundUniforms;

    // One map for the whole frame, around the main camera, so that every view, mirror and probe shows the same ground.
    private void FollowGroundMarks(Vector3 camera)
    {
        _groundUniforms = default;
        _terrain.Marks = null;
        _groundMap = GroundMarks?.Follow(camera);
        if (_groundMap is not { } map) return;
        if (_groundTexture is null || _groundWritten != map)
        {
            // The marks of another scene are in the texture, and the map does not know of them.
            _groundTexture?.Dispose();
            _groundTexture = new(_gd, map.Tiles);
            _groundWritten = map;
            map.Reset();
            GroundMarks!.Follow(camera);
        }
        _groundUniforms = GroundMarks!.Uniforms(camera, followed: _gd.SupportsTessellation);
        if (GroundMarks.HasMarks) _terrain.Marks = (new(camera.X, camera.Z), GroundMarks.Settings.Range);
    }

    private void PrepareGroundMarks(ref FrameUniforms uniforms, DescriptorSet set)
    {
        uniforms.GroundMarks = _groundUniforms;
        BindGroundMarks(set);
    }

    private void BindGroundMarks(DescriptorSet set)
    {
        if (_groundMap is not null) WriteImage(set, 43, _groundTexture!.Sampler, _groundTexture.View);
        else WriteImage(set, 43, _whiteTexture.Sampler, _whiteTexture.View);
    }

    private void RecordGroundMarks(CommandBuffer cmd)
    {
        if (_groundMap is not { } map || map.Pending.Count == 0 && !_groundTexture!.IsNew) return;
        var scope = _profiler.Begin(cmd, "Ground marks");
        _groundTexture!.Record(cmd, _frameIndex, map, GroundMarks!);
        _profiler.End(cmd, scope);
    }

    private void DisposeGroundMarks()
    {
        _groundTexture?.Dispose();
        (_groundTexture, _groundMap, _groundWritten) = (null, null, null);
    }
}

/// <summary>The GPU side of a <see cref="GroundMarkMap"/>: a repeating image with a mip chain for each tile, updated by whole tiles.</summary>
internal sealed unsafe class GroundMarkTexture : IDisposable
{
    private readonly GraphicsDevice _gd;
    private readonly int _tiles;
    private readonly Image _image;
    private readonly GpuAllocation _allocation;
    private readonly GpuBuffer?[] _staging = new GpuBuffer?[Renderer.FramesInFlight];
    private readonly Half[] _chain = new Half[GroundMarkTile.ChainSamples * 2];
    private readonly List<BufferImageCopy> _copies = [];

    public ImageView View { get; }
    public Sampler Sampler { get; }
    public int Size => _tiles * GroundMarkTile.Size;
    public bool IsNew { get; private set; } = true;

    public GroundMarkTexture(GraphicsDevice gd, int tiles)
    {
        (_gd, _tiles) = (gd, tiles);
        var vk = gd.Vk;
        var info = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = Format.R16G16Sfloat,
            Extent = new Extent3D((uint)Size, (uint)Size, 1),
            MipLevels = GroundMarkTile.Levels,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined,
        };
        vk.CreateImage(gd.Device, in info, null, out _image).ThrowOnError("vkCreateImage");
        gd.SetName(_image, "Ground marks");
        vk.GetImageMemoryRequirements(gd.Device, _image, out var requirements);
        _allocation = gd.Allocator.Allocate(requirements, MemoryPropertyFlags.DeviceLocalBit, linear: false);
        vk.BindImageMemory(gd.Device, _image, _allocation.Memory, _allocation.Offset).ThrowOnError("vkBindImageMemory");
        var viewInfo = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = _image,
            ViewType = ImageViewType.Type2D,
            Format = Format.R16G16Sfloat,
            SubresourceRange = Range,
        };
        vk.CreateImageView(gd.Device, in viewInfo, null, out var view).ThrowOnError("vkCreateImageView");
        View = view;
        gd.SetName(View, "Ground marks view");
        var samplerInfo = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Linear,
            AddressModeU = SamplerAddressMode.Repeat,
            AddressModeV = SamplerAddressMode.Repeat,
            AddressModeW = SamplerAddressMode.Repeat,
            MaxLod = GroundMarkTile.Levels,
        };
        vk.CreateSampler(gd.Device, in samplerInfo, null, out var sampler).ThrowOnError("vkCreateSampler");
        Sampler = sampler;
        gd.SetName(Sampler, "Ground marks sampler");
    }

    private static ImageSubresourceRange Range => new(ImageAspectFlags.ColorBit, 0, GroundMarkTile.Levels, 0, 1);

    private PipelineStageFlags2 ReadStages => PipelineStageFlags2.FragmentShaderBit
        | (_gd.SupportsTessellation ? PipelineStageFlags2.TessellationControlShaderBit | PipelineStageFlags2.TessellationEvaluationShaderBit : 0);

    /// <summary>Takes over the pending tiles of the map. A new image starts as smooth ground.</summary>
    public void Record(CommandBuffer cmd, int frameIndex, GroundMarkMap map, SceneGroundMarks marks)
    {
        var vk = _gd.Vk;
        ImageCommands.Transition(vk, cmd, _image, Range, IsNew ? ImageLayout.Undefined : ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferDstOptimal,
            IsNew ? PipelineStageFlags2.None : ReadStages, IsNew ? AccessFlags2.None : AccessFlags2.ShaderSampledReadBit,
            PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
        if (IsNew)
        {
            var clear = new ClearColorValue(0f, 0f, 0f, 0f);
            var range = Range;
            vk.CmdClearColorImage(cmd, _image, ImageLayout.TransferDstOptimal, in clear, 1, in range);
            ImageCommands.Transition(vk, cmd, _image, Range, ImageLayout.TransferDstOptimal, ImageLayout.TransferDstOptimal,
                PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);
            IsNew = false;
        }
        if (map.Pending.Count > 0)
        {
            // The renderer has waited for this frame slot, so nothing reads its staging memory.
            var bytes = (ulong)(map.Pending.Count * GroundMarkMap.TileBytes);
            if (_staging[frameIndex] is not { } staging || staging.Size < bytes)
            {
                var size = Math.Min((ulong)(GroundMarkMap.MaxWrites * GroundMarkMap.TileBytes), Math.Max(bytes * 2, 8 * GroundMarkMap.TileBytes));
                _staging[frameIndex]?.Dispose();
                _staging[frameIndex] = staging = new(_gd, size, BufferUsageFlags.TransferSrcBit,
                    MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"Ground marks staging [{frameIndex}]");
            }
            _copies.Clear();
            for (var index = 0; index < map.Pending.Count; index++)
            {
                marks.Write(map, index, _chain);
                var offset = index * GroundMarkMap.TileBytes;
                MemoryMarshal.AsBytes<Half>(_chain).CopyTo(new Span<byte>((byte*)staging.Map() + offset, GroundMarkMap.TileBytes));
                var slot = map.Pending[index].Slot;
                for (var level = 0; level < GroundMarkTile.Levels; level++)
                {
                    var size = GroundMarkTile.Size >> level;
                    _copies.Add(new BufferImageCopy
                    {
                        BufferOffset = (ulong)offset,
                        ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, (uint)level, 0, 1),
                        ImageOffset = new Offset3D(slot % _tiles * size, slot / _tiles * size, 0),
                        ImageExtent = new Extent3D((uint)size, (uint)size, 1),
                    });
                    offset += size * size * 4;
                }
            }
            fixed (BufferImageCopy* copies = CollectionsMarshal.AsSpan(_copies))
                vk.CmdCopyBufferToImage(cmd, staging.Handle, _image, ImageLayout.TransferDstOptimal, (uint)_copies.Count, copies);
        }
        ImageCommands.Transition(vk, cmd, _image, Range, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit, ReadStages, AccessFlags2.ShaderSampledReadBit);
    }

    public void Dispose()
    {
        foreach (var staging in _staging) staging?.Dispose();
        // Frames still in flight may sample it, as with Texture.
        var (gd, sampler, view, image, allocation) = (_gd, Sampler, View, _image, _allocation);
        gd.DeferDestroy(() =>
        {
            gd.Vk.DestroySampler(gd.Device, sampler, null);
            gd.Vk.DestroyImageView(gd.Device, view, null);
            gd.Vk.DestroyImage(gd.Device, image, null);
            gd.Allocator.Free(allocation);
        });
    }
}
