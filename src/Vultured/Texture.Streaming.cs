using System.Diagnostics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>The part of a texture that is in memory while it streams, and what is asked for.</summary>
internal sealed class StreamedLevels(CookedTexture.Layout layout, Func<Stream> open, bool direct, int tail)
{
    public CookedTexture.Layout Layout { get; } = layout;
    /// <summary>Opens the KTX2 file again, from any thread.</summary>
    public Func<Stream> Open { get; } = open;
    /// <summary>False when the graphics card takes no block compression and each level is decoded.</summary>
    public bool Direct { get; } = direct;
    public int Tail { get; } = tail;
    public int Priority => Layout.Streaming.Priority;
    /// <summary>The memory with the levels from each one down.</summary>
    public long[] Bytes { get; } = Sum(layout, direct);

    /// <summary>The finest level in memory.</summary>
    public int Loaded { get; set; } = tail;
    /// <summary>The finest level the plan gives it.</summary>
    public int Target { get; set; } = tail;
    public int Visible { get; set; } = tail;
    public int Near { get; set; } = tail;
    /// <summary>Changes with <see cref="Texture.StreamView"/>, so the descriptor sets that hold it are written again.</summary>
    public int Revision { get; set; }
    public List<TextureRequest> Requests { get; } = [];
    /// <summary>The change on its way, and the last one until the graphics card has been told of it.</summary>
    public TextureLoad? Load { get; set; }
    /// <summary>Why it streams no more; null while it does.</summary>
    public string? Kept { get; set; }
    /// <summary>The frame of the streamer at which a level that could not be loaded is tried again.</summary>
    public long RetryAt { get; set; }
    public int Failures { get; set; }

    public bool Active => Kept is null;

    public long LevelBytes(int level) => Bytes[level] - (level + 1 < Bytes.Length ? Bytes[level + 1] : 0);

    private static long[] Sum(CookedTexture.Layout layout, bool direct)
    {
        var bytes = new long[layout.Levels.Length];
        long sum = 0;
        for (var level = bytes.Length - 1; level >= 0; level--)
            bytes[level] = sum += direct ? layout.Levels[level].Length
                : 4L * CookedTexture.Dimension(layout.Width, level) * CookedTexture.Dimension(layout.Height, level);
        return bytes;
    }

    /// <summary>Writes the pixels of the levels from <paramref name="first"/> up to but without <paramref name="end"/>, one after the other, the largest first.</summary>
    /// <exception cref="InvalidDataException">The file is not the one the texture was made from.</exception>
    public unsafe void Read(int first, int end, byte* target)
    {
        using var stream = Open();
        var start = stream.Position;
        if (CookedTexture.ReadLayout(stream) is not { } now || now.Format != Layout.Format && !SameBlocks(now.Format, Layout.Format)
            || (now.Width, now.Height) != (Layout.Width, Layout.Height) || !now.Levels.AsSpan().SequenceEqual(Layout.Levels))
            throw new InvalidDataException("The file changed since the texture was loaded.");
        long offset = 0;
        var offsets = new long[end - first];
        for (var level = first; level < end; level++) (offsets[level - first], offset) = (offset, offset + LevelBytes(level));
        // In the order of the file: the smallest first.
        for (var level = end - 1; level >= first; level--)
        {
            stream.Position = start + Layout.Levels[level].Offset;
            var length = Layout.Levels[level].Length;
            var destination = target + offsets[level - first];
            if (Direct || length == LevelBytes(level))
            {
                // In pieces, because a game package is read by one thread at a time and the others wait.
                for (var done = 0; done < length;)
                {
                    var piece = Math.Min(1 << 18, length - done);
                    stream.ReadExactly(new Span<byte>(destination + done, piece));
                    done += piece;
                }
                continue;
            }
            var levels = new byte[Layout.Levels.Length][];
            levels[level] = GC.AllocateUninitializedArray<byte>(length);
            stream.ReadExactly(levels[level]);
            Layout.With(levels).DecodeLevel(level, reconstructNormal: false).CopyTo(new Span<byte>(destination, (int)LevelBytes(level)));
        }

        // A model reads one image as colour and as data, whatever its file says.
        static bool SameBlocks(Format file, Format used) =>
            new CookedTexture.Data(file, 1, 1, []).WithColorSpace(new CookedTexture.Data(used, 1, 1, []).IsSrgb).Format == used;
    }
}

/// <summary>A change of the levels a texture has in memory: a new image, filled over as many frames as it takes.</summary>
internal sealed class TextureLoad(Texture texture, int first)
{
    public Texture Texture { get; } = texture;
    /// <summary>The finest level of the new image.</summary>
    public int First { get; } = first;
    public Task? Work { get; set; }
    public Image Image { get; set; }
    public GpuAllocation Allocation { get; set; }
    public ImageView View { get; set; }
    public GpuBuffer? Staging { get; set; }
    /// <summary>The level being copied, and the rows of it that are.</summary>
    public int Level { get; set; } = first;
    public int Rows { get; set; }
    public bool Begun { get; set; }
    /// <summary>Its image is the texture's.</summary>
    public bool Shown { get; set; }
    /// <summary>A command buffer holds the last of its copies.</summary>
    public bool Recorded { get; set; }
    public bool Cancelled { get; set; }
    /// <summary>The texture was disposed after it took the image, and before the copies were recorded.</summary>
    public bool Abandoned { get; set; }
}

public unsafe partial class Texture
{
    /// <summary>What is in memory of a texture that streams, or did; null for one that was always whole.</summary>
    internal StreamedLevels? Streaming { get; }

    /// <summary>The levels in memory, for materials: they write it again when <see cref="StreamRevision"/> changes.</summary>
    internal ImageView StreamView => _view;
    internal int StreamRevision => Streaming?.Revision ?? 0;

    /// <summary>Loads the rest of a texture that streams and has it stay.</summary>
    internal void KeepWhole(string reason)
    {
        if (Streaming is { Active: true } && !IsDisposed) _gd.Streaming.Keep(this, reason);
    }

    private static Texture? CreateStreamed(GraphicsDevice gd, Stream stream, bool srgb, string? name, string? key, bool overrideColorSpace,
        TextureSampling? sampling, Func<Stream>? reopen, out string obstacle)
    {
        long start = Stopwatch.GetTimestamp();
        obstacle = "Its file cannot be read again a part at a time.";
        if (reopen is null || !stream.CanSeek) return null;
        var position = stream.Position;
        var layout = CookedTexture.ReadLayout(stream);
        stream.Position = position;
        if (layout is null) return null;
        if (overrideColorSpace) layout = layout with { Format = layout.With([]).WithColorSpace(srgb).Format };
        if (sampling is not null) layout = layout with { Sampling = sampling };
        var levels = layout.Sampling.Mipmaps ? layout.Levels.Length : 1;
        if (layout.Streaming.Obstacle(layout.Width, layout.Height, levels, layout.Sampling, layout.Sprites is { Regions.Count: > 0 }) is { } reason)
        {
            obstacle = reason;
            return null;
        }
        var (direct, _) = Takes(gd, layout.Format);
        var streamed = new StreamedLevels(layout, reopen, direct, layout.Streaming.Tail(layout.Width, layout.Height, levels));
        var texture = new Texture(gd, layout.Width, layout.Height, direct ? layout.Format : RgbaFormat(layout.With([]).IsSrgb), UploadUsage,
            layout.Sampling, name, storedMipLevels: (uint)levels, streaming: streamed)
        {
            Key = key,
            IsBc5 = layout.Format == Format.BC5UnormBlock,
            Sprites = layout.Sprites,
        };
        try
        {
            texture.Fill(texture._image, streamed.Tail, () => stream);
            gd.RecordKtx2(texture.GpuBytes, direct, layout.With([]).IsCompressed, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            texture._ktx2 = true;
            gd.Streaming.Add(texture, null);
            return texture;
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    /// <summary>Fills a new image that starts at level <paramref name="first"/> and waits for the graphics card.</summary>
    /// <param name="open">Opens the file; null uses the texture's own.</param>
    private void Fill(Image image, int first, Func<Stream>? open = null)
    {
        var levels = open is null ? Streaming! : new StreamedLevels(Streaming!.Layout, open, Streaming.Direct, Streaming.Tail);
        using var staging = StagingFor(first, (int)MipLevels);
        levels.Read(first, (int)MipLevels, (byte*)staging.Map());
        _gd.SubmitTextureUpload(cmd =>
        {
            Prepare(cmd, image, first);
            ulong offset = 0;
            for (var level = first; level < MipLevels; level++)
            {
                CopyRows(cmd, staging, offset, image, level, first, 0, RowsOf(level));
                offset += (ulong)levels.LevelBytes(level);
            }
            Finish(cmd, image, first);
        });
    }

    internal GpuBuffer StagingFor(int first, int end)
    {
        var size = Streaming!.Bytes[first] - (end < MipLevels ? Streaming.Bytes[end] : 0);
        return new(_gd, (ulong)size, BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit, $"{_creation.Name} staging");
    }

    private int BlockRows => IsBlockCompressed ? 4 : 1;

    /// <summary>Rows of blocks, or of texels in an uncompressed image.</summary>
    internal int RowsOf(int level) => (CookedTexture.Dimension(Height, level) + BlockRows - 1) / BlockRows;

    internal void Prepare(CommandBuffer cmd, Image image, int first) => ImageCommands.Transition(_gd.Vk, cmd, image,
        new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, MipLevels - (uint)first, 0, 1), ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
        PipelineStageFlags2.None, AccessFlags2.None, PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit);

    internal void Finish(CommandBuffer cmd, Image image, int first) => ImageCommands.Transition(_gd.Vk, cmd, image,
        new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, MipLevels - (uint)first, 0, 1), ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
        PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit,
        PipelineStageFlags2.AllGraphicsBit | PipelineStageFlags2.ComputeShaderBit, AccessFlags2.ShaderSampledReadBit);

    /// <param name="offset">Where the whole level starts in <paramref name="staging"/>.</param>
    /// <param name="first">The level the image starts at.</param>
    internal void CopyRows(CommandBuffer cmd, GpuBuffer staging, ulong offset, Image image, int level, int first, int row, int rows)
    {
        var (width, height) = (CookedTexture.Dimension(Width, level), CookedTexture.Dimension(Height, level));
        var region = new BufferImageCopy
        {
            BufferOffset = offset + (ulong)(Streaming!.LevelBytes(level) / RowsOf(level) * row),
            ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, (uint)(level - first), 0, 1),
            ImageOffset = new Offset3D(0, row * BlockRows, 0),
            ImageExtent = new Extent3D((uint)width, (uint)Math.Min(rows * BlockRows, height - row * BlockRows), 1),
        };
        _gd.Vk.CmdCopyBufferToImage(cmd, staging.Handle, image, ImageLayout.TransferDstOptimal, 1, in region);
    }

    /// <summary>Copies the levels both images have, and leaves the old one to be freed.</summary>
    internal void CopyShared(CommandBuffer cmd, Image from, int fromFirst, Image to, int toFirst)
    {
        var first = Math.Max(fromFirst, toFirst);
        var levels = (int)MipLevels - first;
        ImageCommands.Transition(_gd.Vk, cmd, from, new ImageSubresourceRange(ImageAspectFlags.ColorBit, (uint)(first - fromFirst), (uint)levels, 0, 1),
            ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal,
            PipelineStageFlags2.AllGraphicsBit | PipelineStageFlags2.ComputeShaderBit | PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferWriteBit,
            PipelineStageFlags2.AllTransferBit, AccessFlags2.TransferReadBit);
        var regions = stackalloc ImageCopy[levels];
        for (var i = 0; i < levels; i++)
            regions[i] = new ImageCopy
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, (uint)(first - fromFirst + i), 0, 1),
                DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, (uint)(first - toFirst + i), 0, 1),
                Extent = new Extent3D((uint)CookedTexture.Dimension(Width, first + i), (uint)CookedTexture.Dimension(Height, first + i), 1),
            };
        _gd.Vk.CmdCopyImage(cmd, from, ImageLayout.TransferSrcOptimal, to, ImageLayout.TransferDstOptimal, (uint)levels, regions);
    }

    internal (Image, GpuAllocation, ImageView) MakeLevels(int first) => MakeImage(_gd, _creation.Usage, _creation.Name, first);

    /// <summary>Draws from another image from now on. The caller frees the one returned when nothing uses it.</summary>
    internal (Image, GpuAllocation, ImageView) Swap(Image image, GpuAllocation allocation, ImageView view, int first)
    {
        var old = (_image, _allocation, _view);
        _gd.ResizeKtx2((long)allocation.Size - (long)_allocation.Size, IsBlockCompressed);
        (_image, _allocation, _view) = (image, allocation, view);
        Streaming!.Loaded = first;
        Streaming.Revision++;
        return old;
    }

    /// <summary>Loads the levels from <paramref name="first"/> down and waits for them. Returns the image they replace.</summary>
    internal (Image, GpuAllocation, ImageView) LoadNow(int first)
    {
        var (image, allocation, view) = MakeLevels(first);
        try { Fill(image, first); }
        catch
        {
            FreeImage(_gd, image, allocation, view);
            throw;
        }
        return Swap(image, allocation, view, first);
    }

    /// <summary>Keeps the pixels of a whole texture for a light atlas that cannot copy its format.</summary>
    internal void KeepBlitData()
    {
        if (!Streaming!.Direct || Takes(_gd, Streaming.Layout.Format).Blits) return;
        using var stream = Streaming.Open();
        _blitData = CookedTexture.ReadData(stream).WithColorSpace(Streaming.Layout.With([]).IsSrgb);
    }

    internal static void Free(GraphicsDevice gd, (Image Image, GpuAllocation Allocation, ImageView View) image) =>
        FreeImage(gd, image.Image, image.Allocation, image.View);
}
